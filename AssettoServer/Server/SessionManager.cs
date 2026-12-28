using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Network.ClientMessages;
using AssettoServer.Network.Tcp;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Kunos;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Weather;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;
using AssettoServer.Shared.Network.Packets.Incoming;
using AssettoServer.Shared.Network.Packets.Outgoing;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace AssettoServer.Server;

public class SessionManager : BackgroundService, IHostedLifecycleService
{
    private readonly ACServerConfiguration _configuration;
    private readonly Func<SessionConfiguration, SessionState> _sessionStateFactory;
    private readonly IServerClock _timeSource;
    private readonly ServerRuntimeOptions _runtimeOptions;
    private readonly EntryCarManager _entryCarManager;
    private readonly Lazy<WeatherManager> _weatherManager;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly object _sessionTransitionLock = new();
    private readonly HashSet<ulong> _registeredRaceDrivers;
    private volatile SessionTransition? _pendingRaceTransition;
    private (int Ready, int Required) _lastRaceWaitNotice;
    private long _nextRaceWaitNoticeAt;
    private readonly object _firstHumanRestartLock = new();
    private readonly FirstHumanSessionRestartGate _firstHumanRestartGate = new();
    private bool _firstHumanRestartPending;
    private readonly object _driverChangeLock = new();
    private readonly Dictionary<byte, long> _driverChangeDeadlines = new();

    public int CurrentSessionIndex { get; private set; } = -1;
    internal event Action<SessionState, EntryCar, uint, bool>? HistoryLap;
    public bool IsLastRaceInverted { get; private set; } = false;
    public bool MustInvertGrid { get; private set; } = false;
    public SessionState CurrentSession { get; private set; } = null!;

    public long ServerTimeMilliseconds => _timeSource.ElapsedMilliseconds;

    public int RequiredRacePlayers => _runtimeOptions.IsRaceSimulation || _configuration.Extra.Fps.Enabled
        ? 0 : _configuration.Extra.RequiredRacePlayers;
    public bool IsWaitingForRacePlayers => _pendingRaceTransition is not null;

    private bool IsGatedRaceCountdown => RequiredRacePlayers > 0
        && CurrentSession.Configuration.Type == SessionType.Race
        && ServerTimeMilliseconds < CurrentSession.StartTimeMilliseconds;

    public bool IsOpen => IsWaitingForRacePlayers || IsGatedRaceCountdown || (CurrentSession.Configuration.IsOpen switch
    {
        IsOpenMode.Open => true,
        IsOpenMode.CloseAtStart => !CurrentSession.IsCutoffReached,
        _ => false,
    });

    public bool IsMidRaceBotTakeoverSession =>
        _configuration.Extra.AiParams is
            { Behavior: Configuration.Extra.AiBehaviorMode.Race, Race.AllowMidRaceBotTakeover: true }
        && CurrentSession.Configuration.Type == SessionType.Race
        && !IsWaitingForRacePlayers && !IsGatedRaceCountdown;

    public bool CanTakeOverBotSlot(EntryCar entryCar)
    {
        if (!IsMidRaceBotTakeoverSession)
            return false;

        EntryCarResult? result = null;
        CurrentSession.Results?.TryGetValue(entryCar.SessionId, out result);
        var raceIsActive = CurrentSession.EndTimeMilliseconds == 0
                           && result is { HasCompletedLastLap: false, IsDnf: false };
        return RaceParticipantPolicy.CanTakeOverBotSlot(
            true, raceIsActive, entryCar.AiMode, entryCar.AiControlled);
    }

    /// <summary>
    /// Fires when a new session is started
    /// </summary>
    public event EventHandler<SessionManager, SessionChangedEventArgs>? SessionChanged;

