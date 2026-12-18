using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Network.Http;
using AssettoServer.Network.Tcp;
using AssettoServer.Server.Ai.Splines;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;
using AssettoServer.Shared.Network.Packets.Outgoing;
using AssettoServer.Utils;
using Microsoft.Extensions.Hosting;
using Prometheus;
using Serilog;

namespace AssettoServer.Server.Ai;

public partial class AiBehavior : BackgroundService
{
    private readonly ACServerConfiguration _configuration;
    private readonly SessionManager _sessionManager;
    private readonly EntryCarManager _entryCarManager;
    private readonly AiSpline _spline;
    private readonly HttpInfoCache _httpInfoCache;
    private readonly RaceSplineLayout? _raceLayout;
    private readonly RaceBotPhysicsWorld? _racePhysicsWorld;
    internal RacecraftDriver? Driver { get; }
    private readonly string? _driverStartupFailure;
    internal string? DriverFailure => Driver?.Failure ?? _driverStartupFailure;
    private readonly ServerRuntimeOptions _runtimeOptions;
    private readonly IRaceRandomSource _random;
    private readonly HashSet<byte> _frozenBotSessionIds = [];
    private bool _raceRosterFrozen;

    private readonly JunctionEvaluator _junctionEvaluator;

    private readonly Gauge _aiStateCountMetric = Metrics.CreateGauge("assettoserver_aistatecount", "Number of AI states");
    private readonly Summary _updateDurationTimer = Metrics.CreateSummary("assettoserver_aibehavior_update",
        "AiBehavior.Update Duration",
        MetricDefaults.DefaultQuantiles);
    private readonly Summary _obstacleDetectionDurationTimer = Metrics.CreateSummary("assettoserver_aibehavior_obstacledetection", 
        "AiBehavior.ObstacleDetection Duration", 
        MetricDefaults.DefaultQuantiles);

    public AiBehavior(SessionManager sessionManager,
        ACServerConfiguration configuration,
        EntryCarManager entryCarManager,
        CSPServerScriptProvider serverScriptProvider, 
        AiSpline spline,
        HttpInfoCache httpInfoCache,
        ServerRuntimeOptions runtimeOptions,
        IRaceRandomSource random,
        RaceBotPhysicsWorld? racePhysicsWorld = null)
    {
        _sessionManager = sessionManager;
        _configuration = configuration;
        _entryCarManager = entryCarManager;
        _spline = spline;
        _httpInfoCache = httpInfoCache;
        _racePhysicsWorld = racePhysicsWorld;
        _runtimeOptions = runtimeOptions;
        _random = random;
        _junctionEvaluator = new JunctionEvaluator(spline, false, random);

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            if (_racePhysicsWorld == null)
                throw new ConfigurationException("Race bot rigid-body world is not registered");
            Driver = RacecraftDriver.Create(_configuration, out _driverStartupFailure);
            bool hillclimb = _racePhysicsWorld.Hillclimb.HasValue;
            if (hillclimb && _configuration.Server.Race is { } race && (race.IsTimedRace || race.Laps != 1))
                throw new ConfigurationException("A hillclimb race must be configured as one point-to-point run");
            _raceLayout = RaceSplineLayout.Create(spline.Points,
                _configuration.Extra.AiParams.Race.StartSplinePointId, pointToPoint: hillclimb);
            int racingEntryCount = _configuration.EntryList.Cars.Count(entry => entry.SpectatorMode == 0);
            if (_racePhysicsWorld.GridCount < racingEntryCount)
                throw new ConfigurationException($"Track physics asset exposes {_racePhysicsWorld.GridCount} grid slots "
                                                 + $"but {racingEntryCount} racing entries are configured");
        }

        if (_configuration.Extra.AiParams.Debug)
        {
            serverScriptProvider.AddScript(Assembly.GetExecutingAssembly().GetManifestResourceStream("AssettoServer.Server.Ai.ai_debug.lua")!, "ai_debug.lua");
        }

