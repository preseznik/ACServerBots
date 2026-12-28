using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Numerics;
using AssettoServer.Server.Ai.Splines;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Runtime;
using AssettoServer.Server.Weather;
using AssettoServer.Shared.Model;
using AssettoServer.Shared.Network.Packets.Incoming;
using AssettoServer.Shared.Network.Packets.Outgoing;
using AssettoServer.Shared.Utils;
using AssettoServer.Utils;
using JPBotelho;
using Serilog;
using SunCalcNet.Model;

namespace AssettoServer.Server.Ai;

public partial class AiState : IDisposable
{
    public CarStatus Status { get; } = new();
    public bool Initialized { get; private set; }

    public int CurrentSplinePointId
    {
        get => _currentSplinePointId;
        private set
        {
            _spline.SlowestAiStates.Enter(value, this);
            _spline.SlowestAiStates.Leave(_currentSplinePointId, this);
            _currentSplinePointId = value;
        }
    }

    private int _currentSplinePointId;
    
    public long SpawnProtectionEnds { get; set; }
    public float SafetyDistanceSquared { get; set; } = 20 * 20;
    public float Acceleration { get; set; }
    public float CurrentSpeed { get; private set; }
    public float TargetSpeed { get; private set; }
    public float InitialMaxSpeed { get; private set; }
    internal double? RaceLapProgress => _raceLayout is { LengthMeters: > 0 }
        ? _raceLayout.DistanceFromStart(CurrentSplinePointId,
            _currentVecLength > 1e-5f ? _currentVecProgress / _currentVecLength : 0, _spline.Points) / _raceLayout.LengthMeters
        : null;
    public float MaxSpeed { get; private set; }
    public Color Color { get; private set; }
    public byte SpawnCounter { get; private set; }
    public float ClosestAiObstacleDistance { get; private set; }
    public float PhysicalLateralOffsetMeters { get; private set; }
    public float MaximumAbsoluteLateralOffsetMeters { get; private set; }
    public float MaximumPassSeparationMeters { get; private set; }
    public int PassCommitCount { get; private set; }
    public int SeparatedPassCount { get; private set; }
    public int CompletedPassCount { get; private set; }
    public int StoppedObstaclePassCommitCount { get; private set; }
    public int StoppedObstaclePassCompletedCount { get; private set; }
    public float SteeringAngleRadians => _steeringAngleRadians;
    public byte? OvertakeTargetSessionId => _overtakeTargetSessionId;
    public bool IsOvertaking => _overtakeTargetSessionId.HasValue;
    public bool PassingLeft => _passingLeft;
    public bool IsStoppedForObstacle => _stoppedForObstacle;
    public EntryCar EntryCar { get; }

    private const float WalkingSpeed = 10 / 3.6f;

    private Vector3 _startTangent;
    private Vector3 _endTangent;

    private float _currentVecLength;
    private float _currentVecProgress;
    private long _lastTick;
    private bool _stoppedForObstacle;
    private long _stoppedForObstacleSince;
    private long _ignoreObstaclesUntil;
    private long _stoppedForCollisionUntil;
    private long _obstacleHonkStart;
    private long _obstacleHonkEnd;
    private CarStatusFlags _indicator = 0;
    private int _nextJunctionId;
    private bool _junctionPassed;
    private float _endIndicatorDistance;
    private float _minObstacleDistance;
    private double _randomTwilight;
    private int _racePersonalitySeed;
    private RaceSplineLayout? _raceLayout;
    private RaceLapTracker? _raceLapTracker;
    private long _raceLapStartedAt;
    private long? _hillclimbStartedAt;
    private bool _holdingForRaceStart;
    private bool _launchRpmActive;
    private bool _gridLineMergePending;
    private bool _gridLineMergeStarted;
    private bool _gridLineMergeBlocked;
    private bool _gridPathBlendStarted;
    private float _gridLaunchDistanceMeters;
    private float _gridLaunchLateralOffsetMeters;
    private float _gridPathBlend;
    private Vector3 _gridLaunchOrigin;
    private Vector3 _gridLaunchForward;
    private float _lateralOffsetMeters;
    private float _targetLateralOffsetMeters;
    private float _baseLateralOffsetMeters;
    private (float Left, float Right)? _playerLaneLimits;
    private const float PlayerSideReserveMeters = 0.65f;
    private readonly List<(float GripSpeedSquared, float Length)> _brakingPath = [];
    private long _overtakeUntil;
    private byte? _overtakeTargetSessionId;
    private bool _currentPassSeparationRecorded;
    private bool _currentPassAccelerationClearanceRecorded;
    private long _passAccelerationClearanceSince;
    private bool _stoppedObstaclePass;
    private float _requiredPassSeparationMeters = RaceBotMath.MinimumPassingSeparationMeters;
    private float _passAccelerationSeparationMeters = RaceBotMath.MinimumPassAccelerationSeparationMeters;
    private float _committedPassLateralOffsetMeters;
    private float? _alternatePassLateralOffsetMeters;
    private long _lastPassContactManifoldCount;
    private long _passContactSince;
    private long _lastPassContactAt;
    private byte? _raceContactTargetSessionId;
    private long _raceContactPersistenceUntil;
    private long _blockedPassReverseUntil;
    private float _blockedPassReverseSteering;
    private int _blockedPassReplanCount;
    private long _stoppedPassRecoveryCooldownUntil;
    private long _stoppedPassAheadSince;
    private byte[] _stoppedPassClusterSessionIds = [];
    private bool _passingLeft;
    private bool _yieldingToPasser;
    private float _yieldSpeedReference;
    private long _returnToLineAt;
    private long _passCooldownUntil;
    private long _failedPassReturnUntil;
    private byte? _recentPassTargetSessionId;
    private long _recentPassPairUntil;
    private int _overtakeExtensionCount;
    private Vector3 _physicsLastPosition;
    private int _physicsRecoveryCount;
    private float _steeringAngleRadians;

    private readonly ACServerConfiguration _configuration;
    private readonly SessionManager _sessionManager;
    private readonly EntryCarManager _entryCarManager;
    private readonly WeatherManager _weatherManager;
    private readonly AiSpline _spline;
    private readonly JunctionEvaluator _junctionEvaluator;
    private readonly RaceBotPhysicsWorld? _racePhysicsWorld;
    private readonly IRaceRandomSource _random;

    private readonly record struct RaceParticipantSnapshot(EntryCar Car, AiState? AiState,
        CarStatus Status, float Speed, RaceSplineProjection? Projection = null)
    {
        public bool ExternallyControlled => AiState == null
            || Car.GetRaceControlMode() != RaceControlBotControlMode.Automatic;
    }

    private readonly record struct RaceObstacleCandidate(RaceParticipantSnapshot Participant,
        float ClearanceMeters, float LongitudinalMeters, float LateralOffsetMeters,
        float RelativeLateralMeters, float HalfWidthMeters);

    private readonly record struct RaceObstacle(RaceParticipantSnapshot Participant, float ClearanceMeters,
        float LongitudinalMeters, float LateralOffsetMeters, float RelativeLateralMeters,
        RaceParticipantSnapshot PassTarget, float PassTargetLongitudinalMeters,
        float EnvelopeMinimumEdgeMeters, float EnvelopeMaximumEdgeMeters,
        bool IsStoppedCluster, int ClusterSize, byte[] ClusterSessionIds);

    private static readonly List<Color> CarColors =
    [
        Color.FromArgb(13, 17, 22),
        Color.FromArgb(19, 24, 31),
        Color.FromArgb(28, 29, 33),
        Color.FromArgb(12, 13, 24),
        Color.FromArgb(11, 20, 33),
        Color.FromArgb(151, 154, 151),
        Color.FromArgb(153, 157, 160),
        Color.FromArgb(194, 196, 198),
        Color.FromArgb(234, 234, 234),
        Color.FromArgb(255, 255, 255),
        Color.FromArgb(182, 17, 27),
        Color.FromArgb(218, 25, 24),
        Color.FromArgb(73, 17, 29),
        Color.FromArgb(35, 49, 85),
        Color.FromArgb(28, 53, 81),
        Color.FromArgb(37, 58, 167),
        Color.FromArgb(21, 92, 45),
        Color.FromArgb(18, 46, 43)
    ];

    public AiState(EntryCar entryCar, SessionManager sessionManager, WeatherManager weatherManager,
        ACServerConfiguration configuration, EntryCarManager entryCarManager, AiSpline spline,
        IRaceRandomSource random,
        RaceBotPhysicsWorld? racePhysicsWorld = null)
    {
        EntryCar = entryCar;
        _sessionManager = sessionManager;
        _weatherManager = weatherManager;
        _configuration = configuration;
        _entryCarManager = entryCarManager;
        _spline = spline;
        _random = random;
        _junctionEvaluator = new JunctionEvaluator(spline, random: random);
        _racePhysicsWorld = racePhysicsWorld;

        _lastTick = _sessionManager.ServerTimeMilliseconds;
    }

    ~AiState()
    {
        Despawn();
    }
    
    public void Dispose()
    {
        Despawn();
        GC.SuppressFinalize(this);
    }

    public void Despawn()
    {
        Initialized = false;
        _spline.SlowestAiStates.Leave(CurrentSplinePointId, this);
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
            _racePhysicsWorld?.RemoveBody(EntryCar.SessionId);
    }

    // The next planning step consumes the new ceiling. Never reset a moving car's velocity.
    internal void RefreshRacePace()
    {
        var ai = _configuration.Extra.AiParams;
        float ceiling = (EntryCar.RaceVehicleProfile?.TopSpeedMs ?? ai.MaxSpeedMs)
            * RaceBotMath.GridPaceFactor(ai.MaxSpeedVariationPercent, _racePersonalitySeed, EntryCar.RaceUsesFullPace);
        InitialMaxSpeed = RaceBotMath.StraightSpeedLimit(ceiling, EntryCar.RaceDifficulty, ai.Race.FullSpeedOnStraights);
    }

    private void SetRandomSpeed()
    {
        var ai = _configuration.Extra.AiParams;
        if (ai.Behavior == AiBehaviorMode.Race)
            RefreshRacePace();
        else
        {
            float variation = ai.MaxSpeedMs * ai.MaxSpeedVariationPercent;
            float offset = _spline.Points[CurrentSplinePointId].LeftId >= 0 ? ai.RightLaneOffsetMs : 0;
            InitialMaxSpeed = ai.MaxSpeedMs + offset - variation / 2 + (float)_random.NextDouble() * variation;
        }
        CurrentSpeed = InitialMaxSpeed;
        TargetSpeed = InitialMaxSpeed;
        MaxSpeed = InitialMaxSpeed;
    }

    private void SetRandomColor()
    {
        Color = CarColors[_random.Next(CarColors.Count)];
    }