    public SessionManager(ACServerConfiguration configuration,
        Func<SessionConfiguration, SessionState> sessionStateFactory,
        EntryCarManager entryCarManager,
        Lazy<WeatherManager> weatherManager,
        IHostApplicationLifetime applicationLifetime,
        IServerClock timeSource,
        ServerRuntimeOptions runtimeOptions)
    {
        _configuration = configuration;
        _sessionStateFactory = sessionStateFactory;
        _entryCarManager = entryCarManager;
        _weatherManager = weatherManager;
        _applicationLifetime = applicationLifetime;
        _timeSource = timeSource;
        _runtimeOptions = runtimeOptions;
        _registeredRaceDrivers = new(configuration.Extra.RegisteredRaceDrivers);

        _entryCarManager.ClientConnected += OnClientConnected;
        _entryCarManager.ClientDisconnected += OnClientDisconnected;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        if (_runtimeOptions.IsRaceSimulation)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));

        while (await timer.WaitForNextTickAsync(token))
        {
            Tick();
        }
    }

    internal void SimulationTick() => Tick();

    private void Tick()
    {
        try
        {
            TryApplyPendingRaceTransition();
            if (CurrentSession.IsStoppedByRaceControl)
                return;

            ExpireDriverChangeHolds();

            if (!IsWaitingForRacePlayers && (ReferenceEquals(CurrentSession.Configuration, _configuration.RaceReadinessLobby)
                || IsSessionOver()))
                NextSession();

            switch (CurrentSession.Configuration.Type)
            {
                case SessionType.Qualifying or SessionType.Practice:
                    if (CurrentSession is { SessionOverFlag: true, HasSentRaceOverPacket: false })
                    {
                        CalcOverTime();
                        CurrentSession.EndTimeMilliseconds = 60_000 * CurrentSession.Configuration.Time
                                                             + CurrentSession.StartTimeMilliseconds;
                        if (ServerTimeMilliseconds - CurrentSession.EndTimeMilliseconds
                            > CurrentSession.OverTimeMilliseconds)
                            SendSessionOver();
                    }

                    if (!IsWaitingForRacePlayers && CurrentSession.HasSentRaceOverPacket
                        && ServerTimeMilliseconds > _configuration.Server.ResultScreenTime * 1000L
                        + CurrentSession.OverTimeMilliseconds)
                        NextSession();
                    break;
                case SessionType.Race:
                    if (CurrentSession is { EndTimeMilliseconds: not 0L, HasSentRaceOverPacket: false })
                    {
                        CalcOverTime();
                        if (ServerTimeMilliseconds - CurrentSession.EndTimeMilliseconds
                            > CurrentSession.OverTimeMilliseconds)
                            SendSessionOver();
                    }

                    if (!IsWaitingForRacePlayers && CurrentSession.HasSentRaceOverPacket
                        && ServerTimeMilliseconds > _configuration.Server.ResultScreenTime * 1000L
                        + CurrentSession.OverTimeMilliseconds)
                        NextSession();
                    break;
            }

            SendSessionStart();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error in session service update");
        }
    }

    public LapCompletedOutgoing? OnLapCompleted(EntryCar entryCar, string participantName, LapCompletedIncoming lap, uint latencyMilliseconds = 0)
    {
        if (entryCar.IsSpectator)
        {
            Log.Warning("Ignoring lap packet from spectator {ParticipantName} ({SessionId})",
                participantName, entryCar.SessionId);
            return null;
        }
        _configuration.Server.DynamicTrack.TotalLapCount++;
        var session = CurrentSession;
        if (!RecordLap(entryCar, participantName, lap, latencyMilliseconds))
            return null;

        HistoryLap?.Invoke(session, entryCar, lap.LapTime, lap.Cuts == 0);
        var packet = CreateLapCompletedPacket(entryCar.SessionId, lap.LapTime, lap.Cuts);
        _entryCarManager.BroadcastPacket(packet);
        return packet;
    }

    private bool RecordLap(EntryCar entryCar, string participantName, LapCompletedIncoming lap, uint latencyMilliseconds)
    {
        int timestamp = (int)ServerTimeMilliseconds;

        var entryCarResult = CurrentSession.Results?[entryCar.SessionId] ?? throw new InvalidOperationException("Current session does not have results set");

        if (entryCarResult.HasCompletedLastLap)
        {
            Log.Debug("Lap rejected by {ParticipantName}, already finished", participantName);
            return false;
        }

        if (CurrentSession.Configuration.Type == SessionType.Race
            && entryCarResult.NumLaps >= CurrentSession.Configuration.Laps
            && !CurrentSession.Configuration.IsTimedRace)
        {
            Log.Debug("Lap rejected by {ParticipantName}, race over", participantName);
            return false;
        }

        Log.Information("Lap completed by {ParticipantName}, {NumCuts} cuts, laptime {LapTime}", participantName, lap.Cuts, TimeSpan.FromMilliseconds(lap.LapTime).ToString(@"mm\:ss\.ffff"));

        CurrentSession.Pace?.Record(entryCar.SessionId, entryCar.Client?.RaceTicket ?? 0, lap.LapTime, lap.Cuts == 0);
        if (CurrentSession.Configuration.Type == SessionType.Race || lap.Cuts == 0)
        {
            entryCarResult.LastLap = lap.LapTime;
            entryCarResult.NumLaps++;
            entryCarResult.TotalTime = (uint)Math.Max(0, CurrentSession.SessionTimeMilliseconds - latencyMilliseconds / 2);

            if (lap.LapTime < entryCarResult.BestLap)
            {
                entryCarResult.BestLap = lap.LapTime;
            }

            var oldLeaderLapCount = CurrentSession.LeaderLapCount;
            if (entryCarResult.NumLaps > CurrentSession.LeaderLapCount)
            {
                CurrentSession.LeaderLapCount = entryCarResult.NumLaps;
            }

            if (CurrentSession.Configuration.Type == SessionType.Race)
            {
                RaceParticipantPolicy.RefreshClassification(CurrentSession.Results);
            }

            if (CurrentSession.SessionOverFlag)
            {
                if (CurrentSession.Configuration is { Type: SessionType.Race, IsTimedRace: true })
                {
                    if (_configuration.Server.HasExtraLap)
                    {
                        if (entryCarResult.NumLaps <= oldLeaderLapCount)
                        {
                            entryCarResult.HasCompletedLastLap = CurrentSession.LeaderHasCompletedLastLap;
                        }
                        else if (CurrentSession.TargetLap > 0)
                        {
                            if (entryCarResult.NumLaps >= CurrentSession.TargetLap)
                            {
                                CurrentSession.LeaderHasCompletedLastLap = true;
                                entryCarResult.HasCompletedLastLap = true;
                            }
                        }
                        else
                        {
                            CurrentSession.TargetLap = entryCarResult.NumLaps + 1;
                        }
                    }
                    else if (entryCarResult.NumLaps <= oldLeaderLapCount)
                    {
                        entryCarResult.HasCompletedLastLap = CurrentSession.LeaderHasCompletedLastLap;
                    }
                    else
                    {
                        CurrentSession.LeaderHasCompletedLastLap = true;
                        entryCarResult.HasCompletedLastLap = true;
                    }
                }
                else
                {
                    entryCarResult.HasCompletedLastLap = true;
                }
            }

            if (CurrentSession.Configuration.Type != SessionType.Race)
            {
                if (CurrentSession.EndTimeMilliseconds != 0)
                {
                    entryCarResult.HasCompletedLastLap = true;
                }
            }
            else if (CurrentSession.Configuration.IsTimedRace)
            {
                if (CurrentSession is { LeaderHasCompletedLastLap: true, EndTimeMilliseconds: 0 })
                {
                    CurrentSession.EndTimeMilliseconds = timestamp;
                }
            }
            else if (entryCarResult.NumLaps != CurrentSession.Configuration.Laps)
            {
                if (CurrentSession.EndTimeMilliseconds == 0)
                    return true;
                entryCarResult.HasCompletedLastLap = true;
            }
            else switch (entryCarResult.HasCompletedLastLap)
            {
                case false:
                    if (CurrentSession.EndTimeMilliseconds == 0)
                        CurrentSession.EndTimeMilliseconds = timestamp;
                    entryCarResult.HasCompletedLastLap = true;
                    break;
                case true when CurrentSession.EndTimeMilliseconds == 0:
                    return true;
                case true:
                    entryCarResult.HasCompletedLastLap = true;
                    break;
            }

            return true;
        }

        if (CurrentSession.EndTimeMilliseconds == 0)
            return true;

        entryCarResult.HasCompletedLastLap = true;
        return false;
    }

    public LapCompletedOutgoing CreateLapCompletedPacket(byte sessionId, uint lapTime, int cuts)
    {
        if (CurrentSession.Results == null)
            throw new InvalidOperationException("Current session does not have results set");

        var laps = BuildClassificationLaps(CurrentSession.Results, CurrentSession.Configuration.Type);

        return new LapCompletedOutgoing
        {
            SessionId = sessionId,
            LapTime = lapTime,
            Cuts = (byte)cuts,
            Laps = laps,
            TrackGrip = _weatherManager.Value.CurrentWeather.TrackGrip
        };
    }

    internal static LapCompletedOutgoing.CompletedLap[] BuildClassificationLaps(
        IReadOnlyDictionary<byte, EntryCarResult> results, SessionType sessionType)
    {
        return results
            .Where(result => !result.Value.IsSpectator)
            .OrderBy(result => string.IsNullOrEmpty(result.Value.Name))
            .ThenBy(result => result.Value.Name)
            .Select(result => new LapCompletedOutgoing.CompletedLap
            {
                SessionId = result.Key,
                LapTime = sessionType == SessionType.Race ? result.Value.TotalTime : result.Value.BestLap,
                NumLaps = (ushort)result.Value.NumLaps,
                HasCompletedLastLap = (byte)(result.Value.HasCompletedLastLap ? 1 : 0),
                RacePos = (byte)result.Value.RacePos,
            })
            .OrderBy(result => result.RacePos)
            .ToArray();
    }

    public void MarkParticipantDnf(EntryCar entryCar, string participantName)
    {
        if (entryCar.IsSpectator)
            return;
        var results = CurrentSession.Results;
        if (results == null || !results.TryGetValue(entryCar.SessionId, out var result))
            return;

        if (string.IsNullOrEmpty(result.Name))
            result.Name = participantName;
        result.IsDnf = true;
        result.HasCompletedLastLap = true;

        RaceParticipantPolicy.RefreshClassification(results);

        _entryCarManager.BroadcastPacket(CreateLapCompletedPacket(entryCar.SessionId, result.LastLap, 0));
        Log.Information("{ParticipantName} classified DNF after {CompletedLaps} laps", participantName, result.NumLaps);
    }

    private bool IsSessionOver()
    {
        if (CurrentSession.Configuration.Infinite)
        {
            return false;
        }

        if (CurrentSession.Configuration.Type == SessionType.Booking)
        {
            // TODO Currently unused, maybe for later, when i care about sessions without pickup mode :shrug:
            return CurrentSession.TimeLeftMilliseconds == 0;
        }

        if (CurrentSession.Configuration.Type is SessionType.Practice or SessionType.Qualifying)
        {
            return false;
        }

        var connectedCount = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            ? _entryCarManager.EntryCars.Count(car => !car.IsSpectator
                                                      && (car.AiControlled || car.Client is { HasSentFirstUpdate: true }))
            : _entryCarManager.ConnectedCars.Values.Count(car => !car.IsSpectator);
        
        int minimumDrivers = RequiredRacePlayers == 1 ? 1 : 2;
        switch (CurrentSession.Configuration.IsOpen)
        {
            case IsOpenMode.Closed when connectedCount < minimumDrivers:
                Log.Information("Skipping race session: didn't reach minimum player count before cutoff ({PlayerCount}/{MinimumDrivers}). Use 'IS_OPEN=1' to allow joining during the race", connectedCount, minimumDrivers);
                return true;
            case IsOpenMode.Closed:
                return false;
            case IsOpenMode.CloseAtStart when connectedCount >= minimumDrivers ||
                                              ServerTimeMilliseconds <= CurrentSession.StartTimeMilliseconds:
                return false;
            case IsOpenMode.Open when connectedCount > 0 ||
                                      ServerTimeMilliseconds <= CurrentSession.StartTimeMilliseconds:
                return false;
        }
        
        Log.Information("Skipping race session: no player connected");
        return true;
    }

    private void CalcOverTime()
    {
        if (_entryCarManager.EntryCars.Where(car => !car.IsSpectator)
            .All(c => c.Client == null && !c.AiControlled))
        {
            CurrentSession.OverTimeMilliseconds = 0;
            return;
        }

        if (CurrentSession.Configuration.Type == SessionType.Race)
        {
            var overTimeMilliseconds = _configuration.Server.RaceOverTime * 1000L;
            if (CurrentSession.OverTimeMilliseconds == 0)
                CurrentSession.OverTimeMilliseconds = overTimeMilliseconds;

            if (CurrentSession.OverTimeMilliseconds == overTimeMilliseconds)
            {
                var participants = _entryCarManager.EntryCars
                    .Where(car => CurrentSession.Results?.ContainsKey(car.SessionId) == true)
                    .Select(car => (
                        Active: car.AiControlled || car.Client is { HasSentFirstUpdate: true },
                        Result: CurrentSession.Results![car.SessionId]));
                if (RaceParticipantPolicy.HasUnfinishedActiveParticipant(participants))
                {
                    return;
                }
            }
        }
        else
        {
            var overTimeMilliseconds = ServerTimeMilliseconds / 100 * _configuration.Server.QualifyMaxWait;
            if (CurrentSession.OverTimeMilliseconds == 0 || CurrentSession.OverTimeMilliseconds > overTimeMilliseconds)
                CurrentSession.OverTimeMilliseconds = overTimeMilliseconds;

            if (_entryCarManager.EntryCars
                .Where(c => c.Client is { HasSentFirstUpdate: true })
                .Any(car => CurrentSession.Results?[car.SessionId] is { HasCompletedLastLap: false }
                            && car.Status.Velocity.LengthSquared() > 5))
            {
                return;
            }
        }

        CurrentSession.OverTimeMilliseconds = 1;
    }

    private void OnClientConnected(ACTcpClient client, EventArgs eventArgs)
    {
        if (client.EntryCar.IsSpectator)
        {
            if (CurrentSession.Results != null)
                CurrentSession.Results[client.SessionId] = CreateSpectatorResult(client);
            Log.Information("{ClientName} joined spectator slot {SessionId}", client.Name, client.SessionId);
            return;
        }

        if (IsFirstHumanSessionRestartEnabled)
            client.FirstUpdateSent += OnClientFirstUpdateSent;

        var currentResult = CurrentSession.Results;
        bool wasHeldForDriverChange = ReleaseDriverChangeHold(client.SessionId);

        if (currentResult != null
            && currentResult.TryGetValue(client.SessionId, out var previousResult)
            && previousResult.Guid != client.Guid)
        {
            if (wasHeldForDriverChange
                && CurrentSession.Configuration.Type == SessionType.Race
                && RaceParticipantPolicy.ShouldContinueResult(client.EntryCar.AllowedGuids, previousResult, client.Guid))
            {
                string previousDriver = previousResult.Name;
                RaceParticipantPolicy.HandOverResult(previousResult, client.Guid, client.Name ?? "",
                    client.Team ?? "", client.NationCode ?? "");
                Log.Information("Driver change in race slot {SessionId}: {ClientName} takes over from {PreviousDriver} with {CompletedLaps} laps",
                    client.SessionId, client.Name, previousDriver, previousResult.NumLaps);
                return;
            }

            var replacement = new EntryCarResult(client);
            if (CurrentSession.Configuration.Type == SessionType.Race)
            {
                CurrentSession.LeaderLapCount = RaceParticipantPolicy.ReplaceParticipant(
                    currentResult, client.SessionId, replacement);
                CurrentSession.LeaderHasCompletedLastLap = currentResult.Values.Any(result =>
                    result.NumLaps == CurrentSession.LeaderLapCount && result.HasCompletedLastLap);
                _entryCarManager.BroadcastPacket(CreateLapCompletedPacket(client.SessionId, 0, 0));

                if ((previousResult.Guid & (1UL << 63)) != 0)
                {
                    Log.Information("{ClientName} replaced {BotName} in race slot {SessionId} and starts with a fresh result",
                        client.Name, previousResult.Name, client.SessionId);
                }
            }
            else
            {
                currentResult[client.SessionId] = replacement;
            }
        }

        if (!IsFirstHumanSessionRestartEnabled || wasHeldForDriverChange)
            return;

        bool rosterIsBotCapable = client.EntryCar.AiMode == AiMode.Auto
                                  && _entryCarManager.EntryCars.Any(car =>
                                      car.Client == null && car.AiMode is AiMode.Auto or AiMode.Fixed)
                                  && _entryCarManager.EntryCars.Where(car => !car.IsSpectator).All(car =>
                                      car.Client != null || car.AiMode is AiMode.Auto or AiMode.Fixed);
        lock (_firstHumanRestartLock)
        {
            if (_firstHumanRestartGate.TrySchedule(true, ConnectedDriverCount, rosterIsBotCapable))
            {
                _firstHumanRestartPending = true;
                Log.Information("First human joined a bot-only server; current session will restart after client synchronization");
            }
        }
    }

    private bool IsFirstHumanSessionRestartEnabled =>
        RequiredRacePlayers == 0 && _configuration.Extra.AiParams is
            { Behavior: AiBehaviorMode.Race, Race.RestartSessionOnFirstHumanConnect: true };

    private void OnClientFirstUpdateSent(ACTcpClient client, EventArgs eventArgs)
    {
        client.FirstUpdateSent -= OnClientFirstUpdateSent;
        TryRestartPendingFirstHumanSession();
    }

    private void OnClientDisconnected(ACTcpClient client, EventArgs eventArgs)
    {
        client.FirstUpdateSent -= OnClientFirstUpdateSent;

        if (client.EntryCar.IsSpectator)
        {
            if (CurrentSession.Results != null)
                CurrentSession.Results[client.SessionId] = CreateSpectatorResult(null);
            return;
        }

        TryHoldForDriverChange(client.EntryCar);

        lock (_firstHumanRestartLock)
        {
            int connectedHumanCount = ConnectedDriverCount;
            // A car waiting for its next driver is still part of this race; re-arming would let
            // the teammate's connection restart the whole session.
            if (!HasDriverChangeHolds)
                _firstHumanRestartGate.UpdateConnectedHumanCount(connectedHumanCount);
            if (connectedHumanCount == 0)
                _firstHumanRestartPending = false;
        }

        TryRestartPendingFirstHumanSession();
    }

    /// <summary>
    /// Starts the driver-change grace period for a reserved car whose driver left a running race.
    /// Idempotent: AiBehavior and this manager both ask on disconnect, in either order.
    /// </summary>
    public bool TryHoldForDriverChange(EntryCar entryCar)
        => TryHoldForDriver(entryCar, ServerTimeMilliseconds + _configuration.Extra.DriverSwapGraceSeconds * 1000L,
            "a driver change");

    /// <summary>
    /// A reserved team car that is empty when a race session begins waits for its first driver until the
    /// driver change time after the start, so a teammate who is late can still join (from the pits).
    /// </summary>
    private void HoldEmptyTeamCarsForLateStart()
    {
        if (CurrentSession.Configuration.Type != SessionType.Race)
            return;
        long deadline = CurrentSession.StartTimeMilliseconds + _configuration.Extra.DriverSwapGraceSeconds * 1000L;
        foreach (var entryCar in _entryCarManager.EntryCars)
        {
            if (!entryCar.IsSpectator && entryCar.Client == null && entryCar.AllowedGuids.Count > 0)
                TryHoldForDriver(entryCar, deadline, "its first driver");
        }
    }

    private bool TryHoldForDriver(EntryCar entryCar, long deadline, string waitingFor)
    {
        if (entryCar.IsSpectator || entryCar.Client != null)
            return false;

        lock (_driverChangeLock)
        {
            if (_driverChangeDeadlines.ContainsKey(entryCar.SessionId))
                return true;

            EntryCarResult? result = null;
            CurrentSession.Results?.TryGetValue(entryCar.SessionId, out result);
            int graceSeconds = _configuration.Extra.DriverSwapGraceSeconds;
            if (!RaceParticipantPolicy.CanHoldForDriverChange(graceSeconds,
                    CurrentSession.Configuration.Type == SessionType.Race,
                    CurrentSession.EndTimeMilliseconds != 0 || CurrentSession.IsStoppedByRaceControl,
                    entryCar.AllowedGuids, result))
                return false;

            _driverChangeDeadlines[entryCar.SessionId] = deadline;
            Log.Information("Race slot {SessionId} ({ParticipantName}) is waiting up to {Seconds}s for {WaitingFor}",
                entryCar.SessionId, string.IsNullOrWhiteSpace(result!.Name) ? "empty team car" : result.Name,
                Math.Max(0, (deadline - ServerTimeMilliseconds) / 1000), waitingFor);
            return true;
        }
    }

    public bool IsAwaitingDriverChange(EntryCar entryCar)
    {
        lock (_driverChangeLock)
            return _driverChangeDeadlines.ContainsKey(entryCar.SessionId);
    }

    /// <summary>True when a free reserved car listing this driver is waiting for its next driver.</summary>
    public bool IsAwaitingDriverChange(ulong guid)
    {
        lock (_driverChangeLock)
        {
            return _driverChangeDeadlines.Count > 0
                   && _entryCarManager.EntryCars.Any(car => car.Client == null
                                                           && car.AllowedGuids.Contains(guid)
                                                           && _driverChangeDeadlines.ContainsKey(car.SessionId));
        }
    }

    /// <summary>Remaining grace time per waiting car, for Race Control's live view.</summary>
    public IReadOnlyDictionary<byte, long> GetDriverChangeRemainingMilliseconds()
    {
        long now = ServerTimeMilliseconds;
        lock (_driverChangeLock)
            return _driverChangeDeadlines.ToDictionary(hold => hold.Key, hold => Math.Max(0, hold.Value - now));
    }

    private bool HasDriverChangeHolds
    {
        get
        {
            lock (_driverChangeLock)
                return _driverChangeDeadlines.Count > 0;
        }
    }

    private bool ReleaseDriverChangeHold(byte sessionId)
    {
        lock (_driverChangeLock)
            return _driverChangeDeadlines.Remove(sessionId);
    }

    private void ExpireDriverChangeHolds()
    {
        byte[] expired;
        lock (_driverChangeLock)
        {
            if (_driverChangeDeadlines.Count == 0)
                return;
            expired = RaceParticipantPolicy.ExpiredDriverChangeHolds(_driverChangeDeadlines, ServerTimeMilliseconds).ToArray();
            foreach (var sessionId in expired)
                _driverChangeDeadlines.Remove(sessionId);
        }

        foreach (var sessionId in expired)
        {
            var entryCar = _entryCarManager.EntryCars[sessionId];
            if (entryCar.Client != null)
                continue;
            string name = CurrentSession.Results?.TryGetValue(sessionId, out var result) == true
                          && !string.IsNullOrWhiteSpace(result.Name)
                ? result.Name
                : $"Team car {sessionId + 1}";
            Log.Information("No driver change for race slot {SessionId} within the grace period", sessionId);
            MarkParticipantDnf(entryCar, name);
        }

        if (expired.Length > 0 && !HasDriverChangeHolds)
        {
            lock (_firstHumanRestartLock)
                _firstHumanRestartGate.UpdateConnectedHumanCount(ConnectedDriverCount);
        }
    }

    private void ClearDriverChangeHolds()
    {
        lock (_driverChangeLock)
            _driverChangeDeadlines.Clear();
    }

    private void TryRestartPendingFirstHumanSession()
    {
        lock (_firstHumanRestartLock)
        {
            if (!_firstHumanRestartPending
                || ConnectedDriverCount == 0
                || _entryCarManager.ConnectedCars.Values.Any(car => !car.IsSpectator
                    && car.Client is not { HasSentFirstUpdate: true }))
            {
                return;
            }

            _firstHumanRestartPending = false;
        }

        if (RestartSession())
        {
            Log.Information("Restarted current session for the first human joining the bot-only server");
            return;
        }

        lock (_firstHumanRestartLock)
        {
            if (ConnectedDriverCount > 0)
                _firstHumanRestartPending = true;
        }

        // A second client can secure a slot between the readiness check and RestartSession().
        // Re-check immediately in case that client already finished its first update.
        TryRestartPendingFirstHumanSession();
    }

    public void SetSession(int sessionId)
    {
        lock (_sessionTransitionLock)
            RequestSessionTransition(new(sessionId, MustInvertGrid, IsLastRaceInverted));
    }

    private void ApplySession(int sessionId)
    {
        // TODO reset sun angle

        var previousSession = CurrentSession;
        Dictionary<byte, EntryCarResult>? previousSessionResults = CurrentSession?.Results; // breaks with CurrentSession.Result don't believe the IDE

        ClearDriverChangeHolds();
        CurrentSession = _sessionStateFactory(_configuration.Sessions[sessionId]);
        CurrentSession.Results = new Dictionary<byte, EntryCarResult>();
        CurrentSession.StartTimeMilliseconds = ServerTimeMilliseconds;

        foreach (var entryCar in _entryCarManager.EntryCars)
        {
            if (entryCar.IsSpectator)
            {
                CurrentSession.Results.Add(entryCar.SessionId, CreateSpectatorResult(entryCar.Client));
                continue;
            }
            bool isBotParticipant = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
                ? RaceParticipantPolicy.ShouldControlSlot(entryCar.AiMode, entryCar.Client != null)
                : entryCar.AiControlled;
            var result = entryCar.Client != null
                ? new EntryCarResult(entryCar.Client)
                : isBotParticipant
                    ? new EntryCarResult((1UL << 63) | entryCar.SessionId, entryCar.AiName ?? $"Bot {entryCar.SessionId}")
                    : new EntryCarResult(null);
            CurrentSession.Results.Add(entryCar.SessionId, result);
        }

        var sessionLength = CurrentSession.Configuration switch
        {
            { Infinite: true } => "Infinite",
            { IsTimedRace: false } => $"{CurrentSession.Configuration.Laps} laps",
            _ => $"{CurrentSession.Configuration.Time} minutes"
        };
        Log.Information("Next session: {SessionName} - Length: {Length}", CurrentSession.Configuration.Name, sessionLength);

        if (CurrentSession.Configuration.Type == SessionType.Race)
        {
            CurrentSession.StartTimeMilliseconds = ServerTimeMilliseconds + (CurrentSession.Configuration.WaitTime * 1000);
        }
        else
        {
            IsLastRaceInverted = false;
        }

        HoldEmptyTeamCarsForLateStart();

        _configuration.Server.DynamicTrack.TransferSession();
        // TODO weather

        int invertedCount = 0;
        if (previousSessionResults == null)
        {
            CurrentSession.Grid = _entryCarManager.EntryCars
                .OrderBy(car => car.IsSpectator)
                .ThenBy(car => car.SessionId)
                .ToArray();
        }
        else
        {
            var grid = previousSessionResults
                .Where(result => !result.Value.IsSpectator)
                .OrderBy(result => result.Value.BestLap)
                .Select(result => _entryCarManager.EntryCars[result.Key])
                .ToList();

            if (MustInvertGrid)
            {
                var inverted = previousSessionResults
                    .Where(result => !result.Value.IsSpectator)
                    .Take(_configuration.Server.InvertedGridPositions)
                    .OrderByDescending(result => result.Value.BestLap)
                    .Select(result => _entryCarManager.EntryCars[result.Key])
                    .ToList();

                for (var i = 0; i < inverted.Count; i++)
                {
                    grid[i] = inverted[i];
                }

                Log.Information("Inverted {Slots} grid slots", inverted.Count);

                invertedCount = inverted.Count;
            }

            grid.AddRange(_entryCarManager.EntryCars.Where(car => car.IsSpectator)
                .OrderBy(car => car.SessionId));

            CurrentSession.Grid = grid;
        }

        SessionChanged?.Invoke(this, new SessionChangedEventArgs(previousSession, CurrentSession, invertedCount));
        SendCurrentSession();

        Log.Information("Switching session to id {Id}", sessionId);
    }

    public bool RestartSession()
    {
        lock (_sessionTransitionLock)
        {
            if (!RaceGateApplies(CurrentSessionIndex) && HasLoadingDrivers())
                return false;
            RequestSessionTransition(new(CurrentSessionIndex, MustInvertGrid, IsLastRaceInverted, RefreshBots: true));
            return true;
        }
    }

    public bool StartRaceFromControl()
    {
        int raceSessionId = _configuration.Sessions.FindIndex(session => session.Type == SessionType.Race);
        if (raceSessionId < 0)
            return false;

        lock (_sessionTransitionLock)
            RequestSessionTransition(new(raceSessionId, MustInvertGrid, IsLastRaceInverted));
        return true;
    }

    public bool RestartRaceFromControl()
    {
        lock (_sessionTransitionLock)
        {
            int raceSessionId = CurrentSession.Configuration.Type == SessionType.Race
                ? CurrentSessionIndex
                : _configuration.Sessions.FindIndex(session => session.Type == SessionType.Race);
            if (raceSessionId < 0)
                return false;
            RequestSessionTransition(new(raceSessionId, MustInvertGrid, IsLastRaceInverted, RefreshBots: true));
            return true;
        }
    }

    private void RefreshRestartedRaceBotClients()
    {
        if (_configuration.Extra.AiParams.Behavior != AiBehaviorMode.Race)
            return;

        int refreshed = 0;
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (car.RefreshAiClientRepresentationAfterRestart())
                refreshed++;
        }

        if (refreshed > 0)
            Log.Debug("Reset client interpolation for {BotCount} race bots after session restart", refreshed);
    }

    public bool StopRaceFromControl()
    {
        lock (_sessionTransitionLock)
        {
            if (CurrentSession.Configuration.Type != SessionType.Race)
                return false;

            _pendingRaceTransition = null;
            CurrentSession.IsStoppedByRaceControl = true;
            CurrentSession.EndTimeMilliseconds = ServerTimeMilliseconds;
            ClearDriverChangeHolds();
            if (CurrentSession.Results != null)
            {
                MarkUnfinishedParticipantsDnf(CurrentSession.Results);
                RaceParticipantPolicy.RefreshClassification(CurrentSession.Results);
            }
            SendSessionOver();
            Log.Information("Race Control stopped race session {SessionId}", CurrentSessionIndex);
            return true;
        }
    }

    internal static void MarkUnfinishedParticipantsDnf(IDictionary<byte, EntryCarResult> results)
    {
        foreach (var result in results.Values.Where(result => !result.IsSpectator
                                                               && !result.HasCompletedLastLap))
            result.IsDnf = true;
    }

    internal bool TryHostTransition(SessionState expected, byte action, bool hillclimb)
    {
        lock (_sessionTransitionLock)
        {
            if (CurrentSession != expected) return false;
            if (action == RaceHostCommandPacket.ForceStart)
            {
                if (_pendingRaceTransition is not { } transition || HasLoadingDrivers()) return false;
                ApplySessionTransition(transition);
                SendRaceWaitNotice(0, 0);
                return true;
            }
            if (IsWaitingForRacePlayers || CurrentSessionIndex < 0) return false;
            if (action == RaceHostCommandPacket.Restart) return RestartSession();
            if (action == RaceHostCommandPacket.Extend)
            {
                if (expected.SessionOverFlag || expected.HasSentRaceOverPacket || expected.LeaderHasCompletedLastLap
                    || expected.EndTimeMilliseconds != 0 || expected.IsStoppedByRaceControl
                    || expected.Configuration.Extended(hillclimb) is not { } extended) return false;
                expected.Configuration = extended;
                // Sending CurrentSessionUpdate here would return every driver to the pits.
                _entryCarManager.BroadcastChat(extended.Laps > 0
                    ? $"[Race Control] Race extended to {extended.Laps} laps."
                    : $"[Race Control] Session extended to {extended.Time} minutes.");
                return true;
            }

            // NextSession may loop or shut down at the end of a schedule. Never do that on Skip.
            return action == RaceHostCommandPacket.Skip
                   && expected.Configuration.Type is SessionType.Practice or SessionType.Qualifying
                   && CurrentSessionIndex + 1 < _configuration.Sessions.Count && NextSession();
        }
    }

    public bool NextSession()
    {
        lock (_sessionTransitionLock)
        {
            if (_pendingRaceTransition is not null)
                return true;

            int nextIndex = CurrentSessionIndex + 1;
            bool wraps = nextIndex == _configuration.Sessions.Count;
            bool invertGrid = false;
            bool lastRaceInverted = IsLastRaceInverted;
            if (wraps)
            {
                bool invertRace = CurrentSession.Configuration.Type == SessionType.Race
                                  && _configuration.Server.InvertedGridPositions != 0;
                if (!_configuration.Server.Loop && (!invertRace || lastRaceInverted))
                {
                    if (HasLoadingDrivers())
                        return false;
                    Log.Information("Set LOOP_MODE=1 in the server_cfg.ini to loop sessions");
                    _applicationLifetime.StopApplication();
                    return false;
                }

                nextIndex = 0;
                if (invertRace && _configuration.Sessions.Count <= 1)
                {
                    invertGrid = true;
                }
                else if (invertRace && !lastRaceInverted)
                {
                    invertGrid = true;
                    lastRaceInverted = true;
                    nextIndex = CurrentSessionIndex;
                }
            }

            if (!RaceGateApplies(nextIndex) && HasLoadingDrivers())
                return false;
            if (wraps && _configuration.Server.Loop)
                Log.Information("Looping sessions");
            RequestSessionTransition(new(nextIndex, invertGrid, lastRaceInverted));
            return true;
        }
    }

    public int CountReadyRacePlayers() => RequiredRacePlayers == 0 ? 0 : CountReadyRacePlayers(
        _entryCarManager.ConnectedCars.Values.Select(car =>
        {
            var client = car.Client;
            return (client?.Guid ?? 0, car.IsSpectator, client is
            {
                IsConnected: true, HasSentFirstUpdate: true, ChecksumStatus: ChecksumStatus.Succeeded
            });
        }), _registeredRaceDrivers);

    internal static int CountReadyRacePlayers(IEnumerable<(ulong Guid, bool Spectator, bool Ready)> players,
        IReadOnlySet<ulong> registeredDrivers) => players
        .Where(player => player is { Ready: true, Spectator: false, Guid: not 0 }
                         && (registeredDrivers.Count == 0 || registeredDrivers.Contains(player.Guid)))
        .Select(player => player.Guid).Distinct().Count();

    private bool RaceGateApplies(int sessionId) => RequiredRacePlayers > 0
        && _configuration.Sessions[sessionId].Type == SessionType.Race;

    private bool HasLoadingDrivers() => _entryCarManager.EntryCars.Any(car => !car.IsSpectator
        && car.Client is { HasSentFirstUpdate: false });

    private void RequestSessionTransition(SessionTransition transition)
    {
        if (RaceGateApplies(transition.Index) && (CountReadyRacePlayers() < RequiredRacePlayers || HasLoadingDrivers()))
        {
            if (_pendingRaceTransition is null)
                Log.Information("Waiting for {RequiredRacePlayers} ready human drivers before switching to race session {SessionId}",
                    RequiredRacePlayers, transition.Index);
            _pendingRaceTransition = transition;
            return;
        }
        ApplySessionTransition(transition);
    }

    private void TryApplyPendingRaceTransition()
    {
        if (_pendingRaceTransition is null && _lastRaceWaitNotice.Required == 0)
            return;
        lock (_sessionTransitionLock)
        {
            if (_pendingRaceTransition is { } transition)
            {
                int ready = CountReadyRacePlayers();
                if (ready < RequiredRacePlayers || HasLoadingDrivers())
                {
                    SendRaceWaitNotice(ready, RequiredRacePlayers);
                    return;
                }

                ApplySessionTransition(transition);
            }

            SendRaceWaitNotice(0, 0);
        }
    }

    private void SendRaceWaitNotice(int ready, int required)
    {
        if (!_configuration.Extra.EnableClientMessages)
            return;

        long now = ServerTimeMilliseconds;
        var counts = (Ready: ready, Required: required);
        if (counts == _lastRaceWaitNotice && (required == 0 || now < _nextRaceWaitNoticeAt))
            return;

        _lastRaceWaitNotice = counts;
        // Refresh while waiting so a driver whose HUD just loaded receives the current count.
        _nextRaceWaitNoticeAt = now + 2000;
        _entryCarManager.BroadcastPacket(new RaceWaitNoticePacket { Ready = (byte)ready, Required = (byte)required });
    }

    private void ApplySessionTransition(SessionTransition transition)
    {
        _pendingRaceTransition = null;
        CurrentSessionIndex = transition.Index;
        MustInvertGrid = transition.InvertGrid;
        IsLastRaceInverted = transition.LastRaceInverted;
        ApplySession(transition.Index);
        if (transition.RefreshBots)
            RefreshRestartedRaceBotClients();
    }

    private sealed record SessionTransition(int Index, bool InvertGrid, bool LastRaceInverted, bool RefreshBots = false);

    public void SendCurrentSession(ACTcpClient? target = null)
    {
        var packet = new CurrentSessionUpdate
        {
            CurrentSession = CurrentSession.Configuration,
            Grid = CurrentSession.Grid,
            TrackGrip = _weatherManager.Value.CurrentWeather.TrackGrip
        };

        if (target == null)
        {
            foreach (var car in _entryCarManager.EntryCars.Where(c => c.Client is { HasSentFirstUpdate: true }))
            {
                packet.StartTime = CurrentSession.StartTimeMilliseconds - car.TimeOffset;
                car.Client?.SendPacket(packet);
            }
        }
        else
        {
            target.SendPacket(packet);
        }
    }

    private void SendSessionStart()
    {
        if (ServerTimeMilliseconds >= CurrentSession.StartTimeMilliseconds + 5000
            && ServerTimeMilliseconds - CurrentSession.LastRaceStartUpdateMilliseconds <= 1000) return;

        foreach (var car in _entryCarManager.EntryCars.Where(c => c.Client is { HasSentFirstUpdate: true }))
        {
            car.Client?.SendPacketUdp(new RaceStart()
            {
                StartTime = (int)(CurrentSession.StartTimeMilliseconds - car.TimeOffset),
                TimeOffset = (uint)(ServerTimeMilliseconds - car.TimeOffset),
                Ping = car.Ping,
            });
        }

        CurrentSession.LastRaceStartUpdateMilliseconds = ServerTimeMilliseconds;
    }

    private void SendSessionOver()
    {
        if (CurrentSession.Results != null)
            _entryCarManager.BroadcastPacket(new RaceOver
            {
                IsRace = CurrentSession.Configuration.Type == SessionType.Race,
                PickupMode = true,
                Results = CurrentSession.Results
                    .Where(result => !result.Value.IsSpectator)
                    .ToDictionary(result => result.Key, result => result.Value)
            });

        CurrentSession.HasSentRaceOverPacket = true;
        CurrentSession.OverTimeMilliseconds = ServerTimeMilliseconds;
    }

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken)
    {
        _timeSource.Start();
        NextSession();
        
        return Task.CompletedTask;
    }

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private int ConnectedDriverCount =>
        _entryCarManager.ConnectedCars.Values.Count(car => !car.IsSpectator);

    private static EntryCarResult CreateSpectatorResult(IClient? client) => new(client)
    {
        IsSpectator = true,
        HasCompletedLastLap = true,
        RacePos = byte.MaxValue,
    };
}