        _entryCarManager.ClientConnected += (client, _) =>
        {
            client.ChecksumPassed += OnClientChecksumPassed;
            client.Collision += OnCollision;
        };
        _entryCarManager.ClientDisconnected += OnClientDisconnected;
        _configuration.Extra.AiParams.PropertyChanged += (_, _) => AdjustOverbooking();
        _sessionManager.SessionChanged += OnSessionChanged;
    }

    private void OnCollision(ACTcpClient sender, CollisionEventArgs args)
    {
        if (args.TargetCar?.AiControlled == true)
        {
            var targetAiState = args.TargetCar.GetClosestAiState(sender.EntryCar.Status.Position);
            if (targetAiState.AiState != null && targetAiState.DistanceSquared < 25 * 25)
            {
                // Client collision packets are advisory. Traffic AI pauses after an impact;
                // race AI keeps its throttle and uses the contact as an immediate pass trigger.
                // Bots-only simulations do not receive client packets, so stopping here caused
                // a live-only pace penalty whenever a human joined the race.
                if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
                {
                    Log.Debug("Race bot {BotSessionId} continuing after reported contact with {DriverSessionId}",
                        args.TargetCar.SessionId, sender.EntryCar.SessionId);
                    targetAiState.AiState.ContinueAfterCollision(sender.EntryCar.SessionId);
                }
                else
                    Task.Delay(_random.Next(100, 500))
                        .ContinueWith(_ => targetAiState.AiState.StopForCollision());
            }
        }
    }

    private void OnClientChecksumPassed(ACTcpClient sender, EventArgs args)
    {
        sender.EntryCar.SetAiControl(false);
        AdjustOverbooking();
    }

    private async Task ObstacleDetectionAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                DetectObstacles();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in AI obstacle detection");
            }
        }
    }

    private void DetectObstacles()
    {
        using var context = _obstacleDetectionDurationTimer.NewTimer();
        foreach (var entryCar in _entryCarManager.EntryCars)
        {
            if (entryCar.AiControlled)
                entryCar.AiObstacleDetection();
        }
        Driver?.EndFrame();

        if (_configuration.Extra.AiParams.Debug)
            SendDebugPackets();
    }

    private void SendDebugPackets()
    {
        var sessionIds = new byte[_entryCarManager.EntryCars.Length];
        var currentSpeeds = new byte[_entryCarManager.EntryCars.Length];
        var targetSpeeds = new byte[_entryCarManager.EntryCars.Length];
        var maxSpeeds = new byte[_entryCarManager.EntryCars.Length];
        var closestAiObstacles = new short[_entryCarManager.EntryCars.Length];
        
        foreach (var player in _entryCarManager.ConnectedCars.Values)
        {
            if (player.Client?.HasSentFirstUpdate == false) continue;

            var count = 0;
            foreach (var car in _entryCarManager.EntryCars)
            {
                if (!car.AiControlled) continue;

                var (aiState, _) = car.GetClosestAiState(player.Status.Position);
                if (aiState == null) continue;

                sessionIds[count] = car.SessionId;
                currentSpeeds[count] = (byte)(aiState.CurrentSpeed * 3.6f);
                targetSpeeds[count] = (byte)(aiState.TargetSpeed * 3.6f);
                maxSpeeds[count] = (byte)(aiState.MaxSpeed * 3.6f);
                closestAiObstacles[count] = (short)aiState.ClosestAiObstacleDistance;
                count++;
            }

            for (int i = 0; i < count; i += AiDebugPacket.Length)
            {
                var packet = new AiDebugPacket();
                Array.Fill(packet.SessionIds, (byte)255);

                new ArraySegment<byte>(sessionIds, i, Math.Min(AiDebugPacket.Length, count - i)).CopyTo(packet.SessionIds);
                new ArraySegment<short>(closestAiObstacles, i, Math.Min(AiDebugPacket.Length, count - i)).CopyTo(packet.ClosestAiObstacles);
                new ArraySegment<byte>(currentSpeeds, i, Math.Min(AiDebugPacket.Length, count - i)).CopyTo(packet.CurrentSpeeds);
                new ArraySegment<byte>(maxSpeeds, i, Math.Min(AiDebugPacket.Length, count - i)).CopyTo(packet.MaxSpeeds);
                new ArraySegment<byte>(targetSpeeds, i, Math.Min(AiDebugPacket.Length, count - i)).CopyTo(packet.TargetSpeeds);

                player.Client?.SendPacket(packet);
            }
        }
    }
    
    private readonly List<EntryCar> _playerCars = new();
    private readonly List<AiState> _initializedAiStates = new();
    private readonly List<AiState> _uninitializedAiStates = new();
    private readonly List<Vector3> _playerOffsetPositions = new();
    private readonly List<KeyValuePair<AiState, float>> _aiMinDistanceToPlayer = new();
    private readonly List<KeyValuePair<EntryCar, float>> _playerMinDistanceToAi = new();
    private void Update()
    {
        using var context = _updateDurationTimer.NewTimer();

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            _aiStateCountMetric.Set(_entryCarManager.EntryCars.Count(car => car.AiControlled));
            return;
        }

        _playerCars.Clear();
        _initializedAiStates.Clear();
        _uninitializedAiStates.Clear();
        _playerOffsetPositions.Clear();
        _aiMinDistanceToPlayer.Clear();
        _playerMinDistanceToAi.Clear();

        foreach (var entryCar in _entryCarManager.EntryCars)
        {
            var (currentSplinePointId, _) = _spline.WorldToSpline(entryCar.Status.Position);
            var drivingTheRightWay = Vector3.Dot(_spline.Operations.GetForwardVector(currentSplinePointId), entryCar.Status.Velocity) > 0;

            if (!entryCar.AiControlled
                && entryCar.Client?.HasSentFirstUpdate == true
                && _sessionManager.ServerTimeMilliseconds - entryCar.LastActiveTime < _configuration.Extra.AiParams.PlayerAfkTimeoutMilliseconds
                && (_configuration.Extra.AiParams.TwoWayTraffic || _configuration.Extra.AiParams.WrongWayTraffic || drivingTheRightWay))
            {
                _playerCars.Add(entryCar);
            }
            else if (entryCar.AiControlled)
            {
                entryCar.RemoveUnsafeStates();
                entryCar.GetInitializedStates(_initializedAiStates, _uninitializedAiStates);
            }
            
        }

        _aiStateCountMetric.Set(_initializedAiStates.Count);

        if (_sessionManager.CurrentSession.StartTimeMilliseconds > _sessionManager.ServerTimeMilliseconds)
            return;

        for (int i = 0; i < _initializedAiStates.Count; i++)
        {
            _aiMinDistanceToPlayer.Add(new KeyValuePair<AiState, float>(_initializedAiStates[i], float.MaxValue));
        }

        for (int i = 0; i < _playerCars.Count; i++)
        {
            _playerMinDistanceToAi.Add(new KeyValuePair<EntryCar, float>(_playerCars[i], float.MaxValue));
        }

        // Get minimum distance to a player for each AI
        // Get minimum distance to AI for each player
        for (int i = 0; i < _initializedAiStates.Count; i++)
        {
            for (int j = 0; j < _playerCars.Count; j++)
            {
                if (_playerOffsetPositions.Count <= j)
                {
                    var offsetPosition = _playerCars[j].Status.Position;
                    if (_playerCars[j].Status.Velocity != Vector3.Zero)
                    {
                        offsetPosition += Vector3.Normalize(_playerCars[j].Status.Velocity) * _configuration.Extra.AiParams.PlayerPositionOffsetMeters;
                    }

                    _playerOffsetPositions.Add(offsetPosition);
                }

                var distanceSquared = Vector3.DistanceSquared(_initializedAiStates[i].Status.Position, _playerOffsetPositions[j]);

                if (_aiMinDistanceToPlayer[i].Value > distanceSquared)
                {
                    _aiMinDistanceToPlayer[i] = new KeyValuePair<AiState, float>(_initializedAiStates[i], distanceSquared);
                }

                if (_playerMinDistanceToAi[j].Value > distanceSquared)
                {
                    _playerMinDistanceToAi[j] = new KeyValuePair<EntryCar, float>(_playerCars[j], distanceSquared);
                }
            }
        }
        
        // Order AI cars by their minimum distance to a player. Higher distance = higher chance for respawn
        _aiMinDistanceToPlayer.Sort((a, b) => b.Value.CompareTo(a.Value));

        foreach (var dist in _aiMinDistanceToPlayer)
        {
            if (dist.Value > _configuration.Extra.AiParams.PlayerRadiusSquared
                && _sessionManager.ServerTimeMilliseconds > dist.Key.SpawnProtectionEnds)
            {
                _uninitializedAiStates.Add(dist.Key);
            }
        }
        
        if (_initializedAiStates.Count > 0 && _playerCars.Count > 0)
        {
            _playerCars.Clear();
            // Order player cars by their minimum distance to an AI. Higher distance = higher chance for next AI spawn
            _playerMinDistanceToAi.Sort((a, b) => b.Value.CompareTo(a.Value));
            for (int i = 0; i < _playerMinDistanceToAi.Count; i++)
            {
                _playerCars.Add(_playerMinDistanceToAi[i].Key);
            }
        }

        while (_playerCars.Count > 0 && _uninitializedAiStates.Count > 0)
        {
            int spawnPointId = -1;
            while (spawnPointId < 0 && _playerCars.Count > 0)
            {
                var targetPlayerCar = _playerCars.ElementAt(GetRandomWeighted(_playerCars.Count));
                _playerCars.Remove(targetPlayerCar);

                spawnPointId = GetSpawnPoint(targetPlayerCar);
            }

            if (spawnPointId < 0 || !_junctionEvaluator.TryNext(spawnPointId, out _))
                continue;

            var previousAi = FindClosestAiState(spawnPointId, false);
            var nextAi = FindClosestAiState(spawnPointId, true);

            foreach (var targetAiState in _uninitializedAiStates)
            {
                if (!targetAiState.CanSpawn(spawnPointId, previousAi, nextAi))
                    continue;

                targetAiState.Teleport(spawnPointId);

                _uninitializedAiStates.Remove(targetAiState);
                break;
            }
        }
    }

    private AiState? FindClosestAiState(int pointId, bool forward)
    {
        var points = _spline.Points;
        float distanceTravelled = 0;
        float searchDistance = 50;
        ref readonly var point = ref points[pointId];
        
        AiState? closestAiState = null;
        while (distanceTravelled < searchDistance && closestAiState == null)
        {
            distanceTravelled += point.Length;
            // TODO reuse this junction evaluator for the newly spawned car
            pointId = forward ? _junctionEvaluator.Next(pointId) : _junctionEvaluator.Previous(pointId);
            if (pointId < 0)
                break;

            point = ref points[pointId];
            
            var slowest = _spline.SlowestAiStates[pointId];
            if (slowest != null)
            {
                closestAiState = slowest;
            }
        }

        return closestAiState;
    }

    private async Task UpdateAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_configuration.Extra.AiParams.AiBehaviorUpdateIntervalMilliseconds));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                Update();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error in AI update");
            }
        }
    }

    private void OnClientDisconnected(ACTcpClient sender, EventArgs args)
    {
        if (sender.EntryCar.IsSpectator)
            return;

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            && _raceRosterFrozen
            && _sessionManager.CurrentSession.Configuration.Type == SessionType.Race)
        {
            // A reserved car keeps its result while a listed driver takes over (driver change).
            if (!_sessionManager.TryHoldForDriverChange(sender.EntryCar))
                _sessionManager.MarkParticipantDnf(sender.EntryCar, sender.Name ?? $"Driver {sender.SessionId}");
            sender.EntryCar.SetAiControl(false);
            return;
        }

        if (sender.EntryCar.AiMode != AiMode.None)
        {
            sender.EntryCar.SetAiControl(true);
            AdjustOverbooking();
            if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
            {
                PrepareRaceRoster(freezeRoster: false);
            }
        }
    }

    private void OnSessionChanged(SessionManager sender, SessionChangedEventArgs args)
    {
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            PrepareRaceRoster(args.NextSession.Configuration.Type == SessionType.Race);
            return;
        }

        for (var i = 0; i < _initializedAiStates.Count; i++)
        {
            _initializedAiStates[i].Despawn();
        }
    }

    private int GetRandomWeighted(int max)
    {
        // Probabilities for max = 4
        // 0    4/10
        // 1    3/10
        // 2    2/10
        // 3    1/10
            
        int maxRand = max * (max + 1) / 2;
        int rand = _random.Next(maxRand);
        int target = 0;
        for (int i = max; i < maxRand; i += (i - 1))
        {
            if (rand < i) break;
            target++;
        }

        return target;
    }

    private bool IsPositionSafe(int pointId)
    {
        var ops = _spline.Operations;

        for (var i = 0; i < _entryCarManager.EntryCars.Length; i++)
        {
            var entryCar = _entryCarManager.EntryCars[i];
            if (entryCar.AiControlled && !entryCar.IsPositionSafe(pointId))
            {
                return false;
            }

            if (entryCar.Client?.HasSentFirstUpdate == true
                && Vector3.DistanceSquared(entryCar.Status.Position, ops.Points[pointId].Position) < _configuration.Extra.AiParams.SpawnSafetyDistanceToPlayerSquared)
            {
                return false;
            }
        }

        return true;
    }

    private int GetSpawnPoint(EntryCar playerCar)
    {
        var result = _spline.WorldToSpline(playerCar.Status.Position);
        var ops = _spline.Operations;


        if (result.PointId < 0 || ops.Points[result.PointId].NextId < 0) return -1;
        
        int direction = Vector3.Dot(ops.GetForwardVector(result.PointId), playerCar.Status.Velocity) > 0 ? 1 : -1;
        
        // Do not not spawn if a player is too far away from the AI spline, e.g. in pits or in a part of the map without traffic
        if (result.DistanceSquared > _configuration.Extra.AiParams.MaxPlayerDistanceToAiSplineSquared)
        {
            return -1;
        }
        
        int spawnDistance = _random.Next(_configuration.Extra.AiParams.MinSpawnDistancePoints, _configuration.Extra.AiParams.MaxSpawnDistancePoints);
        var spawnPointId = _junctionEvaluator.Traverse(result.PointId, spawnDistance * direction);

        if (spawnPointId >= 0)
        {
            spawnPointId = _spline.RandomLane(spawnPointId);
        }
        
        if (spawnPointId >= 0 && ops.Points[spawnPointId].NextId >= 0)
        {
            direction = Vector3.Dot(ops.GetForwardVector(spawnPointId), playerCar.Status.Velocity) > 0 ? 1 : -1;
        }

        while (spawnPointId >= 0 && !IsPositionSafe(spawnPointId))
        {
            spawnPointId = _junctionEvaluator.Traverse(spawnPointId, direction * 5);
        }
        
        if (spawnPointId >= 0)
        {
            spawnPointId = _spline.RandomLane(spawnPointId);
        }

        return spawnPointId;
    }

    private void AdjustOverbooking()
    {
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            foreach (var car in _entryCarManager.EntryCars.Where(car => car.AiControlled))
            {
                car.SetAiOverbooking(1);
            }
            return;
        }

        int playerCount = _entryCarManager.EntryCars.Count(car => !car.IsSpectator
            && car.Client != null && car.Client.IsConnected);
        var aiSlots = _entryCarManager.EntryCars.Where(car => car.Client == null && car.AiControlled).ToList(); // client null check is necessary here so that slots where someone is connecting don't count

        if (aiSlots.Count == 0)
        {
            Log.Debug("AI Slot overbooking update - no AI slots available");
            return;
        }
            
        int targetAiCount = Math.Min(playerCount * Math.Min((int)Math.Round(_configuration.Extra.AiParams.AiPerPlayerTargetCount * _configuration.Extra.AiParams.TrafficDensity), aiSlots.Count), _configuration.Extra.AiParams.MaxAiTargetCount);

        int overbooking = targetAiCount / aiSlots.Count;
        int rest = targetAiCount % aiSlots.Count;
            
        Log.Debug("AI Slot overbooking update - No. players: {NumPlayers} - No. AI Slots: {NumAiSlots} - Target AI count: {TargetAiCount} - Overbooking: {Overbooking} - Rest: {Rest}", 
            playerCount, aiSlots.Count, targetAiCount, overbooking, rest);

        for (int i = 0; i < aiSlots.Count; i++)
        {
            aiSlots[i].SetAiOverbooking(i < rest ? overbooking + 1 : overbooking);
        }
    }

    private void SetHttpDetailsExtensions()
    {
        _httpInfoCache.Extensions.Add("aiTraffic", new Dictionary<string, List<byte>>
        {
            { "auto", _entryCarManager.EntryCars.Where(c => c.AiMode == AiMode.Auto).Select(c => c.SessionId).ToList() },
            { "fixed", _entryCarManager.EntryCars.Where(c => c.AiMode == AiMode.Fixed).Select(c => c.SessionId).ToList() }
        });
    }

    private void PrepareRaceRoster(bool freezeRoster)
    {
        if (_raceLayout == null)
            throw new InvalidOperationException("Race spline was not initialized");

        _raceRosterFrozen = freezeRoster;
        if (freezeRoster)
        {
            _frozenBotSessionIds.Clear();
            _frozenBotSessionIds.UnionWith(RaceParticipantPolicy.FreezeBotRoster(
                _entryCarManager.EntryCars.Select(car => (car.SessionId, car.AiMode, car.Client != null))));
        }

        var bots = _entryCarManager.EntryCars
            .Where(car => freezeRoster
                ? _frozenBotSessionIds.Contains(car.SessionId)
                : RaceParticipantPolicy.ShouldControlSlot(car.AiMode, car.Client != null))
            .OrderBy(car => car.SessionId)
            .ToList();

        foreach (var car in _entryCarManager.EntryCars.Except(bots))
        {
            if (car.Client == null)
                car.SetAiControl(false);
            car.DespawnAiStates();
        }

        var grid = (_sessionManager.CurrentSession.Grid ?? _entryCarManager.EntryCars).ToList();
        int humanGridSlots = _entryCarManager.EntryCars.Count(car => !car.IsSpectator
            && (car.AiMode == AiMode.None || car.Client != null));
        for (int i = 0; i < bots.Count; i++)
        {
            var car = bots[i];
            car.SetAiControl(true);
            int gridIndex = grid.FindIndex(entry => entry.SessionId == car.SessionId);
            if (gridIndex < 0)
                throw new InvalidOperationException($"Race grid does not contain slot {car.SessionId}");
            var gridPose = _racePhysicsWorld!.GetGridPose(gridIndex);
            var (pointId, distanceSquared) = _spline.WorldToSpline(gridPose.Position);
            if (pointId < 0)
                throw new InvalidOperationException($"Cannot project race grid position {gridIndex} onto fast_lane.ai");
            pointId = _raceLayout.ResolveGridPoint(_spline.Points, gridPose.Position,
                Vector3.Transform(Vector3.UnitZ, gridPose.Orientation), pointId, distanceSquared);
            Log.Debug("Race grid position {GridIndex} -> slot {SessionId}, spline point {PointId}",
                gridIndex, car.SessionId, pointId);
            var state = car.PrepareSingleAiState(pointId, _raceLayout, gridPose);
            state.Driver = freezeRoster ? Driver : null;
        }

        Log.Information("Race bot roster {State}: {BotCount} bots, {HumanSlots} human grid slots",
            freezeRoster ? "frozen" : "open", bots.Count, humanGridSlots);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SetHttpDetailsExtensions();
        if (_runtimeOptions.IsRaceSimulation)
            return Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        return Task.WhenAll(UpdateAsync(stoppingToken), ObstacleDetectionAsync(stoppingToken));
    }

    internal void SimulationTick()
    {
        if (!_runtimeOptions.IsRaceSimulation)
            throw new InvalidOperationException("Manual AI ticks are only available in race simulation mode");
        Update();
        DetectObstacles();
    }
}