    public void Teleport(int pointId, RaceGridPose? gridPose = null)
    {
        _junctionEvaluator.Clear();
        CurrentSplinePointId = pointId;
        if (!_junctionEvaluator.TryNext(CurrentSplinePointId, out var nextPointId))
            throw new InvalidOperationException($"Cannot get next spline point for {CurrentSplinePointId}");
        _currentVecLength = (_spline.Points[nextPointId].Position - _spline.Points[CurrentSplinePointId].Position).Length();
        _currentVecProgress = 0;
            
        CalculateTangents();

        _racePersonalitySeed = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            ? _random.Next(int.MaxValue)
            : EntryCar.SessionId;
        
        SetRandomSpeed();
        SetRandomColor();

        var minDist = _configuration.Extra.AiParams.MinAiSafetyDistanceSquared;
        var maxDist = _configuration.Extra.AiParams.MaxAiSafetyDistanceSquared;
        if (_configuration.Extra.AiParams.LaneCountSpecificOverrides.TryGetValue(_spline.GetLanes(CurrentSplinePointId).Length, out var overrides))
        {
            minDist = overrides.MinAiSafetyDistanceSquared;
            maxDist = overrides.MaxAiSafetyDistanceSquared;
        }
        
        if (EntryCar.MinAiSafetyDistanceMetersSquared.HasValue)
            minDist = EntryCar.MinAiSafetyDistanceMetersSquared.Value;
        if (EntryCar.MaxAiSafetyDistanceMetersSquared.HasValue)
            maxDist = EntryCar.MaxAiSafetyDistanceMetersSquared.Value;

        SpawnProtectionEnds = _sessionManager.ServerTimeMilliseconds + _random.Next(EntryCar.AiMinSpawnProtectionTimeMilliseconds, EntryCar.AiMaxSpawnProtectionTimeMilliseconds);
        SafetyDistanceSquared = _random.Next((int)Math.Round(minDist * (1.0f / _configuration.Extra.AiParams.TrafficDensity)),
            (int)Math.Round(maxDist * (1.0f / _configuration.Extra.AiParams.TrafficDensity)));
        _stoppedForCollisionUntil = 0;
        _ignoreObstaclesUntil = 0;
        _obstacleHonkEnd = 0;
        _obstacleHonkStart = 0;
        _indicator = 0;
        _randomTwilight = _random.NextSingle(0, 12) * Math.PI / 180.0;
        _nextJunctionId = -1;
        _junctionPassed = false;
        _endIndicatorDistance = 0;
        _lastTick = _sessionManager.ServerTimeMilliseconds;
        _minObstacleDistance = _random.Next(8, 13);
        _raceLapTracker = _raceLayout == null || _raceLayout.IsPointToPoint
            ? null
            : new RaceLapTracker(_configuration.Extra.AiParams.Race.StartSplinePointId, _raceLayout.LengthMeters);
        _raceLapStartedAt = _sessionManager.ServerTimeMilliseconds;
        _hillclimbStartedAt = null;
        _manualRepositions = 0;
        FieldRecoveries = 0;
        ResetRacecraft();
        _holdingForRaceStart = false;
        _gridLineMergePending = false;
        _gridLineMergeStarted = false;
        _gridLineMergeBlocked = false;
        _gridPathBlendStarted = false;
        _gridLaunchDistanceMeters = 0;
        _gridPathBlend = 1;
        ref readonly var spawnPoint = ref _spline.Points[CurrentSplinePointId];
        _baseLateralOffsetMeters = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            ? GetRaceBaseLaneOffset(spawnPoint)
            : 0;
        _lateralOffsetMeters = _baseLateralOffsetMeters;
        _targetLateralOffsetMeters = _baseLateralOffsetMeters;
        _playerLaneLimits = null;
        _overtakeUntil = 0;
        _overtakeTargetSessionId = null;
        _currentPassSeparationRecorded = false;
        _currentPassAccelerationClearanceRecorded = false;
        _passAccelerationClearanceSince = 0;
        _stoppedObstaclePass = false;
        _requiredPassSeparationMeters = RaceBotMath.MinimumPassingSeparationMeters;
        _passAccelerationSeparationMeters = RaceBotMath.MinimumPassAccelerationSeparationMeters;
        _committedPassLateralOffsetMeters = _baseLateralOffsetMeters;
        _alternatePassLateralOffsetMeters = null;
        _lastPassContactManifoldCount = 0;
        _passContactSince = 0;
        _lastPassContactAt = 0;
        _raceContactTargetSessionId = null;
        _raceContactPersistenceUntil = 0;
        _blockedPassReverseUntil = 0;
        _blockedPassReverseSteering = 0;
        _blockedPassReplanCount = 0;
        _stoppedPassRecoveryCooldownUntil = 0;
        _stoppedPassAheadSince = 0;
        _stoppedPassClusterSessionIds = [];
        _yieldingToPasser = false;
        _yieldSpeedReference = 0;
        _returnToLineAt = 0;
        _passCooldownUntil = 0;
        _failedPassReturnUntil = 0;
        _recentPassTargetSessionId = null;
        _recentPassPairUntil = 0;
        _overtakeExtensionCount = 0;
        _steeringAngleRadians = 0;
        PhysicalLateralOffsetMeters = 0;
        MaximumAbsoluteLateralOffsetMeters = 0;
        MaximumPassSeparationMeters = 0;
        PassCommitCount = 0;
        SeparatedPassCount = 0;
        CompletedPassCount = 0;
        StoppedObstaclePassCommitCount = 0;
        StoppedObstaclePassCompletedCount = 0;
        SpawnCounter++;
        Initialized = true;
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            if (_racePhysicsWorld == null || EntryCar.RaceVehicleProfile == null)
                throw new InvalidOperationException("Race bot rigid-body world or vehicle profile is unavailable");
            var pose = gridPose ?? CreateSplinePose(pointId);
            var startSample = GetCurrentSplineSample(out _);
            var startTangent = startSample.Tangent with { Y = 0 };
            if (startTangent.LengthSquared() > 1e-6f)
            {
                var startLateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY,
                    Vector3.Normalize(startTangent)));
                _lateralOffsetMeters = RaceBotMath.ClampLaneOffset(
                    Vector3.Dot(pose.Position - startSample.Position, startLateral),
                    spawnPoint.SideLeft, spawnPoint.SideRight);
                PhysicalLateralOffsetMeters = _lateralOffsetMeters;
            }
            _gridLaunchLateralOffsetMeters = _lateralOffsetMeters;
            // Authored grid boxes can lie outside the AI lane in any session. Applying
            // off-road drag before the grid merge can cancel a slower car's acceleration.
            _gridLineMergePending = gridPose.HasValue;
            _launchRpmActive = _gridLineMergePending
                               && _sessionManager.CurrentSession.Configuration.Type == SessionType.Race
                               && _sessionManager.CurrentSession.SessionTimeMilliseconds <= 0;
            _gridLineMergeBlocked = _gridLineMergePending;
            _gridPathBlendStarted = !_gridLineMergePending;
            _gridPathBlend = _gridLineMergePending ? 0 : 1;
            _gridLaunchOrigin = pose.Position;
            _gridLaunchForward = Vector3.Transform(Vector3.UnitZ, pose.Orientation) with { Y = 0 };
            if (_gridLaunchForward.LengthSquared() < 1e-6f)
                _gridLaunchForward = startTangent;
            if (_gridLaunchForward.LengthSquared() > 1e-6f)
                _gridLaunchForward = Vector3.Normalize(_gridLaunchForward);
            _targetLateralOffsetMeters = _gridLineMergePending
                ? _gridLaunchLateralOffsetMeters
                : _baseLateralOffsetMeters;
            if (_gridLineMergePending)
            {
                Log.Debug("Race bot {SessionId} grid launch heading differs from spline by {HeadingDifference:F1} degrees",
                    EntryCar.SessionId,
                    RaceBotMath.PlanarHeadingDifferenceDegrees(_gridLaunchForward, startTangent));
            }
            _racePhysicsWorld.RegisterBot(EntryCar.SessionId, EntryCar.Model, pose,
                EntryCar.RaceVehicleProfile.MassKg);
            if (!_racePhysicsWorld.TryGetBotState(EntryCar.SessionId, out var physicsState))
                throw new InvalidOperationException("Race bot rigid body was not registered");
            _physicsLastPosition = physicsState.Position;
            _physicsRecoveryCount = physicsState.RecoveryCount;
            _steeringAngleRadians = physicsState.SteeringAngleRadians;
            Status.Timestamp = _sessionManager.ServerTimeMilliseconds;
            Status.Position = physicsState.ProtocolPosition;
            Status.Rotation = RacePhysicsMath.ToProtocolRotation(pose.Orientation);
            Status.Velocity = Vector3.Zero;
            CurrentSpeed = 0;
            Acceleration = 0;
            ApplyStatusTelemetry();
        }
        else
        {
            Update();
        }
    }

    public void TeleportForRaceControl(int pointId)
    {
        if (!Initialized || _racePhysicsWorld == null || (uint)pointId >= _spline.Points.Length)
            throw new InvalidOperationException("Race Control can only teleport an initialized race bot");
        _manualRepositions++;
        _launchRpmActive = false;
        ResetRacecraft();
        _junctionEvaluator.Clear();
        CurrentSplinePointId = pointId;
        if (!_junctionEvaluator.TryNext(pointId, out var nextPointId))
            throw new InvalidOperationException($"Cannot get the next spline point after {pointId}");
        _currentVecLength = (_spline.Points[nextPointId].Position - _spline.Points[pointId].Position).Length();
        _currentVecProgress = 0;
        CalculateTangents();
        _gridLineMergePending = false;
        _gridLineMergeBlocked = false;
        _gridPathBlendStarted = true;
        _gridPathBlend = 1;
        var pose = CreateSplinePose(pointId);
        _racePhysicsWorld.TeleportBot(EntryCar.SessionId, pose);
        if (_racePhysicsWorld.TryGetBotState(EntryCar.SessionId, out var physicsState))
        {
            _physicsLastPosition = physicsState.Position;
            _physicsRecoveryCount = physicsState.RecoveryCount;
        }
        CurrentSpeed = 0;
        TargetSpeed = InitialMaxSpeed;
        Acceleration = 0;
        _steeringAngleRadians = 0;
    }

    internal bool RecoverFromRaceDeadlock()
    {
        if (!Initialized || _racePhysicsWorld == null
            || EntryCar.GetRaceControlMode() != RaceControlBotControlMode.Automatic
            || _sessionManager.CurrentSession.IsStoppedByRaceControl
            || RaceBotMath.ShouldHoldForCountdown(
                _sessionManager.CurrentSession.Configuration.Type,
                _sessionManager.ServerTimeMilliseconds,
                _sessionManager.CurrentSession.StartTimeMilliseconds))
            return false;

        int recoveryPointId = FindClearDeadlockRecoveryPoint();
        if (recoveryPointId < 0)
            return false;

        int previousPointId = CurrentSplinePointId;
        if (_overtakeTargetSessionId.HasValue)
            EndRaceOvertake(completed: false);
        _yieldingToPasser = false;
        _yieldSpeedReference = 0;
        _raceContactTargetSessionId = null;
        _raceContactPersistenceUntil = 0;
        _stoppedForObstacle = false;
        _blockedPassReverseUntil = 0;
        _blockedPassReverseSteering = 0;
        _blockedPassReplanCount = 0;
        _stoppedPassRecoveryCooldownUntil = _sessionManager.ServerTimeMilliseconds
                                            + RaceBotMath.StoppedPassRecoveryCooldownMilliseconds;

        TeleportForRaceControl(recoveryPointId);
        FieldRecoveries++;
        ref readonly var recoveryPoint = ref _spline.Points[recoveryPointId];
        _baseLateralOffsetMeters = GetRaceBaseLaneOffset(recoveryPoint);
        _lateralOffsetMeters = 0;
        _targetLateralOffsetMeters = _baseLateralOffsetMeters;
        PhysicalLateralOffsetMeters = 0;
        Log.Warning("Recovered field-deadlocked race bot {SessionId} from spline point {PreviousPointId} to clear point {RecoveryPointId}",
            EntryCar.SessionId, previousPointId, recoveryPointId);
        return true;
    }

    private int FindClearDeadlockRecoveryPoint()
    {
        int pointId = CurrentSplinePointId;
        float distance = 0;
        int guard = _spline.Points.Length;
        while (distance < RaceBotMath.MaximumFieldDeadlockRecoveryAdvanceMeters
               && guard-- > 0)
        {
            int nextPointId = _spline.Points[pointId].NextId;
            if ((uint)nextPointId >= (uint)_spline.Points.Length
                || nextPointId == pointId)
                return -1;
            distance += Math.Max(0.01f,
                Vector3.Distance(_spline.Points[pointId].Position,
                    _spline.Points[nextPointId].Position));
            pointId = nextPointId;
            if (distance < RaceBotMath.FieldDeadlockRecoveryAdvanceMeters)
                continue;

            var candidate = _spline.Points[pointId].Position;
            bool occupied = false;
            foreach (var car in _entryCarManager.EntryCars)
            {
                if (!TryGetRaceParticipant(car, out var participant)
                    || Math.Abs(participant.Status.Position.Y - candidate.Y) >= 3)
                    continue;
                var separation = participant.Status.Position - candidate;
                separation.Y = 0;
                if (separation.LengthSquared()
                    < RaceBotMath.FieldDeadlockRecoveryClearanceMeters
                    * RaceBotMath.FieldDeadlockRecoveryClearanceMeters)
                {
                    occupied = true;
                    break;
                }
            }
            if (!occupied)
                return pointId;
        }

        return -1;
    }

    public void ConfigureRace(RaceSplineLayout layout)
    {
        _raceLayout = layout;
    }

    private void CalculateTangents()
    {
        if (!_junctionEvaluator.TryNext(CurrentSplinePointId, out var nextPointId))
            throw new InvalidOperationException("Cannot get next spline point");

        var points = _spline.Points;
        
        if (_junctionEvaluator.TryPrevious(CurrentSplinePointId, out var previousPointId))
        {
            _startTangent = (points[nextPointId].Position - points[previousPointId].Position) * 0.5f;
        }
        else
        {
            _startTangent = (points[nextPointId].Position - points[CurrentSplinePointId].Position) * 0.5f;
        }

        if (_junctionEvaluator.TryNext(CurrentSplinePointId, out var nextNextPointId, 2))
        {
            _endTangent = (points[nextNextPointId].Position - points[CurrentSplinePointId].Position) * 0.5f;
        }
        else
        {
            _endTangent = (points[nextPointId].Position - points[CurrentSplinePointId].Position) * 0.5f;
        }
    }

    private bool Move(float progress)
    {
        var points = _spline.Points;
        var junctions = _spline.Junctions;
        
        bool recalculateTangents = false;
        while (progress > _currentVecLength)
        {
            progress -= _currentVecLength;
                
            if (!_junctionEvaluator.TryNext(CurrentSplinePointId, out var nextPointId))
            {
                return false;
            }
            if (!_junctionEvaluator.TryNext(nextPointId, out var nextNextPointId))
            {
                if (_raceLayout?.IsPointToPoint != true)
                    return false;
                // Keep the last valid segment for steering until the chassis crosses the finish gate.
                progress = _currentVecLength;
                break;
            }

            var previousPointId = CurrentSplinePointId;
            var segmentLength = _currentVecLength;
            CurrentSplinePointId = nextPointId;
            _currentVecLength = (points[nextNextPointId].Position - points[CurrentSplinePointId].Position).Length();
            recalculateTangents = true;

            if (_raceLapTracker != null)
            {
                var crossedStart = nextPointId == _configuration.Extra.AiParams.Race.StartSplinePointId;
                if (_raceLapTracker.ObservePointTransition(previousPointId, nextPointId, segmentLength, movingForward: true))
                {
                    var now = _sessionManager.ServerTimeMilliseconds;
                    // A car spawned ahead of the line may not cross it until the end of lap one.
                    long startedAt = Math.Max(_raceLapStartedAt, _sessionManager.CurrentSession.StartTimeMilliseconds);
                    _raceLapStartedAt = now;
                    ReportRaceLap(now, startedAt, (byte)_raceLapTracker.CompletedLaps);
                }
                else if (crossedStart)
                {
                    // The first crossing is the grid launch, not a completed lap.
                    _raceLapStartedAt = _sessionManager.ServerTimeMilliseconds;
                }
            }

            if (_junctionPassed)
            {
                _endIndicatorDistance -= _currentVecLength;

                if (_endIndicatorDistance < 0)
                {
                    _indicator = 0;
                    _junctionPassed = false;
                    _endIndicatorDistance = 0;
                }
            }
                
            if (_nextJunctionId >= 0 && points[CurrentSplinePointId].JunctionEndId == _nextJunctionId)
            {
                _junctionPassed = true;
                _endIndicatorDistance = junctions[_nextJunctionId].IndicateDistancePost;
                _nextJunctionId = -1;
            }
        }

        if (recalculateTangents)
        {
            CalculateTangents();
        }

        _currentVecProgress = progress;

        return true;
    }

    public bool CanSpawn(int spawnPointId, AiState? previousAi, AiState? nextAi)
    {
        var ops = _spline.Operations;
        ref readonly var spawnPoint = ref ops.Points[spawnPointId];

        if (!IsAllowedLaneCount(spawnPointId))
            return false;
        if (!IsAllowedLane(in spawnPoint))
            return false;
        if (!IsKeepingSafetyDistances(in spawnPoint, previousAi, nextAi))
            return false;

        return EntryCar.CanSpawnAiState(spawnPoint.Position, this);
    }

    private bool IsKeepingSafetyDistances(in SplinePoint spawnPoint, AiState? previousAi, AiState? nextAi)
    {
        if (previousAi != null)
        {
            var distance = MathF.Max(0, Vector3.Distance(spawnPoint.Position, previousAi.Status.Position)
                           - previousAi.EntryCar.VehicleLengthPreMeters
                           - EntryCar.VehicleLengthPostMeters);

            var distanceSquared = distance * distance;
            if (distanceSquared < previousAi.SafetyDistanceSquared || distanceSquared < SafetyDistanceSquared)
                return false;
        }
        
        if (nextAi != null)
        {
            var distance = MathF.Max(0, Vector3.Distance(spawnPoint.Position, nextAi.Status.Position)
                                        - nextAi.EntryCar.VehicleLengthPostMeters
                                        - EntryCar.VehicleLengthPreMeters);

            var distanceSquared = distance * distance;
            if (distanceSquared < nextAi.SafetyDistanceSquared || distanceSquared < SafetyDistanceSquared)
                return false;
        }

        return true;
    }

    private bool IsAllowedLaneCount(int spawnPointId)
    {
        var laneCount = _spline.GetLanes(spawnPointId).Length;
        if (EntryCar.MinLaneCount.HasValue && laneCount < EntryCar.MinLaneCount.Value)
            return false;
        if (EntryCar.MaxLaneCount.HasValue && laneCount > EntryCar.MaxLaneCount.Value)
            return false;
        
        return true;
    }

    private bool IsAllowedLane(in SplinePoint spawnPoint)
    {
        var isAllowedLane = true;
        if (EntryCar.AiAllowedLanes != null)
        {
            isAllowedLane = (EntryCar.AiAllowedLanes.Contains(LaneSpawnBehavior.Middle) && spawnPoint.LeftId >= 0 && spawnPoint.RightId >= 0)
                            || (EntryCar.AiAllowedLanes.Contains(LaneSpawnBehavior.Left) && spawnPoint.LeftId < 0)
                            || (EntryCar.AiAllowedLanes.Contains(LaneSpawnBehavior.Right) && spawnPoint.RightId < 0);
        }

        return isAllowedLane;
    }

    private (AiState? ClosestAiState, float ClosestAiStateDistance, float MaxSpeed) SplineLookahead()
    {
        var points = _spline.Points;
        var junctions = _spline.Junctions;
        
        bool raceMode = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race;
        float maxBrakingDistance = raceMode
            ? RaceBotMath.CornerBrakingDistance(CurrentSpeed, 0, EntryCar.AiDeceleration) + 20
            : PhysicsUtils.CalculateBrakingDistance(CurrentSpeed, EntryCar.AiDeceleration) * 2 + 20;
        AiState? closestAiState = null;
        float closestAiStateDistance = float.MaxValue;
        bool junctionFound = false;
        float distanceTravelled = 0;
        var pointId = CurrentSplinePointId;
        ref readonly var point = ref points[pointId]; 
        float maxSpeed = float.MaxValue;
        float currentSpeedSquared = CurrentSpeed * CurrentSpeed;
        if (raceMode)
        {
            _brakingPath.Clear();
            AddBrakingPoint(pointId, point);
        }
        while (distanceTravelled < maxBrakingDistance)
        {
            distanceTravelled += point.Length;
            pointId = _junctionEvaluator.Next(pointId);
            if (pointId < 0)
                break;

            point = ref points[pointId];

            if (!junctionFound && point.JunctionStartId >= 0 && distanceTravelled < junctions[point.JunctionStartId].IndicateDistancePre)
            {
                ref readonly var jct = ref junctions[point.JunctionStartId];
                
                var indicator = _junctionEvaluator.WillTakeJunction(point.JunctionStartId) ? jct.IndicateWhenTaken : jct.IndicateWhenNotTaken;
                if (indicator != 0)
                {
                    _indicator = indicator;
                    _nextJunctionId = point.JunctionStartId;
                    junctionFound = true;
                }
            }

            if (closestAiState == null)
            {
                var slowest = _spline.SlowestAiStates[pointId];

                if (slowest != null)
                {
                    closestAiState = slowest;
                    closestAiStateDistance = MathF.Max(0, Vector3.Distance(Status.Position, closestAiState.Status.Position)
                                                          - EntryCar.VehicleLengthPreMeters
                                                          - closestAiState.EntryCar.VehicleLengthPostMeters);
                }
            }

            if (raceMode)
            {
                AddBrakingPoint(pointId, point);
                continue;
            }
            float pointSpeedLimit = PhysicsUtils.CalculateMaxCorneringSpeed(point.Radius, EntryCar.AiCorneringSpeedFactor);
            if (pointSpeedLimit * pointSpeedLimit < currentSpeedSquared)
            {
                float brakingDistance = PhysicsUtils.CalculateBrakingDistance(CurrentSpeed - pointSpeedLimit,
                                              EntryCar.AiDeceleration * EntryCar.AiCorneringBrakeForceFactor)
                                          * EntryCar.AiCorneringBrakeDistanceFactor;

                if (brakingDistance > distanceTravelled)
                {
                    maxSpeed = Math.Min(pointSpeedLimit, maxSpeed);
                }
            }
        }

        if (raceMode)
        {
            // Work back from the upcoming bends. Braking on a curve takes more road than
            // braking on a straight, even when both approaches end at the same apex speed.
            const float factor = RaceBotMath.RaceCornerStabilitySpeedFactor;
            float speedSquared = float.PositiveInfinity;
            for (int i = _brakingPath.Count - 1; i >= 0; i--)
            {
                var segment = _brakingPath[i];
                speedSquared = RaceBotMath.ApproachSpeedSquared(speedSquared, segment.GripSpeedSquared,
                    segment.Length, EntryCar.AiDeceleration, factor * factor);
            }
            // Scale the whole braking envelope. Scaling only the apex let a
            // slower driver brake later by spending spare cornering grip.
            maxSpeed = MathF.Sqrt(speedSquared) * RaceBotMath.PaceFactor(EntryCar.RaceDifficulty);
        }
        return (closestAiState, closestAiStateDistance, maxSpeed);
    }

    private void AddBrakingPoint(int pointId, in SplinePoint point)
    {
        float radius = _raceLayout?.GetFullPaceBrakingRadius(pointId, point.Radius) ?? point.Radius;
        // Use the tighter (inside) radius until the car has actually returned from a pass.
        float offset = Math.Max(Math.Abs(PhysicalLateralOffsetMeters), Math.Abs(_targetLateralOffsetMeters));
        float gripSpeedSquared = PhysicsUtils.CalculateMaxCorneringSpeedSquared(
            RaceBotMath.OffsetRadius(radius, offset), EntryCar.AiCorneringSpeedFactor);
        if (_raceLayout != null)
            gripSpeedSquared = Math.Min(gripSpeedSquared, _raceLayout.CrestSpeedSquared(pointId));
        _brakingPath.Add((gripSpeedSquared, point.Length));
    }

    private bool ShouldIgnorePlayerObstacles()
    {
        if (_configuration.Extra.AiParams.IgnorePlayerObstacleSpheres != null)
        {
            foreach (var sphere in _configuration.Extra.AiParams.IgnorePlayerObstacleSpheres)
            {
                if (Vector3.DistanceSquared(Status.Position, sphere.Center) < sphere.RadiusMeters * sphere.RadiusMeters)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private (EntryCar? entryCar, float distance) FindClosestPlayerObstacle()
    {
        if (!ShouldIgnorePlayerObstacles())
        {
            EntryCar? closestCar = null;
            float minDistance = float.MaxValue;
            for (var i = 0; i < _entryCarManager.EntryCars.Length; i++)
            {
                var playerCar = _entryCarManager.EntryCars[i];
                if (playerCar.Client?.HasSentFirstUpdate == true)
                {
                    float distance = Vector3.DistanceSquared(playerCar.Status.Position, Status.Position);

                    if (distance < minDistance
                        && Math.Abs(playerCar.Status.Position.Y - Status.Position.Y) < 1.5
                        && GetAngleToCar(playerCar.Status) is > 166 and < 194)
                    {
                        minDistance = distance;
                        closestCar = playerCar;
                    }
                }
            }

            if (closestCar != null)
            {
                return (closestCar, MathF.Sqrt(minDistance));
            }
        }

        return (null, float.MaxValue);
    }

    private bool TryGetRaceParticipant(EntryCar car, out RaceParticipantSnapshot snapshot)
    {
        if (car.SessionId == EntryCar.SessionId)
        {
            snapshot = default;
            return false;
        }

        if (car.AiControlled)
        {
            var (state, _) = car.GetClosestAiState(Status.Position);
            if (state is not { Initialized: true })
            {
                snapshot = default;
                return false;
            }
            if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
                && _racePhysicsWorld != null
                && !_racePhysicsWorld.IsBotRaceObstacleEligible(car.SessionId))
            {
                snapshot = default;
                return false;
            }
            snapshot = new RaceParticipantSnapshot(car, state, state.Status, state.CurrentSpeed);
            return true;
        }

        if (car.Client?.HasSentFirstUpdate == true && !car.IsSpectator)
        {
            var projection = _raceLayout == null ? null : car.GetRaceSplineProjection(_raceLayout, car.Status.Position);
            snapshot = new RaceParticipantSnapshot(car, null, car.Status, car.Status.Velocity.Length(), projection);
            return true;
        }

        snapshot = default;
        return false;
    }

    private bool IsCurrentRacePassTargetEligible()
    {
        if (!_overtakeTargetSessionId.HasValue)
            return true;
        var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
            car.SessionId == _overtakeTargetSessionId.Value);
        return targetCar != null && TryGetRaceParticipant(targetCar, out _);
    }

    private bool WaitingToRejoin => !IsOvertaking && !_gridLineMergePending
        && Math.Abs(PhysicalLateralOffsetMeters - _baseLateralOffsetMeters) >= RaceBotMath.MinimumPassingSeparationMeters;

    private bool ReturningFromFailedPass => WaitingToRejoin
        && _sessionManager.ServerTimeMilliseconds < _failedPassReturnUntil;

    // A bot can still cut back across us when it briefly pulls ahead under
    // braking. Use the same time window as the passing decision.
    internal static bool WithinMergeReach(float speed, float otherSpeed, float gap, float lateralDistance) =>
        (speed > otherSpeed || gap < RaceBotMath.PassCompletionClearanceMeters)
        && Math.Abs(lateralDistance) <= RaceBotMath.ObstacleCorridorHalfWidthMeters
            + RaceBotMath.LaneOffsetTransitionRate(otherSpeed) * PassPreviewSeconds;

    private bool IsReturningIntoOurLane(in RaceObstacleCandidate candidate)
    {
        if (IsOvertaking || !WithinMergeReach(CurrentSpeed, candidate.Participant.Speed,
                candidate.LongitudinalMeters, candidate.RelativeLateralMeters)
            || candidate.Participant.AiState is not { ReturningFromFailedPass: true, ClosestAiObstacleDistance: > 0 } other
            || candidate.Participant.ExternallyControlled || other._racePhysicsWorld == null
            || Math.Abs(PhysicalLateralOffsetMeters - other._baseLateralOffsetMeters) > RaceBotMath.ObstacleCorridorHalfWidthMeters)
            return false;

        // Only make room for a blocked bot that cannot stay in its passing lane.
        float halfWidth = other._racePhysicsWorld.GetVehicleHalfWidthMeters(other.EntryCar.Model);
        return !other.HasReliablePredictivePassSurface(other.PhysicalLateralOffsetMeters,
            PassSurfacePreviewSeconds, halfWidth, checkLane: true);
    }

    private bool ShouldCheckPassTraffic(in RaceObstacle obstacle, bool committedOvertake, bool recentContact)
    {
        if (UsingRacecraft || _stoppedObstaclePass) return false;

        if (committedOvertake)
        {
            // A second car can occupy the passing lane even after we clear the first.
            if (obstacle.Participant.Car.SessionId != _overtakeTargetSessionId) return true;
            // While alongside, losing throttle clearance for a tick can make both
            // cars brake. Keep the normal approach limit if we will draw ahead.
            if (_currentPassSeparationRecorded && !_currentPassAccelerationClearanceRecorded
                && RaceBotMath.WillDrawAhead(CurrentSpeed - obstacle.Participant.Speed, obstacle.LongitudinalMeters,
                    obstacle.RelativeLateralMeters, _requiredPassSeparationMeters)) return false;
        }

        // After a tight turn, the spline can overstate the actual gap between cars.
        // Skip the extra brake check if the passer is already matching our speed.
        return recentContact && obstacle.Participant is { ExternallyControlled: false, Speed: >= 8, AiState: { } rival }
            && (rival._overtakeTargetSessionId != EntryCar.SessionId || rival._currentPassAccelerationClearanceRecorded);
    }

    private RaceObstacle? FindClosestRaceObstacle()
    {
        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return null;
        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        float maximumLookahead = Math.Max(60,
            RaceBotMath.OvertakeTriggerDistance(CurrentSpeed,
                EntryCar.RaceAggression) * 1.5f);
        float explicitStopLookahead = RaceBotMath.PassAttemptDistance(CurrentSpeed, 0,
            EntryCar.RaceAggression) * 1.15f;
        var candidates = new List<RaceObstacleCandidate>();

        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var participant)
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;

            float longitudinal = GetRaceLongitudinalDistance(participant, forward);
            float participantLookahead = car.GetRaceControlMode()
                                           == RaceControlBotControlMode.Stopped
                ? Math.Max(maximumLookahead, explicitStopLookahead)
                : maximumLookahead;
            if (longitudinal <= 0)
                continue;

            // At high closing speeds a braking queue can need more than the usual 60 m.
            if (longitudinal > participantLookahead
                && (UsingRacecraft || IsOvertaking || _gridLineMergePending
                    || participant is not { ExternallyControlled: false, AiState: { } front }
                    || !RaceBotMath.ShouldTrackBrakingQueue(CurrentSpeed, longitudinal, participant.Speed,
                        front.TargetSpeed, front.ClosestAiObstacleDistance, EntryCar.AiDeceleration)))
                continue;
            var relative = participant.Status.Position - Status.Position;
            relative.Y = 0;
            float relativeLateral = GetParticipantRelativeLateral(participant, relative, lateral);
            if (Math.Abs(relativeLateral) > RaceBotMath.StoppedQueueLateralCorridorMeters)
                continue;

            float clearance = Math.Max(0, longitudinal - EntryCar.VehicleLengthPreMeters
                                                   - car.VehicleLengthPostMeters);
            float obstacleOffset = PhysicalLateralOffsetMeters + relativeLateral;
            float halfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(car.Model) ?? 1;
            candidates.Add(new RaceObstacleCandidate(participant, clearance, longitudinal,
                obstacleOffset, relativeLateral, halfWidth));
        }

        var ordered = candidates.OrderBy(candidate => candidate.LongitudinalMeters).ToArray();
        // The passing lane can end before we rejoin. Look one second of lateral
        // travel towards the racing line for a slower queue in our path.
        bool holdingPassLane = !UsingRacecraft && WaitingToRejoin
            && _sessionManager.ServerTimeMilliseconds < _returnToLineAt;
        float returnReach = ReturningFromFailedPass || holdingPassLane
            ? RaceBotMath.LaneOffsetTransitionRate(CurrentSpeed) : 0;
        var nearest = ordered.FirstOrDefault(candidate =>
            Math.Abs(candidate.RelativeLateralMeters) <= RaceBotMath.ObstacleCorridorHalfWidthMeters
            || (returnReach > 0
                && Math.Abs(candidate.RelativeLateralMeters) <= RaceBotMath.ObstacleCorridorHalfWidthMeters + returnReach
                && Math.Abs(candidate.LateralOffsetMeters - _baseLateralOffsetMeters) <= RaceBotMath.ObstacleCorridorHalfWidthMeters)
            || IsReturningIntoOurLane(candidate));
        if (nearest.Participant.Car == null)
            return null;

        bool nearestStopped = RaceBotMath.IsStoppedObstacle(nearest.Participant.Speed);
        bool nearestExplicitlyStopped = nearest.Participant.Car.GetRaceControlMode()
                                        == RaceControlBotControlMode.Stopped;
        bool mayLeadToExplicitStop = nearestStopped
                                     || nearest.Participant.Speed
                                     < RaceBotMath.StoppedQueueApproachSpeedMetersPerSecond;
        if (!mayLeadToExplicitStop)
        {
            return new RaceObstacle(nearest.Participant, nearest.ClearanceMeters,
                nearest.LongitudinalMeters, nearest.LateralOffsetMeters,
                nearest.RelativeLateralMeters, nearest.Participant, nearest.LongitudinalMeters,
                nearest.LateralOffsetMeters - nearest.HalfWidthMeters,
                nearest.LateralOffsetMeters + nearest.HalfWidthMeters,
                IsStoppedCluster: false, ClusterSize: 1,
                ClusterSessionIds: [nearest.Participant.Car.SessionId]);
        }

        var queue = new List<RaceObstacleCandidate> { nearest };
        float lastLongitudinal = nearest.LongitudinalMeters;
        bool explicitStoppedCar = nearestExplicitlyStopped;
        if (!nearestExplicitlyStopped)
        {
            foreach (var candidate in ordered)
            {
                if (candidate.LongitudinalMeters <= lastLongitudinal)
                    continue;
                float gap = candidate.LongitudinalMeters - lastLongitudinal;
                bool candidateExplicitlyStopped = candidate.Participant.Car.GetRaceControlMode()
                                                  == RaceControlBotControlMode.Stopped;
                float linkedSpeedLimit = nearestStopped
                    ? RaceBotMath.StoppedObstacleSpeedMetersPerSecond
                    : RaceBotMath.StoppedQueueApproachSpeedMetersPerSecond;
                if (gap > RaceBotMath.StoppedQueueLinkDistanceMeters
                    || (!candidateExplicitlyStopped
                        && candidate.Participant.Speed >= linkedSpeedLimit))
                    break;
                queue.Add(candidate);
                lastLongitudinal = candidate.LongitudinalMeters;
                if (candidateExplicitlyStopped)
                {
                    explicitStoppedCar = true;
                    break;
                }
            }
        }

        if (!nearestStopped && !explicitStoppedCar)
        {
            return new RaceObstacle(nearest.Participant, nearest.ClearanceMeters,
                nearest.LongitudinalMeters, nearest.LateralOffsetMeters,
                nearest.RelativeLateralMeters, nearest.Participant, nearest.LongitudinalMeters,
                nearest.LateralOffsetMeters - nearest.HalfWidthMeters,
                nearest.LateralOffsetMeters + nearest.HalfWidthMeters,
                IsStoppedCluster: false, ClusterSize: 1,
                ClusterSessionIds: [nearest.Participant.Car.SessionId]);
        }

        var passTarget = queue[^1];
        bool naturalRoot = passTarget.Participant.AiState == null
                           || passTarget.Participant.AiState.ClosestAiObstacleDistance < 0;
        bool stoppedCluster = explicitStoppedCar || queue.Count > 1 || naturalRoot;
        float minimumEdge = queue.Min(candidate =>
            candidate.LateralOffsetMeters - candidate.HalfWidthMeters);
        float maximumEdge = queue.Max(candidate =>
            candidate.LateralOffsetMeters + candidate.HalfWidthMeters);
        return new RaceObstacle(nearest.Participant, nearest.ClearanceMeters,
            nearest.LongitudinalMeters, nearest.LateralOffsetMeters,
            nearest.RelativeLateralMeters, passTarget.Participant,
            passTarget.LongitudinalMeters, minimumEdge, maximumEdge,
            stoppedCluster, queue.Count,
            queue.Select(candidate => candidate.Participant.Car.SessionId).ToArray());
    }

    private bool IsPassTargetOccupied(float targetOffsetMeters, byte passTargetSessionId,
        float obstacleLongitudinalMeters, bool stoppedObstacle)
    {
        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return true;
        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));

        foreach (var car in _entryCarManager.EntryCars)
        {
            if (car.SessionId == EntryCar.SessionId
                || car.SessionId == passTargetSessionId
                || !TryGetRaceParticipant(car, out var participant)
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;
            float longitudinal = GetRaceLongitudinalDistance(participant, forward);
            float rearReservation = RaceBotMath.PassLaneRearReservationDistance(
                CurrentSpeed, participant.Speed);
            if (!RaceBotMath.IsInsidePassLaneReservation(longitudinal, rearReservation,
                    obstacleLongitudinalMeters, stoppedObstacle))
                continue;
            var relative = participant.Status.Position - Status.Position;
            relative.Y = 0;
            float currentOffset = PhysicalLateralOffsetMeters
                                  + GetParticipantRelativeLateral(participant, relative, lateral);
            float participantHalfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(car.Model) ?? 1;
            float ownHalfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1;
            float requiredSeparation = RaceBotMath.RequiredPassSeparation(ownHalfWidth,
                participantHalfWidth, RaceBotMath.IsStoppedObstacle(participant.Speed));
            // A clear destination can still require cutting across a car
            // that is already passing us on the way there.
            if (!stoppedObstacle && participant.AiState is { _currentPassSeparationRecorded: true } passer
                && passer._overtakeTargetSessionId == EntryCar.SessionId
                && (currentOffset - PhysicalLateralOffsetMeters) * (currentOffset - targetOffsetMeters) < 0)
                return true;
            bool occupiesTarget = Math.Abs(currentOffset - targetOffsetMeters)
                                  < requiredSeparation;
            if (!occupiesTarget && participant.AiState?._overtakeTargetSessionId.HasValue == true)
                occupiesTarget = Math.Abs(participant.AiState._targetLateralOffsetMeters
                                         - targetOffsetMeters)
                                 < requiredSeparation;
            if (occupiesTarget)
                return true;
        }

        return false;
    }

    private bool HasConflictingStoppedPassReservation(RaceObstacle obstacle,
        float targetOffsetMeters, float requiredSeparationMeters)
    {
        float envelopeCenter = (obstacle.EnvelopeMinimumEdgeMeters
                                + obstacle.EnvelopeMaximumEdgeMeters) * 0.5f;
        bool passingLeft = targetOffsetMeters < envelopeCenter;
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var participant)
                || participant.AiState is not { Initialized: true } other
                || !other._stoppedObstaclePass
                || !other._overtakeTargetSessionId.HasValue)
                continue;

            if (RaceBotMath.StoppedPassReservationsConflict(
                    obstacle.PassTarget.Car.SessionId, obstacle.ClusterSessionIds,
                    passingLeft, targetOffsetMeters,
                    other._overtakeTargetSessionId.Value, other._stoppedPassClusterSessionIds,
                    other._passingLeft, other._committedPassLateralOffsetMeters,
                    requiredSeparationMeters))
                return true;
        }

        return false;
    }

    private float GetPredictiveLaneChangeCost(float targetOffsetMeters,
        float passTargetLongitudinalMeters, float ownHalfWidthMeters, float horizonSeconds,
        Vector3 forward, Vector3 lateral)
    {
        float cost = Math.Abs(targetOffsetMeters - PhysicalLateralOffsetMeters) * 0.35f
                     + Math.Abs(targetOffsetMeters) * 0.04f;
        float ownLength = EntryCar.VehicleLengthPreMeters + EntryCar.VehicleLengthPostMeters;
        float maximumLongitudinal = Math.Max(
            RaceBotMath.MaximumPredictivePassPlanningDistanceMeters + 40,
            passTargetLongitudinalMeters + 40);
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (car.SessionId == EntryCar.SessionId
                || !TryGetRaceParticipant(car, out var participant)
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;

            float longitudinal = GetRaceLongitudinalDistance(participant, forward);
            if (longitudinal < -RaceBotMath.MaximumPredictivePassPlanningDistanceMeters
                || longitudinal > maximumLongitudinal)
                continue;
            var relative = participant.Status.Position - Status.Position;
            relative.Y = 0;
            float participantOffset = PhysicalLateralOffsetMeters
                                      + GetParticipantRelativeLateral(participant,
                                          relative, lateral);
            // A second parked player can close the only exit from this grid row.
            if (RacecraftLaunch && participant.ExternallyControlled
                && RaceBotMath.IsStoppedObstacle(participant.Speed)
                && Math.Abs(targetOffsetMeters - participantOffset)
                < RaceBotMath.MinimumPassingSeparationMeters + PlayerSideReserveMeters
                && RaceBotMath.IsInsidePassLaneReservation(longitudinal, 0,
                    passTargetLongitudinalMeters, true))
                return float.PositiveInfinity;
            float participantTargetOffset = participantOffset;
            if (participant.AiState is { Initialized: true } participantAi)
            {
                participantTargetOffset = participantAi._targetLateralOffsetMeters;
            }
            else
            {
                float lateralVelocity = Vector3.Dot(participant.Status.Velocity,
                    participant.Projection?.LateralDirection ?? lateral);
                participantTargetOffset += Math.Clamp(lateralVelocity * horizonSeconds,
                    -3f, 3f);
            }

            float participantHalfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(
                car.Model) ?? 1;
            float requiredSeparation = RaceBotMath.RequiredPassSeparation(
                ownHalfWidthMeters, participantHalfWidth,
                RaceBotMath.IsStoppedObstacle(participant.Speed))
                + (participant.AiState == null
                    ? RaceBotMath.PredictiveHumanUncertaintyMeters
                    : RaceBotMath.PredictivePassSafetyBufferMeters);
            float interactionCost = RaceBotMath.PredictiveCorridorInteractionCost(
                longitudinal, CurrentSpeed, participant.Speed,
                PhysicalLateralOffsetMeters, targetOffsetMeters,
                participantOffset, participantTargetOffset,
                ownLength, car.VehicleLengthPreMeters + car.VehicleLengthPostMeters,
                requiredSeparation, horizonSeconds);
            if (float.IsPositiveInfinity(interactionCost))
                return interactionCost;
            cost += interactionCost;
        }
        return cost;
    }

    private bool HasReliablePredictivePassSurface(float targetOffsetMeters,
        float horizonSeconds, float halfWidth = 0, bool checkLane = false)
    {
        if (_racePhysicsWorld == null)
            return true;

        int sampleCount = halfWidth > 0 ? 12 : 5;
        const float maximumSurfaceHeightErrorMeters = 0.75f;
        float planningDistance = Math.Min(RaceBotMath.MaximumPredictivePassPlanningDistanceMeters,
            Math.Max(30, CurrentSpeed * horizonSeconds));
        for (int sampleId = 1; sampleId <= sampleCount; sampleId++)
        {
            float progress = sampleId / (float)sampleCount;
            // Screen candidate lane changes along their predicted path. Before committing
            // at speed, require real road under the outer edge of the whole passing lane.
            float offset = halfWidth > 0 ? targetOffsetMeters : RaceBotMath.PredictLateralOffset(
                PhysicalLateralOffsetMeters, targetOffsetMeters, horizonSeconds * progress, horizonSeconds);
            var target = GetRaceSteeringTarget(planningDistance * progress, offset,
                MathF.CopySign(halfWidth, targetOffsetMeters), out var racingLine);
            // Steering clamps the target back onto the road. If the passing lane
            // disappears into the racing line, a road hit there is misleading.
            if (checkLane && Math.Abs(targetOffsetMeters) >= RaceBotMath.MinimumPassingSeparationMeters
                && Vector3.DistanceSquared(target, racingLine) < (halfWidth + 0.15f) * (halfWidth + 0.15f))
                return false;
            if (!_racePhysicsWorld.HasReliableTrackSurface(target,
                    maximumSurfaceHeightErrorMeters, requirePhysicalHit: halfWidth > 0,
                    racingLine: checkLane ? racingLine : null,
                    barrierReserveMeters: RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed)))
                return false;
        }

        return true;
    }

    private bool TrySelectLegacyMovingPassCorridor(RaceObstacle obstacle,
        (float SideLeft, float SideRight) corridor, float ownHalfWidthMeters,
        float requiredSeparationMeters, float trackEdgeReserveMeters,
        out float targetOffsetMeters)
    {
        targetOffsetMeters = 0;
        float? target = RaceBotMath.ChoosePassTarget(_lateralOffsetMeters,
            obstacle.LateralOffsetMeters, corridor.SideLeft, corridor.SideRight,
            leftBlocked: false, rightBlocked: false, EntryCar.SessionId,
            requiredSeparationMeters, ownHalfWidthMeters, trackEdgeReserveMeters);
        if (!target.HasValue)
            return false;

        if (!RaceBotMath.HasRequiredPassTargetClearance(target.Value,
                obstacle.LateralOffsetMeters, requiredSeparationMeters)
            || IsPassTargetOccupied(target.Value, obstacle.PassTarget.Car.SessionId,
                obstacle.PassTargetLongitudinalMeters, stoppedObstacle: false))
        {
            bool chosenLeft = target.Value < obstacle.LateralOffsetMeters;
            target = RaceBotMath.ChoosePassTarget(_lateralOffsetMeters,
                obstacle.LateralOffsetMeters, corridor.SideLeft, corridor.SideRight,
                leftBlocked: chosenLeft, rightBlocked: !chosenLeft, EntryCar.SessionId,
                requiredSeparationMeters, ownHalfWidthMeters, trackEdgeReserveMeters);
            if (!target.HasValue
                || !RaceBotMath.HasRequiredPassTargetClearance(target.Value,
                    obstacle.LateralOffsetMeters, requiredSeparationMeters)
                || IsPassTargetOccupied(target.Value, obstacle.PassTarget.Car.SessionId,
                    obstacle.PassTargetLongitudinalMeters, stoppedObstacle: false))
                return false;
        }

        targetOffsetMeters = target.Value;
        return true;
    }

    private bool TrySelectPredictivePassCorridor(RaceObstacle obstacle,
        (float SideLeft, float SideRight) corridor, float ownHalfWidthMeters,
        float requiredSeparationMeters, float trackEdgeReserveMeters,
        out float targetOffsetMeters, out float? alternateOffsetMeters,
        out float horizonSeconds, out int candidateCount, out float selectedCost)
    {
        targetOffsetMeters = 0;
        alternateOffsetMeters = null;
        selectedCost = float.PositiveInfinity;
        horizonSeconds = RaceBotMath.PredictivePassHorizonSeconds(CurrentSpeed,
            obstacle.Participant.Speed, EntryCar.RaceAggression);

        float maximumLeftPassCenter;
        float minimumRightPassCenter;
        if (obstacle.IsStoppedCluster)
        {
            float stoppedMargin = (RacecraftLaunch
                ? RaceBotMath.MinimumPassingSeparationMeters + PlayerSideReserveMeters
                : ownHalfWidthMeters + RaceBotMath.StoppedObstacleSafetyMarginMeters)
                + RaceBotMath.StoppedObstacleTargetBufferMeters;
            // The traffic speed cap needs a full lane. A narrower reservation
            // leaves the car waiting for clearance it can never achieve.
            if (UsingRacecraft)
                stoppedMargin = Math.Max(stoppedMargin, RaceBotMath.MinimumPassingSeparationMeters
                    + PassingLineReserveMeters - ownHalfWidthMeters
                    + (obstacle.Participant.AiState == null ? PlayerSideReserveMeters : 0));
            maximumLeftPassCenter = obstacle.EnvelopeMinimumEdgeMeters - stoppedMargin;
            minimumRightPassCenter = obstacle.EnvelopeMaximumEdgeMeters + stoppedMargin;
        }
        else
        {
            maximumLeftPassCenter = obstacle.LateralOffsetMeters - requiredSeparationMeters
                                    - RaceBotMath.PredictivePassSafetyBufferMeters;
            minimumRightPassCenter = obstacle.LateralOffsetMeters + requiredSeparationMeters
                                     + RaceBotMath.PredictivePassSafetyBufferMeters;
        }

        var candidates = RaceBotMath.BuildPredictivePassCorridors(
            PhysicalLateralOffsetMeters, corridor.SideLeft, corridor.SideRight,
            ownHalfWidthMeters, trackEdgeReserveMeters,
            maximumLeftPassCenter, minimumRightPassCenter, EntryCar.SessionId);
        candidateCount = candidates.Length;
        if (candidateCount == 0)
            return false;

        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return false;
        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        float envelopeCenter = (obstacle.EnvelopeMinimumEdgeMeters
                                + obstacle.EnvelopeMaximumEdgeMeters) * 0.5f;
        float bestLeftCost = float.PositiveInfinity;
        float bestRightCost = float.PositiveInfinity;
        float bestLeft = 0;
        float bestRight = 0;
        float maximumCenterOffset = RaceBotMath.MaximumPredictivePassCenterOffsetMeters(
            CurrentSpeed);
        foreach (float candidate in candidates)
        {
            if (Math.Abs(candidate) > maximumCenterOffset)
                continue;
            bool passingLeft = candidate < envelopeCenter;
            if (obstacle.IsStoppedCluster
                && HasConflictingStoppedPassReservation(obstacle, candidate,
                    requiredSeparationMeters))
                continue;
            float cost = GetPredictiveLaneChangeCost(candidate, obstacle.PassTargetLongitudinalMeters,
                ownHalfWidthMeters, horizonSeconds, forward, lateral);
            if (float.IsPositiveInfinity(cost))
                continue;
            if (passingLeft && cost < bestLeftCost
                && HasReliablePredictivePassSurface(candidate, horizonSeconds))
            {
                bestLeftCost = cost;
                bestLeft = candidate;
            }
            else if (!passingLeft && cost < bestRightCost
                     && HasReliablePredictivePassSurface(candidate, horizonSeconds))
            {
                bestRightCost = cost;
                bestRight = candidate;
            }
        }

        bool hasLeft = float.IsFinite(bestLeftCost);
        bool hasRight = float.IsFinite(bestRightCost);
        if (!hasLeft && !hasRight)
            return false;
        bool chooseLeft = hasLeft && (!hasRight || bestLeftCost < bestRightCost
            || (Math.Abs(bestLeftCost - bestRightCost) < 0.05f
                && (EntryCar.SessionId & 1) == 0));
        if (chooseLeft)
        {
            targetOffsetMeters = bestLeft;
            selectedCost = bestLeftCost;
            if (hasRight)
                alternateOffsetMeters = bestRight;
        }
        else
        {
            targetOffsetMeters = bestRight;
            selectedCost = bestRightCost;
            if (hasLeft)
                alternateOffsetMeters = bestLeft;
        }
        return true;
    }

    // A lower skill setting leaves less grip for a lane change at the driver's
    // planned corner speed. Preview the same turns as a full-pace driver.
    private float PassPlanningSpeed => CurrentSpeed / RaceBotMath.PaceFactor(EntryCar.RaceDifficulty);

    private bool NeedsRacingLineAhead(float lookaheadMeters, float? passOffset = null)
    {
        float speed = passOffset.HasValue ? PassPlanningSpeed : CurrentSpeed;
        int pointId = CurrentSplinePointId;
        float distance = 0;
        float halfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1;
        float reserve = RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed);
        for (int visited = 0; visited < _spline.Points.Length && distance <= lookaheadMeters; visited++)
        {
            ref readonly var point = ref _spline.Points[pointId];
            if (RaceBotMath.IsTightBankedBend(point.Radius, point.Camber))
                return true;

            float radius = _raceLayout?.GetFullPaceBrakingRadius(pointId, point.Radius) ?? point.Radius;
            // Keep the entry and return on the racing line when it clips a kerb.
            bool nearKerb = Math.Min(point.SideLeft, point.SideRight) < halfWidth + 1.2f;
            if ((!passOffset.HasValue && (radius < 200 || nearKerb))
                || (nearKerb && radius < 200)
                || RaceBotMath.NeedsRacingLine(radius, passOffset ?? 0, speed, EntryCar.AiCorneringSpeedFactor)
                || (passOffset is { } offset && RaceBotMath.CourseBoundaryErrorMeters(
                    offset, point.SideLeft, point.SideRight, halfWidth, reserve) > 0))
                return true;

            distance += point.Length;
            if (!_junctionEvaluator.TryNext(pointId, out pointId))
                break;
        }

        return false;
    }

    private (float SideLeft, float SideRight) GetPassCorridorWidths(float lookaheadMeters)
    {
        int pointId = CurrentSplinePointId;
        float sideLeft = float.PositiveInfinity;
        float sideRight = float.PositiveInfinity;
        float distance = 0;
        int visited = 0;
        while ((uint)pointId < (uint)_spline.Points.Length
               && distance <= Math.Max(0, lookaheadMeters)
               && visited++ < _spline.Points.Length)
        {
            ref readonly var point = ref _spline.Points[pointId];
            sideLeft = Math.Min(sideLeft, Math.Max(0, point.SideLeft));
            sideRight = Math.Min(sideRight, Math.Max(0, point.SideRight));
            distance += Math.Max(0, point.Length);
            if (point.NextId < 0 || point.NextId == pointId)
                break;
            pointId = point.NextId;
        }

        ref readonly var current = ref _spline.Points[CurrentSplinePointId];
        return (float.IsFinite(sideLeft) ? sideLeft : current.SideLeft,
            float.IsFinite(sideRight) ? sideRight : current.SideRight);
    }

    private float GetRaceLongitudinalDistance(RaceParticipantSnapshot participant, Vector3 fallbackForward)
    {
        if (_raceLayout != null && participant.Projection is { } projection)
        {
            float currentProgress = _currentVecLength > 1e-5f ? _currentVecProgress / _currentVecLength : 0;
            float currentDistance = _raceLayout.DistanceFromStart(CurrentSplinePointId, currentProgress, _spline.Points);
            return _raceLayout.SignedDistanceAhead(currentDistance, projection.DistanceFromStart);
        }

        if (_raceLayout != null && participant.AiState?._raceLayout != null)
        {
            float currentProgress = _currentVecLength > 1e-5f
                ? _currentVecProgress / _currentVecLength
                : 0;
            float participantProgress = participant.AiState._currentVecLength > 1e-5f
                ? participant.AiState._currentVecProgress / participant.AiState._currentVecLength
                : 0;
            return _raceLayout.SignedDistanceAhead(CurrentSplinePointId, currentProgress,
                participant.AiState.CurrentSplinePointId, participantProgress, _spline.Points);
        }

        var relative = participant.Status.Position - Status.Position;
        relative.Y = 0;
        return Vector3.Dot(relative, fallbackForward);
    }

    private float GetParticipantRelativeLateral(RaceParticipantSnapshot participant,
        Vector3 relative, Vector3 localLateral)
    {
        if (participant.AiState is { Initialized: true } aiState)
            return aiState.PhysicalLateralOffsetMeters - PhysicalLateralOffsetMeters;
        if (participant.Projection is { } projection)
            return projection.LateralOffsetMeters - PhysicalLateralOffsetMeters;
        return Vector3.Dot(relative, localLateral);
    }

    private void UpdateBaseLaneOffset()
    {
        ref readonly var point = ref _spline.Points[CurrentSplinePointId];
        bool followAuthoredLine = _gridLineMergePending || NeedsRacingLineAhead(Math.Max(30, CurrentSpeed * 2));
        _baseLateralOffsetMeters = followAuthoredLine ? 0 : GetRaceBaseLaneOffset(point);
        _playerLaneLimits = GetPlayerLaneLimits();
        if (_overtakeTargetSessionId.HasValue)
        {
            _targetLateralOffsetMeters = RaceBotMath.ClampLaneOffset(
                _committedPassLateralOffsetMeters, point.SideLeft, point.SideRight,
                _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1,
                RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed));
            return;
        }

        _baseLateralOffsetMeters = ClampBesidePlayers(_baseLateralOffsetMeters, point);
        if (_gridLineMergePending)
        {
            bool corridorOccupied = IsGridLineMergeCorridorOccupied(_baseLateralOffsetMeters);
            if (!_gridPathBlendStarted
                && RaceBotMath.CanBeginGridPathBlend(
                    _sessionManager.CurrentSession.Configuration.Type,
                    _sessionManager.ServerTimeMilliseconds,
                    _sessionManager.CurrentSession.StartTimeMilliseconds,
                    _gridLaunchDistanceMeters))
            {
                _gridPathBlendStarted = true;
                Log.Debug("Race bot {SessionId} blending grid path into spline after {LaunchDistance:F1} m",
                    EntryCar.SessionId, _gridLaunchDistanceMeters);
            }
            if (!_gridLineMergeStarted)
            {
                bool canBeginMerge = RaceBotMath.CanBeginGridLineMerge(
                    _sessionManager.CurrentSession.Configuration.Type,
                    _sessionManager.ServerTimeMilliseconds,
                    _sessionManager.CurrentSession.StartTimeMilliseconds,
                    _gridLaunchDistanceMeters, corridorOccupied);
                if (canBeginMerge)
                {
                    _gridLineMergeStarted = true;
                    Log.Debug("Race bot {SessionId} joining racing line after {LaunchDistance:F1} m: grid {GridOffset:F2} -> line {LineOffset:F2} m",
                        EntryCar.SessionId, _gridLaunchDistanceMeters,
                        _gridLaunchLateralOffsetMeters, _baseLateralOffsetMeters);
                }
            }

            _gridLineMergeBlocked = !_gridLineMergeStarted || corridorOccupied;
            if (_gridLineMergeBlocked)
            {
                _targetLateralOffsetMeters = _lateralOffsetMeters;
                return;
            }

            _targetLateralOffsetMeters = _baseLateralOffsetMeters;
            if (_gridPathBlend >= 1
                && Math.Abs(_lateralOffsetMeters - _targetLateralOffsetMeters) < 0.05f)
            {
                _gridLineMergePending = false;
                _gridLineMergeBlocked = false;
            }
            return;
        }

        if (_sessionManager.ServerTimeMilliseconds >= _returnToLineAt
            || ((followAuthoredLine || ReturningFromFailedPass) && IsPassReturnClear()))
            _targetLateralOffsetMeters = _baseLateralOffsetMeters;
        // The post-pass hold can outlast the road on this side too.
        else if (!UsingRacecraft && Math.Abs(_targetLateralOffsetMeters) >= RaceBotMath.MinimumPassingSeparationMeters
                 && !TryKeepPassLane(_targetLateralOffsetMeters) && IsPassReturnClear())
            _targetLateralOffsetMeters = _baseLateralOffsetMeters;
        else
            _targetLateralOffsetMeters = RaceBotMath.ClampLaneOffset(_targetLateralOffsetMeters,
                point.SideLeft, point.SideRight);
    }

    private (float Left, float Right)? GetPlayerLaneLimits()
    {
        if (_raceLayout == null || _racePhysicsWorld == null)
            return null;

        float leftLimit = float.NegativeInfinity;
        float rightLimit = float.PositiveInfinity;
        float ownOffset = PhysicalLateralOffsetMeters;
        float ownHalfWidth = _racePhysicsWorld.GetVehicleHalfWidthMeters(EntryCar.Model);
        const float overlapPreviewSeconds = 1.8f;
        const float overlapReserveMeters = 5;
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (car.AiControlled || !TryGetRaceParticipant(car, out var participant)
                || participant.Projection is not { } player
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;

            float lateral = player.LateralOffsetMeters - ownOffset;
            float clearance = RaceBotMath.RequiredPassSeparation(ownHalfWidth,
                _racePhysicsWorld.GetVehicleHalfWidthMeters(car.Model), stoppedObstacle: false) + PlayerSideReserveMeters;
            // A player in the same lane is handled by race following. Reserve space when
            // the cars already have a side to hold and their longitudinal paths overlap soon.
            if (Math.Abs(lateral) < 1 || Math.Abs(lateral) > clearance + 1.5f)
                continue;

            float gap = GetRaceLongitudinalDistance(participant, Vector3.Zero);

            float forwardReach = EntryCar.VehicleLengthPreMeters + car.VehicleLengthPostMeters
                                 + overlapReserveMeters + Math.Max(0, CurrentSpeed - participant.Speed) * overlapPreviewSeconds;
            float rearReach = EntryCar.VehicleLengthPostMeters + car.VehicleLengthPreMeters
                              + overlapReserveMeters + Math.Max(0, participant.Speed - CurrentSpeed) * overlapPreviewSeconds;
            if (gap > forwardReach || gap < -rearReach)
                continue;

            if (lateral < 0)
                leftLimit = Math.Max(leftLimit, player.LateralOffsetMeters + clearance);
            else
                rightLimit = Math.Min(rightLimit, player.LateralOffsetMeters - clearance);
        }

        return float.IsNegativeInfinity(leftLimit) && float.IsPositiveInfinity(rightLimit)
            ? null
            : (leftLimit, rightLimit);
    }

    private float ClampBesidePlayers(float requestedOffsetMeters, in SplinePoint point)
    {
        if (_playerLaneLimits is not { } limits
            || (requestedOffsetMeters >= limits.Left && requestedOffsetMeters <= limits.Right))
            return requestedOffsetMeters;

        float clearOffset = limits.Left <= limits.Right
            ? Math.Clamp(requestedOffsetMeters, limits.Left, limits.Right)
            : PhysicalLateralOffsetMeters;
        return RaceBotMath.ClampLaneOffset(clearOffset, point.SideLeft, point.SideRight,
            _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1,
            RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed));
    }

    private bool IsGridLineMergeCorridorOccupied(float targetOffsetMeters)
    {
        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return true;
        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));

        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var participant)
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;
            float longitudinal = GetRaceLongitudinalDistance(participant, forward);
            var relative = participant.Status.Position - Status.Position;
            relative.Y = 0;
            float participantOffset = PhysicalLateralOffsetMeters
                                      + GetParticipantRelativeLateral(participant, relative, lateral);
            // Let the next row join behind a car pulling away, before the first turn.
            if (participant.AiState != null && longitudinal > RaceBotMath.RaceGridMergeRearClearanceMeters
                && participant.Speed >= CurrentSpeed)
                continue;
            if (RaceBotMath.OccupiesGridLineMergeCorridor(longitudinal,
                    participantOffset, targetOffsetMeters))
                return true;
        }

        return false;
    }

    private float GetRaceBaseLaneOffset(in SplinePoint point)
    {
        float progress = _currentVecLength > 1e-5f ? _currentVecProgress / _currentVecLength : 0;
        float distance = _raceLayout?.DistanceFromStart(CurrentSplinePointId, progress, _spline.Points) ?? 0;
        return 0.5f * RaceBotMath.RacingLineOffset(point.SideLeft, point.SideRight,
            _racePersonalitySeed, distance);
    }

    private int CountNearbyRaceParticipants(float radiusMeters)
    {
        float radius = Math.Max(0, radiusMeters);
        float radiusSquared = radius * radius;
        int count = 0;
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (car.SessionId == EntryCar.SessionId
                || !TryGetRaceParticipant(car, out var participant)
                || Math.Abs(participant.Status.Position.Y - Status.Position.Y) >= 3)
                continue;
            var difference = participant.Status.Position - Status.Position;
            difference.Y = 0;
            if (difference.LengthSquared() <= radiusSquared)
                count++;
        }
        return count;
    }

    private bool TryBeginRaceOvertake(RaceObstacle obstacle, bool allowCloseContact = false)
    {
        bool stoppedObstacle = obstacle.IsStoppedCluster;
        var passTarget = obstacle.PassTarget;
        if (_configuration.Extra.AiParams.Behavior != AiBehaviorMode.Race
            || (_gridLineMergePending && !stoppedObstacle)
            || (UsingRacecraft && stoppedObstacle && !obstacle.Participant.ExternallyControlled)
            || (stoppedObstacle
                && _sessionManager.ServerTimeMilliseconds < _stoppedPassRecoveryCooldownUntil)
            || (!allowCloseContact && !stoppedObstacle
                && obstacle.ClearanceMeters <= RaceBotMath.EmergencyObstacleDistanceMeters)
            || (!stoppedObstacle
                && (_sessionManager.ServerTimeMilliseconds < _returnToLineAt
                    || _sessionManager.ServerTimeMilliseconds < _passCooldownUntil)))
            return false;
        if (RaceBotMath.IsStoppedObstacle(obstacle.Participant.Speed) && !stoppedObstacle)
            return false;
        if (!stoppedObstacle
            && !RaceBotMath.CanAttemptPassPair(passTarget.Car.SessionId,
                _recentPassTargetSessionId, _sessionManager.ServerTimeMilliseconds,
                _recentPassPairUntil))
            return false;
        if (RaceBotMath.IsReciprocalPass(EntryCar.SessionId,
                passTarget.AiState?._overtakeTargetSessionId))
            return false;

        float corridorLookahead = stoppedObstacle
            ? Math.Min(obstacle.PassTargetLongitudinalMeters + 10,
                Math.Max(RaceBotMath.StoppedObstaclePassPlanningDistanceMeters,
                    CurrentSpeed * 2f))
            : Math.Max(obstacle.PassTargetLongitudinalMeters + 10, Math.Max(60, PassPlanningSpeed * 4));
        if (stoppedObstacle && UsingRacecraft)
            corridorLookahead = obstacle.PassTargetLongitudinalMeters + 10;
        var corridor = GetPassCorridorWidths(corridorLookahead);
        float ownHalfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1;
        corridor = (RaceBotMath.LimitPassCorridorWidth(corridor.SideLeft, ownHalfWidth),
            RaceBotMath.LimitPassCorridorWidth(corridor.SideRight, ownHalfWidth));
        float obstacleHalfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(
            passTarget.Car.Model) ?? 1;
        float requiredSeparation = RaceBotMath.RequiredPassSeparation(ownHalfWidth,
            obstacleHalfWidth, stoppedObstacle);
        if (!stoppedObstacle && !passTarget.Car.AiControlled)
            requiredSeparation += PlayerSideReserveMeters;
        float trackEdgeReserve = RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed);
        bool predictivePlanner = RaceBotMath.ShouldUsePredictiveCorridorPlanner(
            CurrentSpeed, obstacle.Participant.Speed);
        float target;
        float? alternateTarget = null;
        float predictionHorizon = 0;
        int predictionCandidates = 0;
        float predictionCost = 0;
        if (predictivePlanner)
        {
            if (!TrySelectPredictivePassCorridor(obstacle, corridor, ownHalfWidth,
                    requiredSeparation, trackEdgeReserve, out target,
                    out alternateTarget, out predictionHorizon,
                    out predictionCandidates, out predictionCost))
                return false;
        }
        else if (!TrySelectLegacyMovingPassCorridor(obstacle, corridor, ownHalfWidth,
                     requiredSeparation, trackEdgeReserve, out target))
        {
            return false;
        }

        if (!RaceBotMath.IsPracticalPassTarget(_lateralOffsetMeters, target,
                obstacle.Participant.Speed))
            return false;

        if (!stoppedObstacle && (NeedsRacingLineAhead(corridorLookahead, target)
                                 || !HasReliablePredictivePassSurface(target, PassSurfacePreviewSeconds, ownHalfWidth, checkLane: true)))
            return false;

        CommitPass(obstacle, target, requiredSeparation, alternateTarget);
        Log.Debug("Race bot {SessionId} committed {PassKind} pass of {TargetSessionId} at {Distance:F1} m: lane {Current:F2} -> {Target:F2} m, obstacle {Obstacle:F2} m, required separation {Required:F2} m, corridor L/R {Left:F2}/{Right:F2} m, cluster {ClusterSize}, planner {Planner}, prediction {PredictionHorizon:F1} s/{PredictionCandidates} candidates, cost {PredictionCost:F2}",
            EntryCar.SessionId, stoppedObstacle ? "stopped-obstacle" : "racing",
            passTarget.Car.SessionId, obstacle.ClearanceMeters,
            _lateralOffsetMeters, target, obstacle.LateralOffsetMeters, requiredSeparation,
            corridor.SideLeft, corridor.SideRight, obstacle.ClusterSize,
            predictivePlanner ? "predictive" : "high-speed",
            predictionHorizon, predictionCandidates, predictionCost);
        return true;
    }

    private void CommitPass(RaceObstacle obstacle, float target, float requiredSeparation, float? alternateTarget)
    {
        var passTarget = obstacle.PassTarget;
        bool stoppedObstacle = obstacle.IsStoppedCluster;
        _targetLateralOffsetMeters = target;
        _committedPassLateralOffsetMeters = target;
        _alternatePassLateralOffsetMeters = alternateTarget;
        float envelopeCenter = (obstacle.EnvelopeMinimumEdgeMeters
                                + obstacle.EnvelopeMaximumEdgeMeters) * 0.5f;
        _passingLeft = target < envelopeCenter;
        _overtakeTargetSessionId = passTarget.Car.SessionId;
        _currentPassSeparationRecorded = false;
        _currentPassAccelerationClearanceRecorded = false;
        _passAccelerationClearanceSince = 0;
        _stoppedObstaclePass = stoppedObstacle;
        // The normal straight launch needs 25 m. A parked player can be closer
        // than that. Leave the launch line only after reserving a clear corridor.
        _passingGridObstruction = stoppedObstacle && RacecraftLaunch;
        if (_passingGridObstruction)
        {
            _gridLineMergePending = _gridLineMergeBlocked = false;
            _gridPathBlend = 1;
        }
        _requiredPassSeparationMeters = requiredSeparation;
        _passAccelerationSeparationMeters = RaceBotMath.PassAccelerationSeparation(
            requiredSeparation, stoppedObstacle);
        _overtakeExtensionCount = 0;
        _stoppedPassClusterSessionIds = stoppedObstacle ? obstacle.ClusterSessionIds : [];
        _lastPassContactManifoldCount = GetStoppedPassContactManifoldCount();
        _passContactSince = 0;
        _lastPassContactAt = 0;
        _blockedPassReverseUntil = 0;
        _blockedPassReplanCount = 0;
        _stoppedPassAheadSince = 0;
        PassCommitCount++;
        if (stoppedObstacle)
            StoppedObstaclePassCommitCount++;
        _overtakeUntil = _sessionManager.ServerTimeMilliseconds
                         + RaceBotMath.OvertakeCommitMilliseconds(
                             EntryCar.RaceAggression,
                             obstacle.ClearanceMeters);
    }

    private bool IsBeingPassed(bool requireSeparation = false)
    {
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var participant))
                continue;
            if (participant.AiState?._overtakeTargetSessionId == EntryCar.SessionId
                && (!requireSeparation
                    || participant.AiState._currentPassAccelerationClearanceRecorded))
                return true;
        }
        return false;
    }

    private float GetSeparatedPasserSpeed()
    {
        float passerSpeed = float.PositiveInfinity;
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var participant)
                || participant.AiState?._overtakeTargetSessionId != EntryCar.SessionId
                || !participant.AiState._currentPassSeparationRecorded)
                continue;
            passerSpeed = Math.Min(passerSpeed, participant.Speed);
        }
        return float.IsPositiveInfinity(passerSpeed) ? CurrentSpeed : passerSpeed;
    }

    private bool TryHoldMovingPass()
    {
        float lane = _committedPassLateralOffsetMeters;
        if (NeedsRacingLineAhead(Math.Max(30, PassPlanningSpeed * 1.75f), lane))
            return false;

        return TryKeepPassLane(lane);
    }

    private bool TryKeepPassLane(float lane)
    {
        // A pass can outlast the initial road preview. If the outer tyre would
        // run off the road, try a narrower lane on the same side before aborting.
        float halfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1;
        if (HasReliablePredictivePassSurface(lane, PassSurfacePreviewSeconds, halfWidth, checkLane: true))
            return true;

        float inner = MathF.CopySign(_requiredPassSeparationMeters + RaceBotMath.PredictivePassSafetyBufferMeters, lane);
        if (Math.Abs(inner) >= Math.Abs(lane)
            || !HasReliablePredictivePassSurface(inner, PassSurfacePreviewSeconds, halfWidth, checkLane: true)
            || !IsPassShiftClear(inner))
            return false;

        _committedPassLateralOffsetMeters = _targetLateralOffsetMeters = inner;
        return true;
    }

    private bool IsPassReturnClear() => IsPassShiftClear(_baseLateralOffsetMeters);

    private bool IsPassShiftClear(float targetOffset)
    {
        if (CurrentSpeed < 1)
            return false;

        // Allow for the commanded offset as well as the physical position. A car
        // can still be moving outwards when its pass times out.
        float returnDistance = Math.Max(Math.Abs(_lateralOffsetMeters - targetOffset),
            Math.Abs(PhysicalLateralOffsetMeters - targetOffset));
        float horizonSeconds = 1 + returnDistance / RaceBotMath.LaneOffsetTransitionRate(CurrentSpeed);
        if (horizonSeconds > RaceBotMath.MaximumPredictiveLaneChangeSeconds)
            return false;

        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return false;

        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Cross(Vector3.UnitY, forward);
        float halfWidth = _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1;
        return float.IsFinite(GetPredictiveLaneChangeCost(targetOffset, 0,
            halfWidth, horizonSeconds, forward, lateral));
    }

    private void EndRaceOvertake(bool completed, bool timedOut = false)
    {
        bool stoppedObstaclePass = _stoppedObstaclePass;
        if (completed)
        {
            long pairCooldownUntil = _sessionManager.ServerTimeMilliseconds
                                     + RaceBotMath.SamePairPassCooldownMilliseconds;
            _recentPassTargetSessionId = _overtakeTargetSessionId;
            _recentPassPairUntil = pairCooldownUntil;
            CompletedPassCount++;
            if (stoppedObstaclePass)
                StoppedObstaclePassCompletedCount++;
            _returnToLineAt = _sessionManager.ServerTimeMilliseconds
                              + RaceBotMath.PassLaneReleaseMilliseconds;
            var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
                car.SessionId == _overtakeTargetSessionId);
            if (targetCar != null && TryGetRaceParticipant(targetCar, out var participant)
                                  && participant.AiState != null)
            {
                participant.AiState._passCooldownUntil = Math.Max(
                    participant.AiState._passCooldownUntil,
                    _sessionManager.ServerTimeMilliseconds
                    + RaceBotMath.RecentlyPassedCooldownMilliseconds);
                participant.AiState._recentPassTargetSessionId = EntryCar.SessionId;
                participant.AiState._recentPassPairUntil = pairCooldownUntil;
            }
        }
        else
        {
            _returnToLineAt = _sessionManager.ServerTimeMilliseconds
                              + RaceBotMath.FailedPassLaneReleaseMilliseconds;
            long retryAt = _returnToLineAt + RaceBotMath.FailedPassRetryMilliseconds;
            _passCooldownUntil = Math.Max(_passCooldownUntil, retryAt);
            if (!stoppedObstaclePass && !UsingRacecraft)
                _failedPassReturnUntil = retryAt;
            if (timedOut && !stoppedObstaclePass && IsPassReturnClear())
            {
                _returnToLineAt = _sessionManager.ServerTimeMilliseconds;
                _targetLateralOffsetMeters = _baseLateralOffsetMeters;
                Log.Debug("Race bot {SessionId} returning to the racing line after a timed-out pass at spline point {SplinePointId}",
                    EntryCar.SessionId, CurrentSplinePointId);
            }
        }
        _overtakeTargetSessionId = null;
        _overtakeUntil = 0;
        _currentPassSeparationRecorded = false;
        _currentPassAccelerationClearanceRecorded = false;
        _passAccelerationClearanceSince = 0;
        _stoppedObstaclePass = false;
        _passingGridObstruction = false;
        _requiredPassSeparationMeters = RaceBotMath.MinimumPassingSeparationMeters;
        _passAccelerationSeparationMeters = RaceBotMath.MinimumPassAccelerationSeparationMeters;
        _committedPassLateralOffsetMeters = _targetLateralOffsetMeters;
        _alternatePassLateralOffsetMeters = null;
        _lastPassContactManifoldCount = 0;
        _passContactSince = 0;
        _lastPassContactAt = 0;
        _blockedPassReverseUntil = 0;
        _blockedPassReverseSteering = 0;
        _blockedPassReplanCount = 0;
        _stoppedPassAheadSince = 0;
        _stoppedPassClusterSessionIds = [];
        _overtakeExtensionCount = 0;
    }

    private bool HasCompletedRaceOvertake()
    {
        if (!TryGetOvertakeTargetWorldRelative(out var relative, out var longitudinal,
                out var lateral))
            return false;
        if (!_stoppedObstaclePass)
            return RaceBotMath.HasCompletedPass(_currentPassSeparationRecorded,
                relative.Length(), longitudinal, lateral);

        long now = _sessionManager.ServerTimeMilliseconds;
        if (_racePhysicsWorld != null && _overtakeTargetSessionId.HasValue)
        {
            long contacts = GetStoppedPassContactManifoldCount();
            if (contacts > _lastPassContactManifoldCount)
            {
                _stoppedPassAheadSince = 0;
                return false;
            }
        }

        if (!RaceBotMath.HasCompletedStoppedPass(_currentPassSeparationRecorded,
                longitudinal, lateral, _requiredPassSeparationMeters))
        {
            _stoppedPassAheadSince = 0;
            return false;
        }
        if (_stoppedPassAheadSince == 0)
            _stoppedPassAheadSince = now;
        return now - _stoppedPassAheadSince >= RaceBotMath.StoppedPassCompletionHoldMilliseconds
               && (_lastPassContactAt == 0
                   || now - _lastPassContactAt
                   >= RaceBotMath.StoppedPassCompletionHoldMilliseconds);
    }

    private bool UpdateStoppedPassContactRecovery()
    {
        if (!_stoppedObstaclePass || !_overtakeTargetSessionId.HasValue
                                  || _racePhysicsWorld == null)
            return false;
        long now = _sessionManager.ServerTimeMilliseconds;
        long contacts = GetStoppedPassContactManifoldCount();
        if (contacts <= _lastPassContactManifoldCount)
        {
            if (_passContactSince != 0 && now - _lastPassContactAt > 250)
                _passContactSince = 0;
            return false;
        }

        _lastPassContactManifoldCount = contacts;
        _lastPassContactAt = now;
        if (CurrentSpeed > 2.5f || now < _blockedPassReverseUntil)
        {
            _passContactSince = 0;
            return false;
        }
        if (_passContactSince == 0)
        {
            _passContactSince = now;
            return false;
        }
        if (now - _passContactSince < RaceBotMath.BlockedPassContactDelayMilliseconds)
            return false;

        if (RaceBotMath.ShouldAbandonBlockedPass(_blockedPassReplanCount))
        {
            byte targetSessionId = _overtakeTargetSessionId.Value;
            EndRaceOvertake(completed: false);
            _stoppedPassRecoveryCooldownUntil = now
                                                + RaceBotMath.StoppedPassRecoveryCooldownMilliseconds;
            Log.Debug("Race bot {SessionId} abandoned repeatedly blocked stopped-obstacle pass of {TargetSessionId}",
                EntryCar.SessionId, targetSessionId);
            return true;
        }

        if (_blockedPassReplanCount == 0 && _alternatePassLateralOffsetMeters.HasValue)
        {
            float previous = _committedPassLateralOffsetMeters;
            _committedPassLateralOffsetMeters = _alternatePassLateralOffsetMeters.Value;
            _alternatePassLateralOffsetMeters = previous;
            _targetLateralOffsetMeters = _committedPassLateralOffsetMeters;
            _passingLeft = _committedPassLateralOffsetMeters < PhysicalLateralOffsetMeters;
            _blockedPassReplanCount++;
            _passContactSince = now;
            _currentPassSeparationRecorded = false;
            _currentPassAccelerationClearanceRecorded = false;
            _passAccelerationClearanceSince = 0;
            _overtakeUntil = Math.Max(_overtakeUntil,
                now + RaceBotMath.PassExtensionMilliseconds);
            Log.Debug("Race bot {SessionId} replanning blocked stopped-obstacle pass of {TargetSessionId} on the alternate side",
                EntryCar.SessionId, _overtakeTargetSessionId.Value);
            return false;
        }

        _blockedPassReverseUntil = now + RaceBotMath.BlockedPassReverseMilliseconds;
        _blockedPassReverseSteering = _passingLeft ? 0.65f : -0.65f;
        _blockedPassReplanCount++;
        _passContactSince = 0;
        _currentPassAccelerationClearanceRecorded = false;
        _passAccelerationClearanceSince = 0;
        _overtakeUntil = Math.Max(_overtakeUntil,
            _blockedPassReverseUntil + RaceBotMath.PassExtensionMilliseconds);
        Log.Debug("Race bot {SessionId} reversing out of a blocked stopped-obstacle pass of {TargetSessionId}",
            EntryCar.SessionId, _overtakeTargetSessionId.Value);
        return false;
    }

    private long GetStoppedPassContactManifoldCount()
    {
        if (_racePhysicsWorld == null)
            return 0;
        if (_stoppedPassClusterSessionIds.Length == 0)
        {
            return _overtakeTargetSessionId.HasValue
                ? _racePhysicsWorld.GetVehicleContactManifoldCount(EntryCar.SessionId,
                    _overtakeTargetSessionId.Value)
                : 0;
        }

        long count = 0;
        foreach (byte sessionId in _stoppedPassClusterSessionIds)
            count += _racePhysicsWorld.GetVehicleContactManifoldCount(EntryCar.SessionId, sessionId);
        return count;
    }

    private float? GetOvertakeTargetLongitudinalDistance()
    {
        if (!_overtakeTargetSessionId.HasValue)
            return null;
        var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
            car.SessionId == _overtakeTargetSessionId.Value);
        if (targetCar == null || !TryGetRaceParticipant(targetCar, out var participant))
            return null;
        if (TryGetOvertakeTargetWorldRelative(out var relative, out var worldLongitudinal, out _)
            && relative.LengthSquared() <= 20 * 20)
            return worldLongitudinal;
        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return null;
        forward = Vector3.Normalize(forward);
        return GetRaceLongitudinalDistance(participant, forward);
    }

    private bool TryGetOvertakeTargetWorldRelative(out Vector3 relative,
        out float longitudinal, out float lateral)
    {
        relative = Vector3.Zero;
        longitudinal = 0;
        lateral = 0;
        if (!_overtakeTargetSessionId.HasValue)
            return false;
        var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
            car.SessionId == _overtakeTargetSessionId.Value);
        if (targetCar == null || !TryGetRaceParticipant(targetCar, out var participant))
            return false;

        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f)
            return false;
        forward = Vector3.Normalize(forward);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        relative = participant.Status.Position - Status.Position;
        relative.Y = 0;
        longitudinal = Vector3.Dot(relative, forward);
        lateral = GetParticipantRelativeLateral(participant, relative, right);
        return true;
    }

    private bool IsObstacle(EntryCar playerCar)
    {
        float aiRectWidth = 4; // Lane width
        float halfAiRectWidth = aiRectWidth / 2;
        float aiRectLength = 10; // length of rectangle infront of ai traffic
        float aiRectOffset = 1; // offset of the rectangle from ai position

        float obstacleRectWidth = 1; // width of obstacle car 
        float obstacleRectLength = 1; // length of obstacle car
        float halfObstacleRectWidth = obstacleRectWidth / 2;
        float halfObstanceRectLength = obstacleRectLength / 2;

        Vector3 forward = Vector3.Transform(-Vector3.UnitX, Matrix4x4.CreateRotationY(Status.Rotation.X));
        Matrix4x4 aiViewMatrix = Matrix4x4.CreateLookAt(Status.Position, Status.Position + forward, Vector3.UnitY);

        Matrix4x4 targetWorldViewMatrix = Matrix4x4.CreateRotationY(playerCar.Status.Rotation.X) * Matrix4x4.CreateTranslation(playerCar.Status.Position) * aiViewMatrix;

        Vector3 targetFrontLeft = Vector3.Transform(new Vector3(-halfObstanceRectLength, 0, halfObstacleRectWidth), targetWorldViewMatrix);
        Vector3 targetFrontRight = Vector3.Transform(new Vector3(-halfObstanceRectLength, 0, -halfObstacleRectWidth), targetWorldViewMatrix);
        Vector3 targetRearLeft = Vector3.Transform(new Vector3(halfObstanceRectLength, 0, halfObstacleRectWidth), targetWorldViewMatrix);
        Vector3 targetRearRight = Vector3.Transform(new Vector3(halfObstanceRectLength, 0, -halfObstacleRectWidth), targetWorldViewMatrix);

        static bool IsPointInside(Vector3 point, float width, float length, float offset)
            => MathF.Abs(point.X) >= width || (-point.Z >= offset && -point.Z <= offset + length);

        bool isObstacle = IsPointInside(targetFrontLeft, halfAiRectWidth, aiRectLength, aiRectOffset)
                          || IsPointInside(targetFrontRight, halfAiRectWidth, aiRectLength, aiRectOffset)
                          || IsPointInside(targetRearLeft, halfAiRectWidth, aiRectLength, aiRectOffset)
                          || IsPointInside(targetRearRight, halfAiRectWidth, aiRectLength, aiRectOffset);

        return isObstacle;
    }

    public void DetectObstacles()
    {
        if (!Initialized) return;
        if (Driver != null && (_sessionManager.CurrentSession.IsStoppedByRaceControl
                               || EntryCar.GetRaceControlMode() != RaceControlBotControlMode.Automatic))
        {
            if (IsOvertaking) EndRaceOvertake(completed: false);
            ResetRacecraft();
            SetTargetSpeed(0);
            return;
        }
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            && RaceBotMath.ShouldHoldForCountdown(_sessionManager.CurrentSession.Configuration.Type,
                _sessionManager.ServerTimeMilliseconds, _sessionManager.CurrentSession.StartTimeMilliseconds))
        {
            SetTargetSpeed(0);
            return;
        }

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            && EntryCar.GetRaceControlMode() == RaceControlBotControlMode.Stopped)
        {
            if (_overtakeTargetSessionId.HasValue)
                EndRaceOvertake(completed: false);
            SetTargetSpeed(0);
            return;
        }

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            && RaceBotMath.IsInRaceLaunchWindow(_sessionManager.CurrentSession.Configuration.Type,
                _sessionManager.ServerTimeMilliseconds, _sessionManager.CurrentSession.StartTimeMilliseconds))
        {
            // Grid rows are intentionally close. Applying normal stopped-car following logic here
            // releases the field one row at a time as each preceding row clears its random gap.
            // Give every participant the same launch window, then resume normal avoidance.
            _stoppedForObstacle = false;
            SetTargetSpeed(InitialMaxSpeed);
            return;
        }
            
        if (_configuration.Extra.AiParams.Behavior != AiBehaviorMode.Race
            && _sessionManager.ServerTimeMilliseconds < _ignoreObstaclesUntil)
        {
            SetTargetSpeed(MaxSpeed);
            return;
        }

        if (RaceBotMath.ShouldStopAfterReportedCollision(
                _configuration.Extra.AiParams.Behavior)
            && _sessionManager.ServerTimeMilliseconds < _stoppedForCollisionUntil)
        {
            SetTargetSpeed(0);
            return;
        }
            
        float targetSpeed = InitialMaxSpeed;
        float maxSpeed = InitialMaxSpeed;
        bool hasObstacle = false;
        bool passingWithSeparation = false;
        bool yieldingToPasser = false;
        bool stoppedQueue = false;
        bool checkPassTraffic = false;

        var splineLookahead = SplineLookahead();
        var playerObstacle = FindClosestPlayerObstacle();

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
        {
            UpdateBaseLaneOffset();
            if (Driver != null)
            {
                if (TryPlanRacecraft(splineLookahead.MaxSpeed)) return;
                _leavingRoom = false;
                if (Driver.Failure != null)
                {
                    if (IsOvertaking) EndRaceOvertake(completed: false);
                    ResetRacecraft();
                    Driver = null;
                }
            }
            if (_overtakeTargetSessionId.HasValue && !IsCurrentRacePassTargetEligible())
            {
                Log.Debug("Race bot {SessionId} abandoned pass of off-surface or recovering bot {TargetSessionId}",
                    EntryCar.SessionId, _overtakeTargetSessionId.Value);
                EndRaceOvertake(completed: false);
            }
            if (_overtakeTargetSessionId.HasValue && HasCompletedRaceOvertake())
            {
                Log.Debug("Race bot {SessionId} completed pass of {TargetSessionId}",
                    EntryCar.SessionId, _overtakeTargetSessionId.Value);
                EndRaceOvertake(completed: true);
            }
            else if (_overtakeTargetSessionId.HasValue && !_stoppedObstaclePass && !TryHoldMovingPass())
            {
                // Stop claiming the passing speed allowance before turn-in. Never steer
                // back across a car that still occupies the return corridor.
                EndRaceOvertake(completed: false, timedOut: true);
            }
            else if (_overtakeUntil != 0
                     && _sessionManager.ServerTimeMilliseconds >= _overtakeUntil)
            {
                float overtakeTargetSpeed = float.NaN;
                var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
                    car.SessionId == _overtakeTargetSessionId);
                if (targetCar != null && TryGetRaceParticipant(targetCar, out var targetParticipant))
                    overtakeTargetSpeed = targetParticipant.Speed;
                float longitudinalGap = GetOvertakeTargetLongitudinalDistance() ?? float.NaN;
                if (_currentPassSeparationRecorded
                    && RaceBotMath.ShouldExtendPass(longitudinalGap, CurrentSpeed,
                        overtakeTargetSpeed, EntryCar.RaceAggression,
                        _overtakeExtensionCount))
                {
                    _overtakeExtensionCount++;
                    _overtakeUntil = _sessionManager.ServerTimeMilliseconds
                                     + RaceBotMath.PassExtensionMilliseconds;
                    Log.Debug("Race bot {SessionId} extending pass of {TargetSessionId} ({Extension}/{MaximumExtensions}) at longitudinal gap {Gap:F1} m, speeds {PasserSpeed:F1}/{TargetSpeed:F1} m/s",
                        EntryCar.SessionId, _overtakeTargetSessionId,
                        _overtakeExtensionCount, RaceBotMath.MaximumPassExtensions, longitudinalGap,
                        CurrentSpeed, overtakeTargetSpeed);
                }
                else
                {
                    Log.Debug("Race bot {SessionId} timed out pass of {TargetSessionId} at longitudinal gap {Gap:F1} m, speeds {PasserSpeed:F1}/{TargetSpeed:F1} m/s",
                        EntryCar.SessionId, _overtakeTargetSessionId, longitudinalGap,
                        CurrentSpeed, overtakeTargetSpeed);
                    EndRaceOvertake(completed: false, timedOut: true);
                }
            }

            bool committedOvertake = _overtakeTargetSessionId.HasValue;
            bool beingPassed = IsBeingPassed();
            var raceObstacle = FindClosestRaceObstacle();
            bool recentObstacleContact = raceObstacle.HasValue
                                         && _racePhysicsWorld?.WasVehicleContactRecent(
                                             EntryCar.SessionId,
                                             raceObstacle.Value.Participant.Car.SessionId) == true;
            if (recentObstacleContact)
                ContinueAfterCollision(raceObstacle!.Value.Participant.Car.SessionId);
            bool persistThroughContact = raceObstacle.HasValue
                                         && _raceContactTargetSessionId
                                         == raceObstacle.Value.Participant.Car.SessionId
                                         && _sessionManager.ServerTimeMilliseconds
                                         < _raceContactPersistenceUntil;
            bool rootStoppedObstacle = raceObstacle is { IsStoppedCluster: true };
            stoppedQueue = rootStoppedObstacle || _stoppedObstaclePass;
            if (committedOvertake && UpdateStoppedPassContactRecovery())
                committedOvertake = false;
            float aggression = EntryCar.RaceAggression;
            ClosestAiObstacleDistance = raceObstacle.HasValue
                                        && raceObstacle.Value.Participant.AiState != null
                ? raceObstacle.Value.ClearanceMeters
                : -1;

            // The car ahead can still be moving back across our lane after
            // abandoning a pass. Give it room before trying to pass it back.
            bool returningAhead = raceObstacle is { Participant.AiState: { } frontBot,
                Participant.ExternallyControlled: false, Participant.Speed: >= 8,
                LongitudinalMeters: < RaceBotMath.PassCompletionClearanceMeters }
                && _sessionManager.ServerTimeMilliseconds < frontBot._failedPassReturnUntil;
            if (!committedOvertake && !returningAhead && raceObstacle.HasValue
                && RaceBotMath.CanAttemptPass(_sessionManager.CurrentSession.Configuration.Type,
                    _sessionManager.ServerTimeMilliseconds,
                    _sessionManager.CurrentSession.StartTimeMilliseconds)
                && (persistThroughContact
                    || RaceBotMath.ShouldAttemptPass(CurrentSpeed,
                        raceObstacle.Value.Participant.Speed,
                        raceObstacle.Value.ClearanceMeters, aggression,
                        Math.Min(InitialMaxSpeed, splineLookahead.MaxSpeed)))
                && (!RaceBotMath.IsStoppedObstacle(raceObstacle.Value.Participant.Speed)
                    || rootStoppedObstacle))
                committedOvertake = TryBeginRaceOvertake(raceObstacle.Value,
                    persistThroughContact);

            checkPassTraffic = raceObstacle is { } blocker
                               && ShouldCheckPassTraffic(blocker, committedOvertake, recentObstacleContact);

            // Keep turning space if a player or a STOP command holds the row ahead.
            if (RacecraftLaunch && !committedOvertake && raceObstacle is
                {
                    Participant.ExternallyControlled: true,
                    Participant.Speed: < RaceBotMath.ImmobilizedRaceBotSpeedMetersPerSecond,
                    ClearanceMeters: < RaceBotMath.RaceGridForwardLaunchDistanceMeters
                })
            {
                SetTargetSpeed(0);
                return;
            }

            if (raceObstacle.HasValue
                && raceObstacle.Value.ClearanceMeters <= RaceBotMath.EmergencyObstacleDistanceMeters
                && Math.Abs(raceObstacle.Value.RelativeLateralMeters)
                < _requiredPassSeparationMeters
                && !(committedOvertake && _stoppedObstaclePass))
            {
                if (persistThroughContact)
                {
                    // Once cars are trading paint, braking to zero locks the field together.
                    // Keep race throttle available while the lateral path separates them.
                    targetSpeed = InitialMaxSpeed;
                }
                else
                {
                    // A race car may brake hard for an overlapping corridor, but commanding a
                    // complete stop creates a self-sustaining queue when the cars are already
                    // rubbing. Preserve crawl drive until a legal passing lane opens.
                    targetSpeed = RaceBotMath.CongestionCrawlTargetSpeed(
                        raceObstacle.Value.Participant.Speed,
                        raceObstacle.Value.ClearanceMeters,
                        CountNearbyRaceParticipants(30));
                    hasObstacle = true;
                }
            }
            else if (committedOvertake && raceObstacle.HasValue)
            {
                bool mayAccelerate = _currentPassAccelerationClearanceRecorded
                                     || (_stoppedObstaclePass
                                         && _currentPassSeparationRecorded);
                if (!mayAccelerate)
                {
                    targetSpeed = RaceBotMath.CommittedPassApproachSpeed(
                        raceObstacle.Value.Participant.Speed, raceObstacle.Value.ClearanceMeters);
                    hasObstacle = true;
                }
                else
                {
                    passingWithSeparation = true;
                    targetSpeed = RaceBotMath.PassingTargetSpeed(InitialMaxSpeed,
                        EntryCar.RaceVehicleProfile?.TopSpeedMs ?? InitialMaxSpeed,
                        raceObstacle.Value.Participant.Speed, aggression);
                }
            }
            else if (committedOvertake)
            {
                float leadSpeed = 0;
                var targetCar = _entryCarManager.EntryCars.FirstOrDefault(car =>
                    car.SessionId == _overtakeTargetSessionId!.Value);
                if (targetCar != null && TryGetRaceParticipant(targetCar, out var participant))
                    leadSpeed = participant.Speed;
                bool mayAccelerate = _currentPassAccelerationClearanceRecorded
                                     || (_stoppedObstaclePass
                                         && _currentPassSeparationRecorded);
                if (mayAccelerate)
                {
                    passingWithSeparation = true;
                    targetSpeed = RaceBotMath.PassingTargetSpeed(InitialMaxSpeed,
                        EntryCar.RaceVehicleProfile?.TopSpeedMs ?? InitialMaxSpeed, leadSpeed, aggression);
                }
                else
                {
                    float longitudinal = GetOvertakeTargetLongitudinalDistance() ?? 0;
                    float clearance = Math.Max(0, longitudinal
                                                  - EntryCar.VehicleLengthPreMeters
                                                  - (targetCar?.VehicleLengthPostMeters ?? 0));
                    targetSpeed = RaceBotMath.CommittedPassApproachSpeed(leadSpeed, clearance);
                    hasObstacle = true;
                }
            }
            else if (raceObstacle.HasValue
                     && raceObstacle.Value.ClearanceMeters
                     < RaceBotMath.FollowingDecisionDistance(CurrentSpeed,
                         raceObstacle.Value.Participant.Speed, aggression))
            {
                float followingSpeed = RacecraftLaunch && raceObstacle.Value.Participant.ExternallyControlled
                    ? TrafficSpeedLimit()
                    : RaceBotMath.FollowingTargetSpeed(CurrentSpeed, raceObstacle.Value.Participant.Speed,
                        raceObstacle.Value.ClearanceMeters, aggression, _gridLineMergePending);
                targetSpeed = Math.Min(targetSpeed, followingSpeed);
                hasObstacle = true;
            }
            else if (!UsingRacecraft && !_gridLineMergePending
                     && raceObstacle is { Participant.AiState: { } front, Participant.ExternallyControlled: false } braking)
            {
                float limit = RaceBotMath.BrakingQueueSpeedLimit(CurrentSpeed, braking.ClearanceMeters,
                    braking.Participant.Speed, front.TargetSpeed, front.ClosestAiObstacleDistance, EntryCar.AiDeceleration);
                if (limit < targetSpeed)
                {
                    targetSpeed = limit;
                    hasObstacle = true;
                }
            }

            // Wait behind the queue with enough distance to turn into a free lane.
            // If a pass breaks down while the cars overlap, matching the leader
            // leaves no room to merge. Open a gap without relaxing emergency braking.
            if (!committedOvertake && (returningAhead || _sessionManager.ServerTimeMilliseconds < _failedPassReturnUntil)
                && raceObstacle is { Participant.AiState: not null, Participant.Speed: >= 8,
                    ClearanceMeters: <= RaceBotMath.EmergencyObstacleDistanceMeters } ahead)
            {
                targetSpeed = Math.Min(targetSpeed, ahead.Participant.Speed - 4);
                hasObstacle = true;
            }

            if (UsingRacecraft && !committedOvertake && !_gridLineMergePending
                && raceObstacle is { IsStoppedCluster: true,
                    Participant.Speed: < RaceBotMath.StoppedObstacleSpeedMetersPerSecond } stopped)
            {
                float approachSpeed = Math.Max(0, stopped.ClearanceMeters - 15) * 0.6f;
                targetSpeed = Math.Min(targetSpeed, approachSpeed);
                hasObstacle = true;
            }

            yieldingToPasser = !committedOvertake && beingPassed
                               && IsBeingPassed(requireSeparation: true);
        }
        else if (playerObstacle.distance < _minObstacleDistance
                 || splineLookahead.ClosestAiStateDistance < _minObstacleDistance)
        {
            targetSpeed = 0;
            hasObstacle = true;
        }
        else if (playerObstacle.distance < splineLookahead.ClosestAiStateDistance && playerObstacle.entryCar != null)
        {
            float playerSpeed = playerObstacle.entryCar.Status.Velocity.Length();

            if (playerSpeed < 0.1f)
            {
                playerSpeed = 0;
            }

            if ((playerSpeed < CurrentSpeed || playerSpeed == 0)
                && playerObstacle.distance < PhysicsUtils.CalculateBrakingDistance(CurrentSpeed - playerSpeed, EntryCar.AiDeceleration) * 2 + 20)
            {
                targetSpeed = Math.Max(WalkingSpeed, playerSpeed);
                hasObstacle = true;
            }
        }
        else if (splineLookahead.ClosestAiState != null)
        {
            float closestTargetSpeed = Math.Min(splineLookahead.ClosestAiState.CurrentSpeed, splineLookahead.ClosestAiState.TargetSpeed);
            float followingGap = PhysicsUtils.CalculateBrakingDistance(CurrentSpeed - closestTargetSpeed,
                EntryCar.AiDeceleration) * 2 + 20;
            if ((closestTargetSpeed < CurrentSpeed || splineLookahead.ClosestAiState.CurrentSpeed == 0)
                && splineLookahead.ClosestAiStateDistance < followingGap)
            {
                targetSpeed = Math.Max(WalkingSpeed, closestTargetSpeed);
                hasObstacle = true;
            }
        }

        float normalRouteSpeedLimit = splineLookahead.MaxSpeed;
        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race)
            normalRouteSpeedLimit *= RaceBotMath.GridPaceFactor(
                _configuration.Extra.AiParams.MaxSpeedVariationPercent, EntryCar.SessionId, EntryCar.RaceUsesFullPace);
        float routeSpeedLimit = passingWithSeparation
            ? RaceBotMath.PassingCornerSpeedLimit(normalRouteSpeedLimit,
                EntryCar.RaceVehicleProfile?.TopSpeedMs ?? InitialMaxSpeed,
                EntryCar.RaceAggression)
            : normalRouteSpeedLimit;
        targetSpeed = Math.Min(routeSpeedLimit, targetSpeed);
        if (EntryCar.RaceVehicleProfile is { } vehicle)
            targetSpeed = Math.Min(targetSpeed, vehicle.TopSpeedMs);
        if (yieldingToPasser && !_yieldingToPasser)
            _yieldSpeedReference = CurrentSpeed;
        if (yieldingToPasser)
            targetSpeed = RaceBotMath.YieldingTargetSpeed(targetSpeed, _yieldSpeedReference,
                GetSeparatedPasserSpeed(), EntryCar.RaceAggression);
        if (yieldingToPasser != _yieldingToPasser)
        {
            Log.Debug("Race bot {SessionId} {YieldState} for an active pass at {TargetSpeed:F1} m/s",
                EntryCar.SessionId, yieldingToPasser ? "yielding" : "stopped yielding",
                targetSpeed);
            _yieldingToPasser = yieldingToPasser;
        }
        if (!yieldingToPasser)
            _yieldSpeedReference = 0;

        if (CurrentSpeed == 0 && !_stoppedForObstacle)
        {
            _stoppedForObstacle = true;
            _stoppedForObstacleSince = _sessionManager.ServerTimeMilliseconds;
            _obstacleHonkStart = _stoppedForObstacleSince + _random.Next(3000, 7000);
            _obstacleHonkEnd = _obstacleHonkStart + _random.Next(500, 1500);
            Log.Verbose("AI {SessionId} stopped for obstacle", EntryCar.SessionId);
        }
        else if (CurrentSpeed > 0 && _stoppedForObstacle)
        {
            _stoppedForObstacle = false;
            Log.Verbose("AI {SessionId} no longer stopped for obstacle", EntryCar.SessionId);
        }
        else if (_configuration.Extra.AiParams.Behavior != AiBehaviorMode.Race
                 && _stoppedForObstacle
                 && _sessionManager.ServerTimeMilliseconds - _stoppedForObstacleSince
                 > _configuration.Extra.AiParams.IgnoreObstaclesAfterMilliseconds)
        {
            _ignoreObstaclesUntil = _sessionManager.ServerTimeMilliseconds + 10_000;
            Log.Verbose("AI {SessionId} ignoring obstacles until {IgnoreObstaclesUntil}", EntryCar.SessionId, _ignoreObstaclesUntil);
        }

        // Use the physical gap when merging or when the passing lane is occupied.
        if ((UsingRacecraft && stoppedQueue)
            || (_racePhysicsWorld != null && (checkPassTraffic || (_gridLineMergePending && _gridPathBlendStarted))))
        {
            float trafficLimit = TrafficSpeedLimit();
            if (trafficLimit < targetSpeed)
            {
                targetSpeed = trafficLimit;
                hasObstacle = true;
            }
        }
        float deceleration = EntryCar.AiDeceleration;
        if (!hasObstacle)
        {
            deceleration *= EntryCar.AiCorneringBrakeForceFactor;
        }
        
        MaxSpeed = maxSpeed;
        SetTargetSpeed(targetSpeed, deceleration, EntryCar.AiAcceleration);
    }

    public void StopForCollision()
    {
        if (!RaceBotMath.ShouldStopAfterReportedCollision(
                _configuration.Extra.AiParams.Behavior)
            || ShouldIgnorePlayerObstacles())
            return;

        int duration = _random.Next(EntryCar.AiMinCollisionStopTimeMilliseconds,
            EntryCar.AiMaxCollisionStopTimeMilliseconds);
        _stoppedForCollisionUntil = _sessionManager.ServerTimeMilliseconds + duration;
    }

    public void ContinueAfterCollision(byte otherSessionId)
    {
        if (_configuration.Extra.AiParams.Behavior != AiBehaviorMode.Race)
            return;
        if (_raceContactTargetSessionId != otherSessionId || _raceContactPersistenceUntil < _sessionManager.ServerTimeMilliseconds)
        {
            var pace = _sessionManager.CurrentSession.Pace;
            pace?.Invalidate(EntryCar.SessionId);
            pace?.Invalidate(otherSessionId);
        }
        _raceContactTargetSessionId = otherSessionId;
        _raceContactPersistenceUntil = Math.Max(_raceContactPersistenceUntil,
            _sessionManager.ServerTimeMilliseconds
            + RaceBotMath.RaceContactPersistenceMilliseconds);
    }

    /// <returns>0 is the rear <br/> Angle is counterclockwise</returns>
    public float GetAngleToCar(CarStatus car)
    {
        float challengedAngle = (float) (Math.Atan2(Status.Position.X - car.Position.X, Status.Position.Z - car.Position.Z) * 180 / Math.PI);
        if (challengedAngle < 0)
            challengedAngle += 360;
        float challengedRot = Status.GetRotationAngle();

        challengedAngle += challengedRot;
        challengedAngle %= 360;

        return challengedAngle;
    }

    private void SetTargetSpeed(float speed, float deceleration, float acceleration)
    {
        TargetSpeed = speed;
        if (speed < CurrentSpeed)
        {
            Acceleration = -deceleration;
        }
        else if (speed > CurrentSpeed)
        {
            Acceleration = acceleration;
        }
        else
        {
            Acceleration = 0;
        }
    }

    private void SetTargetSpeed(float speed)
    {
        SetTargetSpeed(speed, EntryCar.AiDeceleration, EntryCar.AiAcceleration);
    }

    private RaceGridPose CreateSplinePose(int pointId)
    {
        if (!_junctionEvaluator.TryNext(pointId, out var nextPointId))
            throw new InvalidOperationException($"Cannot orient race bot at spline point {pointId}");
        var tangent = Vector3.Normalize(_spline.Points[nextPointId].Position - _spline.Points[pointId].Position);
        var rotation = new Vector3
        {
            X = MathF.Atan2(tangent.Z, tangent.X) - MathF.PI / 2,
            Y = (MathF.Atan2(new Vector2(tangent.Z, tangent.X).Length(), tangent.Y) - MathF.PI / 2) * -1f,
            Z = _spline.Operations.GetCamber(pointId, 0)
        };
        return new RaceGridPose(_spline.Points[pointId].Position,
            RacePhysicsMath.FromProtocolRotation(rotation));
    }

    private CatmullRom.CatmullRomPoint GetCurrentSplineSample(out int nextPoint)
    {
        if (!_junctionEvaluator.TryNext(CurrentSplinePointId, out nextPoint))
            throw new InvalidOperationException($"Cannot get next spline point for {CurrentSplinePointId}");
        return CatmullRom.Evaluate(_spline.Points[CurrentSplinePointId].Position,
            _spline.Points[nextPoint].Position, _startTangent, _endTangent,
            _currentVecLength > 1e-5f ? _currentVecProgress / _currentVecLength : 0);
    }

    private Vector3 GetRaceSteeringTarget(float lookAheadMeters, float lateralOffsetMeters) =>
        GetRaceSteeringTarget(lookAheadMeters, lateralOffsetMeters, 0, out _);

    private Vector3 GetRaceSteeringTarget(float lookAheadMeters, float lateralOffsetMeters, float edgeOffset,
        out Vector3 racingLine)
    {
        var sample = GetCurrentSplineSample(out int nextPointId);
        var cursor = sample.Position;
        int endPointId = nextPointId;
        float remaining = Math.Max(0, lookAheadMeters);
        int visited = 0;

        while ((uint)endPointId < (uint)_spline.Points.Length
               && visited++ < _spline.Points.Length)
        {
            var end = _spline.Points[endPointId].Position;
            var segment = end - cursor;
            float segmentLength = segment.Length();
            if (segmentLength > 1e-5f && remaining <= segmentLength)
            {
                var tangent = segment / segmentLength;
                var lateral = Vector3.Cross(Vector3.UnitY, tangent);
                racingLine = cursor + tangent * remaining;
                if (lateral.LengthSquared() < 1e-6f)
                    return racingLine;
                float offset = RaceBotMath.ClampLaneOffset(lateralOffsetMeters,
                    _spline.Points[endPointId].SideLeft, _spline.Points[endPointId].SideRight,
                    _racePhysicsWorld?.GetVehicleHalfWidthMeters(EntryCar.Model) ?? 1,
                    _overtakeTargetSessionId.HasValue
                        ? RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed)
                        : 0.15f);
                return racingLine + Vector3.Normalize(lateral) * (offset + edgeOffset);
            }

            remaining -= segmentLength;
            cursor = end;
            int followingPointId = _spline.Points[endPointId].NextId;
            if (followingPointId < 0 || followingPointId == endPointId)
            {
                if (_raceLayout?.IsPointToPoint == true)
                {
                    var tangent = end - _spline.Points[_spline.Points[endPointId].PreviousId].Position;
                    racingLine = end + Vector3.Normalize(tangent) * remaining;
                    return racingLine;
                }
                break;
            }
            endPointId = followingPointId;
        }

        racingLine = cursor;
        return cursor;
    }

    public void PrepareRacePhysics(float fixedDeltaSeconds)
    {
        if (!Initialized || _racePhysicsWorld == null || EntryCar.RaceVehicleProfile == null)
            return;

        long currentTime = _sessionManager.ServerTimeMilliseconds;
        bool raceCountdown = RaceBotMath.ShouldHoldForCountdown(_sessionManager.CurrentSession.Configuration.Type,
            currentTime, _sessionManager.CurrentSession.StartTimeMilliseconds);
        bool holdForRaceControl = _sessionManager.CurrentSession.IsStoppedByRaceControl;
        bool hold = raceCountdown || holdForRaceControl;
        var raceControlMode = EntryCar.GetRaceControlMode();
        bool stopForRaceControl = !hold && raceControlMode == RaceControlBotControlMode.Stopped;
        if (hold)
        {
            _holdingForRaceStart = true;
            CurrentSpeed = 0;
            TargetSpeed = 0;
            Acceleration = 0;
        }
        else if (_holdingForRaceStart)
        {
            _holdingForRaceStart = false;
            SetTargetSpeed(InitialMaxSpeed);
        }

        if (!holdForRaceControl && RaceBotMath.CanTransitionLane(_sessionManager.CurrentSession.Configuration.Type,
                currentTime, _sessionManager.CurrentSession.StartTimeMilliseconds))
        {
            float transitionMultiplier = _overtakeTargetSessionId.HasValue || _leavingRoom ? 4
                : _gridLineMergePending ? RaceBotMath.RaceGridMergeTransitionMultiplier : 1;
            _lateralOffsetMeters = _gridLineMergePending
                ? RaceBotMath.AdvanceLaneOffset(_lateralOffsetMeters,
                    _targetLateralOffsetMeters, CurrentSpeed, fixedDeltaSeconds,
                    transitionMultiplier)
                : RaceBotMath.AdvanceReachableLaneOffset(_lateralOffsetMeters,
                    _targetLateralOffsetMeters, PhysicalLateralOffsetMeters, CurrentSpeed,
                    fixedDeltaSeconds, transitionMultiplier, _stoppedObstaclePass);
        }

        var sample = GetCurrentSplineSample(out _);
        var tangent = Vector3.Normalize(sample.Tangent);
        var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, tangent));
        var targetPosition = sample.Position + lateral * _lateralOffsetMeters;
        var targetForward = tangent;
        Vector3 gridLaunchTarget = default;
        if (_gridLineMergePending)
        {
            if (_gridPathBlendStarted)
            {
                _gridPathBlend = RaceBotMath.AdvanceGridPathBlend(_gridPathBlend,
                    CurrentSpeed, fixedDeltaSeconds);
            }
            gridLaunchTarget = RaceBotMath.GridLaunchLineTarget(_gridLaunchOrigin,
                _gridLaunchForward, _physicsLastPosition, sample.Position.Y);
            targetPosition = Vector3.Lerp(gridLaunchTarget, targetPosition, _gridPathBlend);
            targetForward = RaceBotMath.BlendGridLaunchForward(_gridLaunchForward,
                tangent, _gridPathBlend);
        }
        float courseErrorMeters = Math.Abs(PhysicalLateralOffsetMeters - _lateralOffsetMeters);
        ref readonly var coursePoint = ref _spline.Points[CurrentSplinePointId];
        float vehicleHalfWidth = _racePhysicsWorld.GetVehicleHalfWidthMeters(EntryCar.Model);
        float courseBoundaryErrorMeters = _gridLineMergePending
            ? 0
            : RaceBotMath.CourseBoundaryErrorMeters(PhysicalLateralOffsetMeters,
                coursePoint.SideLeft, coursePoint.SideRight, vehicleHalfWidth, 0.15f);
        bool closePass = _passingGridObstruction || (UsingRacecraft && _stoppedObstaclePass && CurrentSpeed < 8);
        float steeringLateralOffsetMeters = closePass ? _targetLateralOffsetMeters : _lateralOffsetMeters;
        if (courseBoundaryErrorMeters > 0)
        {
            steeringLateralOffsetMeters = RaceBotMath.ClampLaneOffset(
                steeringLateralOffsetMeters, coursePoint.SideLeft, coursePoint.SideRight,
                vehicleHalfWidth,
                RaceBotMath.OffroadRecoveryEdgeReserveMeters(courseBoundaryErrorMeters));
        }
        // The rate-limited lane command can still point into the player's side of the road
        // after the planner reserves room. Apply that limit to the steering preview as well.
        steeringLateralOffsetMeters = ClampBesidePlayers(steeringLateralOffsetMeters, coursePoint);
        float steeringLookAhead = RaceBotPhysicsWorld.GetSteeringLookAheadMeters(CurrentSpeed,
            courseErrorMeters, courseBoundaryErrorMeters);
        if (closePass)
            steeringLookAhead = Math.Min(steeringLookAhead,
                Math.Max(RaceBotMath.EmergencyObstacleDistanceMeters, CurrentSpeed));
        Vector3 steeringTargetPosition;
        if (!_gridLineMergePending)
        {
            steeringTargetPosition = GetRaceSteeringTarget(steeringLookAhead, steeringLateralOffsetMeters);
        }
        else if (_gridPathBlend > 0)
        {
            // The steering target is ahead of the car, so sample the blend at that
            // distance. A blocked lane change must still preview the first bend.
            float previewBlend = Math.Min(1, _gridPathBlend
                + steeringLookAhead / RaceBotMath.RaceGridPathBlendDistanceMeters);
            steeringTargetPosition = Vector3.Lerp(
                gridLaunchTarget + _gridLaunchForward * steeringLookAhead,
                GetRaceSteeringTarget(steeringLookAhead, steeringLateralOffsetMeters), previewBlend);
        }
        else
        {
            steeringTargetPosition = targetPosition + targetForward * steeringLookAhead;
        }
        var vehicleStep = RaceBotVehicleDynamics.Step(CurrentSpeed, TargetSpeed, fixedDeltaSeconds,
            EntryCar.RaceVehicleProfile);
        float maximumAcceleration = vehicleStep.AccelerationMetersPerSecondSquared > 0
            ? vehicleStep.AccelerationMetersPerSecondSquared
            : EntryCar.AiAcceleration;
        float? manualSteering = null;
        float? manualAcceleration = null;
        bool reverseRecovery = false;
        if (!hold && raceControlMode == RaceControlBotControlMode.Manual)
        {
            var input = EntryCar.GetRaceControlInput();
            bool fresh = DateTimeOffset.UtcNow - input.UpdatedAt <= TimeSpan.FromMilliseconds(750);
            manualSteering = fresh ? input.Steering : 0;
            manualAcceleration = fresh
                ? input.Throttle * Math.Max(0.1f, maximumAcceleration)
                  - input.Brake * EntryCar.RaceVehicleProfile.MaxBrakeDeceleration
                : -EntryCar.RaceVehicleProfile.MaxBrakeDeceleration;
        }
        else if (!hold && raceControlMode == RaceControlBotControlMode.Automatic
                       && currentTime < _blockedPassReverseUntil)
        {
            manualSteering = _blockedPassReverseSteering;
            manualAcceleration = -EntryCar.RaceVehicleProfile.MaxBrakeDeceleration * 0.45f;
            reverseRecovery = true;
        }
        _racePhysicsWorld.SetBotControl(EntryCar.SessionId, new RaceBotPhysicsControl(hold,
            stopForRaceControl,
            targetPosition, steeringTargetPosition, targetForward, TargetSpeed,
            Math.Max(0.1f, maximumAcceleration),
            EntryCar.RaceVehicleProfile.MaxBrakeDeceleration, EntryCar.RaceVehicleProfile.LateralGripG,
            manualSteering, manualAcceleration, reverseRecovery,
            CourseBoundaryErrorMeters: courseBoundaryErrorMeters, RecoveryPosition: sample.Position));
        _lastTick = currentTime;
    }

    public void CompleteRacePhysics(float fixedDeltaSeconds)
    {
        if (!Initialized || _racePhysicsWorld == null
            || !_racePhysicsWorld.TryGetBotState(EntryCar.SessionId, out var physicsState))
            return;

        var sampleBeforeMove = GetCurrentSplineSample(out _);
        var forward = Vector3.Normalize(sampleBeforeMove.Tangent);
        float forwardProgress = CalculatePhysicsForwardProgress(physicsState.Position, _physicsLastPosition,
            forward, physicsState.RecoveryCount, _physicsRecoveryCount,
            _gridLineMergePending ? 0 : Vector3.Dot(_physicsLastPosition - sampleBeforeMove.Position, forward));
        if (_raceLayout?.IsPointToPoint == true && CurrentSplinePointId == _raceLayout.Route[0]
                                               && _currentVecProgress == 0)
        {
            // The rear slots are on the approach to point zero. Start accumulating spline
            // progress when the chassis reaches that point, after driving the approach itself.
            float distancePastStart = Vector3.Dot(physicsState.Position - sampleBeforeMove.Position, forward);
            forwardProgress = Math.Min(forwardProgress, Math.Max(0, distancePastStart));
        }
        if (_gridLineMergePending)
        {
            _gridLaunchDistanceMeters = Math.Max(_gridLaunchDistanceMeters,
                RaceBotMath.GridLaunchDistance(_gridLaunchOrigin, _gridLaunchForward,
                    physicsState.Position));
        }
        if (!Move(_currentVecProgress + forwardProgress))
        {
            Despawn();
            return;
        }
        if (_racePhysicsWorld.Hillclimb is { } hillclimb && CompleteHillclimb(hillclimb, physicsState))
            return;

        _physicsLastPosition = physicsState.Position;
        if (_physicsRecoveryCount != physicsState.RecoveryCount)
        {
            _launchRpmActive = false;
            ResetRacecraft();
            _sessionManager.CurrentSession.Pace?.Invalidate(EntryCar.SessionId);
            if (_overtakeTargetSessionId.HasValue)
                EndRaceOvertake(completed: false);
            _returnToLineAt = 0;
            _failedPassReturnUntil = 0;
            _lateralOffsetMeters = _targetLateralOffsetMeters = 0;
            _stoppedPassRecoveryCooldownUntil = _sessionManager.ServerTimeMilliseconds
                                                + RaceBotMath.StoppedPassRecoveryCooldownMilliseconds;
        }
        _physicsRecoveryCount = physicsState.RecoveryCount;
        var currentSample = GetCurrentSplineSample(out _);
        var currentForward = currentSample.Tangent with { Y = 0 };
        if (currentForward.LengthSquared() > 1e-6f)
        {
            currentForward = Vector3.Normalize(currentForward);
            var lateral = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, currentForward));
            PhysicalLateralOffsetMeters = Vector3.Dot(physicsState.Position - currentSample.Position, lateral);
            bool afterLaunchWindow = !RaceBotMath.ShouldHoldForCountdown(
                                         _sessionManager.CurrentSession.Configuration.Type,
                                         _sessionManager.ServerTimeMilliseconds,
                                         _sessionManager.CurrentSession.StartTimeMilliseconds)
                                     && !RaceBotMath.IsInRaceLaunchWindow(
                                         _sessionManager.CurrentSession.Configuration.Type,
                                         _sessionManager.ServerTimeMilliseconds,
                                         _sessionManager.CurrentSession.StartTimeMilliseconds);
            if (afterLaunchWindow)
                MaximumAbsoluteLateralOffsetMeters = Math.Max(MaximumAbsoluteLateralOffsetMeters,
                    Math.Abs(PhysicalLateralOffsetMeters));
            if (_overtakeTargetSessionId.HasValue)
            {
                bool hasWorldRelative = TryGetOvertakeTargetWorldRelative(out var relative,
                    out var longitudinalGap, out var relativeLateral);
                float separation = Math.Abs(relativeLateral);
                bool closeEnoughToEvaluate = hasWorldRelative
                                             && relative.LengthSquared()
                                             <= RaceBotMath.PassSeparationEvaluationDistanceMeters
                                             * RaceBotMath.PassSeparationEvaluationDistanceMeters
                                             && longitudinalGap
                                             <= RaceBotMath.PassSeparationEvaluationDistanceMeters
                                             && separation
                                             <= RaceBotMath.MaximumPlausiblePassSeparationMeters;
                // Let a car accelerate once it has established its own lane, without
                // forcing it to coast at the leader's speed until it is within 15 m.
                bool closeEnoughForAcceleration = hasWorldRelative
                                                  && relative.LengthSquared() <= RaceBotMath.PassAccelerationCheckDistanceMeters
                                                      * RaceBotMath.PassAccelerationCheckDistanceMeters
                                                  && separation <= RaceBotMath.MaximumPlausiblePassSeparationMeters;
                if (closeEnoughToEvaluate)
                    MaximumPassSeparationMeters = Math.Max(MaximumPassSeparationMeters, separation);
                if (!_currentPassSeparationRecorded
                    && closeEnoughToEvaluate
                    && separation >= _requiredPassSeparationMeters)
                {
                    _currentPassSeparationRecorded = true;
                    SeparatedPassCount++;
                    Log.Debug("Race bot {SessionId} achieved passing separation from {TargetSessionId}: {Separation:F2} m",
                        EntryCar.SessionId, _overtakeTargetSessionId.Value, separation);
                }
                // A narrowing lane can take back clearance after the bot has started to pass.
                if (_currentPassAccelerationClearanceRecorded && closeEnoughForAcceleration
                    && !_stoppedObstaclePass
                    && RaceBotMath.ShouldResetPassAccelerationClearance(separation,
                        _passAccelerationSeparationMeters))
                {
                    _currentPassAccelerationClearanceRecorded = false;
                    _passAccelerationClearanceSince = 0;
                    Log.Debug("Race bot {SessionId} lost pass acceleration clearance from {TargetSessionId}: {Separation:F2} m",
                        EntryCar.SessionId, _overtakeTargetSessionId.Value, separation);
                }
                if (!_currentPassAccelerationClearanceRecorded && closeEnoughForAcceleration)
                {
                    if (RaceBotMath.ShouldResetPassAccelerationClearance(separation,
                            _passAccelerationSeparationMeters))
                        _passAccelerationClearanceSince = 0;
                    else if (_passAccelerationClearanceSince == 0
                             && RaceBotMath.HasPassAccelerationClearance(separation,
                                 _passAccelerationSeparationMeters))
                        _passAccelerationClearanceSince = _sessionManager.ServerTimeMilliseconds;
                    else if (RaceBotMath.HasSustainedPassAccelerationClearance(separation,
                                 _passAccelerationSeparationMeters,
                                 _passAccelerationClearanceSince,
                                 _sessionManager.ServerTimeMilliseconds, _stoppedObstaclePass))
                    {
                        _currentPassAccelerationClearanceRecorded = true;
                        Log.Debug("Race bot {SessionId} sustained pass acceleration clearance from {TargetSessionId}: {Separation:F2} m",
                            EntryCar.SessionId, _overtakeTargetSessionId.Value, separation);
                    }
                }
            }
        }
        CurrentSpeed = Math.Max(0, physicsState.ForwardSpeed);
        Acceleration = physicsState.LongitudinalAcceleration;
        _steeringAngleRadians = physicsState.SteeringAngleRadians;
        Status.Timestamp = _sessionManager.ServerTimeMilliseconds;
        Status.Position = physicsState.ProtocolPosition;
        Status.Rotation = RacePhysicsMath.ToProtocolRotation(physicsState.Orientation);
        Status.Velocity = physicsState.Velocity;
        ApplyStatusTelemetry();
    }

    private bool CompleteHillclimb(RaceHillclimbCourse course, RaceBotPhysicsState physicsState)
    {
        // A recovery relocation is not a timed crossing.
        if (physicsState.RecoveryCount != _physicsRecoveryCount)
            return false;
        long now = _sessionManager.ServerTimeMilliseconds;
        if (!_hillclimbStartedAt.HasValue && course.Start.CrossedForward(_physicsLastPosition, physicsState.Position))
            _hillclimbStartedAt = now;

        float progress = _raceLayout!.DistanceFromStart(CurrentSplinePointId,
            _currentVecProgress / _currentVecLength, _spline.Points);
        if (_hillclimbStartedAt is not { } startedAt || _raceLayout.LengthMeters - progress > 50f
            || !course.Finish.CrossedForward(_physicsLastPosition, physicsState.Position))
            return false;

        ReportRaceLap(now, startedAt, 1);
        Despawn();
        return true;
    }

    private void ReportRaceLap(long now, long startedAt, byte completedLaps)
    {
        _sessionManager.OnLapCompleted(EntryCar, EntryCar.AiName ?? $"Bot {EntryCar.SessionId}", new LapCompletedIncoming
        {
            Timestamp = (uint)now,
            LapTime = (uint)Math.Max(1, now - startedAt),
            Splits = [],
            Cuts = 0,
            NumLap = completedLaps
        });
    }

    internal static float CalculatePhysicsForwardProgress(Vector3 position, Vector3 previousPosition,
        Vector3 forward, int recoveryCount, int previousRecoveryCount, float alongTrackError = 0)
    {
        if (recoveryCount != previousRecoveryCount)
            return 0;

        // Inside and outside lines travel different distances. Keep the steering and
        // braking preview aligned with the chassis without advancing a stationary car.
        float travel = Math.Max(0, Vector3.Dot(position - previousPosition, forward));
        return travel + Math.Clamp(alongTrackError, -0.25f * travel, 0.25f * travel);
    }

    private void ApplyDrivetrainTelemetry(RaceBotVehicleProfile profile)
    {
        var telemetry = RaceBotVehicleDynamics.GetTelemetry(CurrentSpeed, profile, Status.Gear);
        Status.Gear = telemetry.ProtocolGear;
        Status.EngineRpm = telemetry.EngineRpm;
        if (!_launchRpmActive)
            return;

        var session = _sessionManager.CurrentSession;
        if (session.Configuration.Type != SessionType.Race || session.IsStoppedByRaceControl
            || EntryCar.GetRaceControlMode() != RaceControlBotControlMode.Automatic || Status.Gear != 2)
        {
            _launchRpmActive = false;
            return;
        }

        long elapsed = session.SessionTimeMilliseconds;
        ushort launchRpm = RaceBotVehicleDynamics.GetLaunchRpm(profile, elapsed, _racePersonalitySeed);
        // Once the clutch locks, braking back into first must not bring the revs up again.
        if (elapsed >= 0 && Status.EngineRpm >= launchRpm)
            _launchRpmActive = false;
        else
            Status.EngineRpm = Math.Max(Status.EngineRpm, launchRpm);
    }

    private void ApplyStatusTelemetry()
    {
        float tyreAngularSpeed = GetTyreAngularSpeed(CurrentSpeed, EntryCar.TyreDiameterMeters);
        byte encodedTyreAngularSpeed = (byte)(Math.Clamp(
            MathF.Round(MathF.Log10(tyreAngularSpeed + 1f) * 20f) * Math.Sign(tyreAngularSpeed), -100f, 154f) + 100f);
        byte encodedSteering = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            ? RaceBotPhysicsWorld.EncodeSteeringAngle(_steeringAngleRadians)
            : (byte)127;
        Status.SteerAngle = encodedSteering;
        Status.WheelAngle = encodedSteering;
        Status.TyreAngularSpeed[0] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[1] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[2] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[3] = encodedTyreAngularSpeed;
        if (EntryCar.RaceVehicleProfile != null)
            ApplyDrivetrainTelemetry(EntryCar.RaceVehicleProfile);
        Status.StatusFlag = GetLights(_configuration.Extra.AiParams.EnableDaytimeLights,
                                _weatherManager.CurrentSunPosition, _randomTwilight)
                            | (_sessionManager.ServerTimeMilliseconds < _stoppedForCollisionUntil
                               || CurrentSpeed < 20 / 3.6f ? CarStatusFlags.HazardsOn : 0)
                            | (CurrentSpeed == 0 || Acceleration < 0 ? CarStatusFlags.BrakeLightsOn : 0)
                            | (_stoppedForObstacle && _sessionManager.ServerTimeMilliseconds > _obstacleHonkStart
                               && _sessionManager.ServerTimeMilliseconds < _obstacleHonkEnd ? CarStatusFlags.Horn : 0)
                            | GetWiperSpeed(_weatherManager.CurrentWeather.RainIntensity)
                            | _indicator;
    }

    public void Update(float? fixedDeltaSeconds = null)
    {
        if (!Initialized)
            return;

        var ops = _spline.Operations;

        long currentTime = _sessionManager.ServerTimeMilliseconds;
        long dt = fixedDeltaSeconds.HasValue
            ? (long)Math.Round(fixedDeltaSeconds.Value * 1000)
            : currentTime - _lastTick;
        _lastTick = currentTime;

        bool raceCountdown = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
                             && RaceBotMath.ShouldHoldForCountdown(_sessionManager.CurrentSession.Configuration.Type,
                                 currentTime, _sessionManager.CurrentSession.StartTimeMilliseconds);
        if (raceCountdown)
        {
            _holdingForRaceStart = true;
            CurrentSpeed = 0;
            TargetSpeed = 0;
            Acceleration = 0;
            dt = 0;
        }
        else if (_holdingForRaceStart)
        {
            _holdingForRaceStart = false;
            SetTargetSpeed(InitialMaxSpeed);
        }

        if (_configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
            && EntryCar.RaceVehicleProfile != null)
        {
            var step = RaceBotVehicleDynamics.Step(CurrentSpeed, TargetSpeed, dt / 1000f,
                EntryCar.RaceVehicleProfile);
            CurrentSpeed = step.SpeedMetersPerSecond;
            Acceleration = step.AccelerationMetersPerSecondSquared;
        }
        else if (Acceleration != 0)
        {
            CurrentSpeed += Acceleration * (dt / 1000.0f);
                
            if ((Acceleration < 0 && CurrentSpeed < TargetSpeed) || (Acceleration > 0 && CurrentSpeed > TargetSpeed))
            {
                CurrentSpeed = TargetSpeed;
                Acceleration = 0;
            }
        }

        float moveMeters = (dt / 1000.0f) * CurrentSpeed;
        if (!Move(_currentVecProgress + moveMeters) || !_junctionEvaluator.TryNext(CurrentSplinePointId, out var nextPoint))
        {
            Log.Debug("Car {SessionId} reached spline end, despawning", EntryCar.SessionId);
            Despawn();
            return;
        }

        CatmullRom.CatmullRomPoint smoothPos = CatmullRom.Evaluate(ops.Points[CurrentSplinePointId].Position, 
            ops.Points[nextPoint].Position, 
            _startTangent, 
            _endTangent, 
            _currentVecProgress / _currentVecLength);
            
        Vector3 rotation = new Vector3
        {
            X = MathF.Atan2(smoothPos.Tangent.Z, smoothPos.Tangent.X) - MathF.PI / 2,
            Y = (MathF.Atan2(new Vector2(smoothPos.Tangent.Z, smoothPos.Tangent.X).Length(), smoothPos.Tangent.Y) - MathF.PI / 2) * -1f,
            Z = ops.GetCamber(CurrentSplinePointId, _currentVecProgress / _currentVecLength)
        };

        float tyreAngularSpeed = GetTyreAngularSpeed(CurrentSpeed, EntryCar.TyreDiameterMeters);
        byte encodedTyreAngularSpeed =  (byte) (Math.Clamp(MathF.Round(MathF.Log10(tyreAngularSpeed + 1.0f) * 20.0f) * Math.Sign(tyreAngularSpeed), -100.0f, 154.0f) + 100.0f);

        float lateralStep = Math.Max(0, dt / 1000f) * 1.5f;
        _lateralOffsetMeters = Math.Abs(_targetLateralOffsetMeters - _lateralOffsetMeters) <= lateralStep
            ? _targetLateralOffsetMeters
            : _lateralOffsetMeters + Math.Sign(_targetLateralOffsetMeters - _lateralOffsetMeters) * lateralStep;
        var lateral = Vector3.Cross(Vector3.UnitY, Vector3.Normalize(smoothPos.Tangent));

        Status.Timestamp = _sessionManager.ServerTimeMilliseconds;
        Status.Position = (smoothPos.Position + lateral * _lateralOffsetMeters) with { Y = smoothPos.Position.Y + EntryCar.AiSplineHeightOffsetMeters };
        Status.Rotation = rotation;
        Status.Velocity = smoothPos.Tangent * CurrentSpeed;
        Status.SteerAngle = 127;
        Status.WheelAngle = 127;
        Status.TyreAngularSpeed[0] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[1] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[2] = encodedTyreAngularSpeed;
        Status.TyreAngularSpeed[3] = encodedTyreAngularSpeed;
        if (EntryCar.RaceVehicleProfile != null)
            ApplyDrivetrainTelemetry(EntryCar.RaceVehicleProfile);
        else
        {
            Status.EngineRpm = (ushort)MathUtils.Lerp(EntryCar.AiIdleEngineRpm, EntryCar.AiMaxEngineRpm,
                CurrentSpeed / _configuration.Extra.AiParams.MaxSpeedMs);
            Status.Gear = 2;
        }
        Status.StatusFlag = GetLights(_configuration.Extra.AiParams.EnableDaytimeLights, _weatherManager.CurrentSunPosition, _randomTwilight)
                            | (_sessionManager.ServerTimeMilliseconds < _stoppedForCollisionUntil || CurrentSpeed < 20 / 3.6f ? CarStatusFlags.HazardsOn : 0)
                            | (CurrentSpeed == 0 || Acceleration < 0 ? CarStatusFlags.BrakeLightsOn : 0)
                            | (_stoppedForObstacle && _sessionManager.ServerTimeMilliseconds > _obstacleHonkStart && _sessionManager.ServerTimeMilliseconds < _obstacleHonkEnd ? CarStatusFlags.Horn : 0)
                            | GetWiperSpeed(_weatherManager.CurrentWeather.RainIntensity)
                            | _indicator;
    }
        
    private static float GetTyreAngularSpeed(float speed, float wheelDiameter)
    {
        return speed / (MathF.PI * wheelDiameter) * 6;
    }

    private static CarStatusFlags GetWiperSpeed(float rainIntensity)
    {
        return rainIntensity switch
        {
            < 0.05f => 0,
            < 0.25f => CarStatusFlags.WiperLevel1,
            < 0.5f => CarStatusFlags.WiperLevel2,
            _ => CarStatusFlags.WiperLevel3
        };
    }
    
    private static CarStatusFlags GetLights(bool daytimeLights, SunPosition? sunPosition, double twilight)
    {
        const CarStatusFlags lightFlags = CarStatusFlags.LightsOn | CarStatusFlags.HighBeamsOff;
        if (daytimeLights || sunPosition == null) return lightFlags;

        return sunPosition.Value.Altitude < twilight ? lightFlags : 0;
    }
}
