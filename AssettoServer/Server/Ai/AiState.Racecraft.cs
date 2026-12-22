using System;
using System.Numerics;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Shared.Model;

namespace AssettoServer.Server.Ai;

public partial class AiState
{
    internal RacecraftDriver? Driver { get; set; }
    internal float TrackLength => _raceLayout?.LengthMeters ?? 0;
    internal int Repositions => _physicsRecoveryCount + _manualRepositions;
    internal int FieldRecoveries { get; private set; }
    private int _manualRepositions;
    private Manoeuvre _lastMove;
    private long _holdLineUntil;
    private bool _defended;
    private long _nextPositionAt;
    private float _positionOffset;
    private bool _leavingRoom;
    private bool _mergingFromClosingLane;
    private bool _passingGridObstruction;
    private const float PassingLineReserveMeters = 0.28f;
    private const float PassPreviewSeconds = 1.5f;
    private const float TrafficBufferMeters = 1.25f;
    private const float MergeReactionSeconds = 0.25f;
    private const float PassSurfacePreviewSeconds = 3f;
    private const float OverlapMeters = 4.5f;
    // Signed changes in direction, in half-turns, from ObserveRacecraft.
    private const int TurnAtPassPreview = 15;
    private const int TurnAtBrakePreview = 19;
    private bool UsingRacecraft => Driver is { Failure: null };
    private bool RacecraftLaunch => _gridLineMergePending && UsingRacecraft;

    private void ResetRacecraft()
    {
        _lastMove = Manoeuvre.Line;
        _holdLineUntil = _nextPositionAt = 0;
        _defended = false;
        _positionOffset = 0;
        _leavingRoom = false;
        _mergingFromClosingLane = false;
        _passingGridObstruction = false;
        if (Driver != null)
        {
            _yieldingToPasser = false;
            _yieldSpeedReference = 0;
        }
    }

    private struct TrafficWindow
    {
        public float Left, Right, Ahead, Behind, FrontSpeed, RearSpeed, FrontOffset, RearOffset;
        public float SpeedCap;
        public bool Alongside, RearAttacking;
    }

    // Only the tactical part is learned. Holds, launch, stopped queues, reversals and
    // recovery use the normal race logic and never wait for a model decision.
    private bool TryPlanRacecraft(float routeLimit)
    {
        _mergingFromClosingLane = false;
        long now = _sessionManager.ServerTimeMilliseconds;
        if (Driver is not { Failure: null } driver || _gridLineMergePending || _stoppedObstaclePass
            || _racePhysicsWorld == null || _raceLayout == null
            || _sessionManager.CurrentSession.Configuration.Type != SessionType.Race
            || now < _stoppedPassRecoveryCooldownUntil || now < _blockedPassReverseUntil
            || !_racePhysicsWorld.IsBotRaceObstacleEligible(EntryCar.SessionId))
            return false;

        var obstacle = FindClosestRaceObstacle();
        if (obstacle is { IsStoppedCluster: true } && IsOvertaking)
            EndRaceOvertake(completed: false, timedOut: true);
        if (obstacle is { IsStoppedCluster: true } or { Participant.Speed: < RaceBotMath.StoppedObstacleSpeedMetersPerSecond })
            return false;
        var sample = GetCurrentSplineSample(out _);
        var forward = sample.Tangent with { Y = 0 };
        if (forward.LengthSquared() < 1e-6f) return false;
        forward = Vector3.Normalize(forward);
        var lateral = Vector3.Cross(Vector3.UnitY, forward);
        float halfWidth = _racePhysicsWorld.GetVehicleHalfWidthMeters(EntryCar.Model);
        float reserve = RaceBotMath.PassTrackEdgeReserveMeters(CurrentSpeed);
        float horizon = Math.Max(18, CurrentSpeed * PassPreviewSeconds);
        var widths = GetPassCorridorWidths(horizon);
        float left = RaceBotMath.ClampLaneOffset(-6, widths.SideLeft, widths.SideRight, halfWidth, reserve);
        float right = RaceBotMath.ClampLaneOffset(6, widths.SideLeft, widths.SideRight, halfWidth, reserve);
        // A pass can outlast the road preview. Keep checking the outer side until the
        // car has actually merged, even after the pass reservation has been released.
        float lane = PassSurfaceOffset(IsOvertaking ? _committedPassLateralOffsetMeters : _targetLateralOffsetMeters,
            PhysicalLateralOffsetMeters);
        if (Math.Abs(lane) > 0.1f && !HasReliablePredictivePassSurface(lane, PassSurfacePreviewSeconds,
                halfWidth, checkLane: true))
        {
            _mergingFromClosingLane = true;
            if (lane < 0) left = 0;
            else right = 0;
        }
        var traffic = InspectRaceTraffic(forward, lateral, halfWidth, left, right);
        var profile = EntryCar.RaceVehicleProfile!;
        float speed = Math.Min(InitialMaxSpeed, profile.TopSpeedMs);
        routeLimit *= RaceBotMath.GridPaceFactor(_configuration.Extra.AiParams.MaxSpeedVariationPercent,
            EntryCar.SessionId, EntryCar.RaceUsesFullPace);
        float free = Math.Min(speed, routeLimit);
        float aggression = EntryCar.RaceAggression;
        bool beingPassed = IsBeingPassed();
        bool alongside = traffic.Alongside;
        if (traffic.Behind > 45 && !alongside) _defended = false;

        float? separatedTargetGap = null;
        if (IsOvertaking)
        {
            if (!IsCurrentRacePassTargetEligible())
                EndRaceOvertake(false);
            else if (HasCompletedRaceOvertake())
                EndRaceOvertake(true);
            else
            {
                if (_currentPassSeparationRecorded)
                    separatedTargetGap = GetOvertakeTargetLongitudinalDistance();
                // Once ahead, merge as the lane narrows. Keep the reservation
                // until completion or the original deadline.
                bool laneEnds = _committedPassLateralOffsetMeters < left - 0.4f
                                || _committedPassLateralOffsetMeters > right + 0.4f;
                bool ahead = separatedTargetGap <= 0;
                if (!alongside && (now >= _overtakeUntil || (laneEnds && !ahead))
                    && IsPassReturnClear())
                    EndRaceOvertake(false, timedOut: true);
            }
        }

        // Each candidate is checked before it is exposed to either the trainer or the actor.
        Span<float> observation = stackalloc float[RacecraftDriver.Inputs];
        ObserveRacecraft(observation, free, left, right, forward, lateral, traffic);
        int mask = RacecraftDriver.Choices(Manoeuvre.Line);
        float attackLeft = 0, attackRight = 0, separation = 0;
        bool canMove = !IsOvertaking && !alongside && !beingPassed && now >= _holdLineUntil
                       && now >= _returnToLineAt;
        if (canMove && HasRoomToAttack(widths.SideLeft, widths.SideRight, halfWidth)
            && obstacle is { } lead && now >= _passCooldownUntil
            && lead.ClearanceMeters > RaceBotMath.EmergencyObstacleDistanceMeters
            && lead.ClearanceMeters <= 27 + 15 * aggression
            && Math.Max(CurrentSpeed, free) > lead.Participant.Speed - 1
            && HasAttackWindow(observation[TurnAtPassPreview], lead.LongitudinalMeters, CurrentSpeed - lead.Participant.Speed)
            && RaceBotMath.CanAttemptPass(_sessionManager.CurrentSession.Configuration.Type, now,
                _sessionManager.CurrentSession.StartTimeMilliseconds)
            && RaceBotMath.CanAttemptPassPair(lead.Participant.Car.SessionId, _recentPassTargetSessionId,
                now, _recentPassPairUntil)
            && !RaceBotMath.IsReciprocalPass(EntryCar.SessionId, lead.Participant.AiState?._overtakeTargetSessionId))
        {
            separation = RaceBotMath.RequiredPassSeparation(halfWidth,
                _racePhysicsWorld.GetVehicleHalfWidthMeters(lead.Participant.Car.Model), false)
                + (lead.Participant.AiState == null ? PlayerSideReserveMeters : 0);
            float margin = Math.Max(3.65f, separation + 0.75f);
            attackLeft = Math.Max(left, lead.LateralOffsetMeters - margin);
            attackRight = Math.Min(right, lead.LateralOffsetMeters + margin);
            if (lead.LateralOffsetMeters - attackLeft >= separation + PassingLineReserveMeters
                && CanEnterLane(lead, attackLeft, traffic, halfWidth))
                mask |= RacecraftDriver.Choices(Manoeuvre.AttackLeft);
            if (attackRight - lead.LateralOffsetMeters >= separation + PassingLineReserveMeters
                && CanEnterLane(lead, attackRight, traffic, halfWidth))
                mask |= RacecraftDriver.Choices(Manoeuvre.AttackRight);
        }

        float setupLeft = Math.Max(left, -1.35f);
        float setupRight = Math.Min(right, 1.35f);
        bool defending = traffic.Behind is > 12 and < 40 && traffic.RearSpeed > CurrentSpeed - 1;
        if (canMove && !_defended && now >= _nextPositionAt && traffic.Behind > 12 && traffic.Ahead > 12 && !traffic.RearAttacking
            && !NeedsRacingLineAhead(horizon))
        {
            if (setupLeft < -0.75f && setupLeft >= traffic.Left
                && CanPosition(setupLeft, halfWidth, forward, lateral))
                mask |= RacecraftDriver.Choices(defending ? Manoeuvre.DefendLeft : Manoeuvre.Left);
            if (setupRight > 0.75f && setupRight <= traffic.Right
                && CanPosition(setupRight, halfWidth, forward, lateral))
                mask |= RacecraftDriver.Choices(defending ? Manoeuvre.DefendRight : Manoeuvre.Right);
        }
        if (alongside || beingPassed || traffic.RearAttacking || IsOvertaking && now > _holdLineUntil)
            mask |= RacecraftDriver.Choices(Manoeuvre.Yield);

        // Avoid three copies of the same action on straights. The brake settings
        // advance a falling speed target by about 50 or 100 ms at full deceleration.
        if (routeLimit >= speed || routeLimit > CurrentSpeed + 3)
            mask &= RacecraftDriver.NormalBraking;
        if (!driver.TryDecide(observation, mask, out int action)) return false;
        var move = (Manoeuvre)(action / RacecraftDriver.BrakeOptions);
        int braking = action % RacecraftDriver.BrakeOptions;
        if (move is Manoeuvre.AttackLeft or Manoeuvre.AttackRight && obstacle is { } target)
        {
            CommitPass(target, move == Manoeuvre.AttackLeft ? attackLeft : attackRight, separation, null);
            _positionOffset = 0;
            _holdLineUntil = now + 2500;
        }
        else if (move is Manoeuvre.Left or Manoeuvre.Right or Manoeuvre.DefendLeft or Manoeuvre.DefendRight)
        {
            _positionOffset = move is Manoeuvre.Left or Manoeuvre.DefendLeft ? setupLeft : setupRight;
            _holdLineUntil = now + 1800;
            _nextPositionAt = now + 4500;
            // Limit the defender to one positioning move until the challenge ends.
            if (defending) _defended = true;
        }
        else if (move == Manoeuvre.Yield && IsOvertaking && !alongside && now > _holdLineUntil
                 && GetOvertakeTargetLongitudinalDistance() > 8 && IsPassReturnClear())
        {
            EndRaceOvertake(false, timedOut: true);
        }

        if (IsOvertaking)
            _targetLateralOffsetMeters = _committedPassLateralOffsetMeters;
        else if (now < _holdLineUntil && _positionOffset != 0)
            _targetLateralOffsetMeters = _positionOffset;
        else if (now >= _returnToLineAt)
            _targetLateralOffsetMeters = 0;

        ref readonly var point = ref _spline.Points[CurrentSplinePointId];
        float desired = Math.Clamp(_targetLateralOffsetMeters, left, right);
        if (IsOvertaking && separatedTargetGap < -(OverlapMeters + 0.5f) && IsPassReturnClear())
            desired = 0;
        // Keep an occupied side free even if the preferred line changes on corner entry.
        _leavingRoom = alongside;
        desired = traffic.Left <= traffic.Right ? Math.Clamp(desired, traffic.Left, traffic.Right)
            : PhysicalLateralOffsetMeters;
        _targetLateralOffsetMeters = ClampBesidePlayers(RaceBotMath.ClampLaneOffset(desired,
            point.SideLeft, point.SideRight, halfWidth, reserve), point);

        bool clearPass = IsOvertaking && _currentPassAccelerationClearanceRecorded;
        if (clearPass)
            free = Math.Min(speed, RaceBotMath.PassingCornerSpeedLimit(routeLimit, profile.TopSpeedMs, aggression));
        if (obstacle is { } front)
        {
            ClosestAiObstacleDistance = front.ClearanceMeters;
            // The traffic speed cap below protects every car. Keep the extra
            // approach gap for client-authoritative cars and their delayed updates.
            if (!clearPass && front.Participant.AiState == null
                && front.Participant.Car.SessionId == _overtakeTargetSessionId)
            {
                float approach = RaceBotMath.CommittedPassApproachSpeed(front.Participant.Speed,
                    front.ClearanceMeters);
                if (Math.Abs(front.RelativeLateralMeters) >= _requiredPassSeparationMeters)
                    approach = Math.Max(approach, CurrentSpeed);
                free = Math.Min(free, approach);
            }
            if (Math.Abs(front.RelativeLateralMeters) < RaceBotMath.MinimumPassingSeparationMeters
                     && (front.Participant.Speed < 8
                        || front.ClearanceMeters <= RaceBotMath.EmergencyObstacleDistanceMeters))
                free = Math.Min(free, RaceBotMath.FollowingTargetSpeed(CurrentSpeed, front.Participant.Speed,
                    front.ClearanceMeters, aggression));
        }
        else ClosestAiObstacleDistance = -1;

        // A lift holds the speed at the start of the manoeuvre. Reapplying a
        // percentage to the current speed at 10 Hz can bring both cars to a stop.
        bool yield = move == Manoeuvre.Yield || (!IsOvertaking && beingPassed
            && IsBeingPassed(requireSeparation: true) && (alongside || traffic.Behind < 18));
        if (yield)
        {
            if (!_yieldingToPasser) _yieldSpeedReference = CurrentSpeed;
            free = RaceBotMath.YieldingTargetSpeed(free, _yieldSpeedReference, GetSeparatedPasserSpeed(), aggression);
        }
        _yieldingToPasser = yield;
        // Keep one early-brake step in reserve for a quarter turn within 2.5 seconds.
        if (Math.Abs(observation[TurnAtBrakePreview]) >= 0.5f && CurrentSpeed >= routeLimit - 1.5f)
            braking = Math.Max(braking, 1);
        if (braking != 0)
            free = Math.Min(free, Math.Max(0, routeLimit - braking * 0.05f * EntryCar.AiDeceleration));
        _lastMove = move;
        _stoppedForObstacle = false;
        MaxSpeed = InitialMaxSpeed;
        SetTargetSpeed(Math.Max(0, Math.Min(free, traffic.SpeedCap)));
        return true;
    }

    // A leader braking for a tight bend can briefly look catchable. Committing
    // too early spends the usable exit in the cooldown from an aborted pass.
    internal static bool HasAttackWindow(float turn, float gap, float closingSpeed) =>
        (closingSpeed > -1 || gap <= RaceBotMath.PassCompletionEvaluationDistanceMeters)
        && (Math.Abs(turn) <= 0.25f || gap - Math.Max(0, closingSpeed) * PassPreviewSeconds <= OverlapMeters);

    internal static float LimitMergeReservation(float limit, float center, float separation,
        float clearance, float closingSpeed, float? brakingLane = null)
    {
        // A projected overlap can push the trailing car off the road. If it can
        // still brake in line, reserve less space until the cars actually overlap.
        bool clear = clearance >= 0 && (closingSpeed <= 0
            || clearance - TrafficBufferMeters >= closingSpeed * MergeReactionSeconds);
        // Steering farther into a closing lane costs braking grip before overlap.
        if (clear && closingSpeed > 0 && brakingLane is { } current
            && current * separation < 0 && Math.Abs(current) < Math.Abs(limit) * 0.5f)
            return current;

        float occupied = clear ? 0 : center - separation;
        return separation > 0 ? Math.Min(limit * 0.5f, occupied) : Math.Max(limit * 0.5f, occupied);
    }

    // Keep the close-range and player limits. At a distance allow a three-second
    // approach to a moving bot, always subject to the stopping distance below.
    internal static float ClosingLimit(float space, bool predictable) =>
        Math.Clamp(space * 0.65f, -6, predictable ? Math.Max(12f, space / 3) : 12);

    internal static bool GridPathsConverge(float clearance, float closingSpeed, float side, float separation,
        float lateralClosingSpeed, float deceleration)
    {
        if (closingSpeed <= 0 || side * lateralClosingSpeed <= 0) return false;
        // Distance closed during reaction and braking to match the car ahead.
        float horizon = MergeReactionSeconds + 0.5f * closingSpeed / Math.Max(1f, deceleration);
        return clearance < closingSpeed * horizon
               && Math.Abs(side) - separation < Math.Abs(lateralClosingSpeed) * horizon;
    }

    internal static float PassSurfaceOffset(float planned, float physical) =>
        Math.Abs(physical) > Math.Abs(planned) ? physical : planned;

    // Leave room for the car following the racing line, even when the passing lane is clear.
    internal static bool HasRoomToAttack(float left, float right, float halfWidth) =>
        Math.Min(left, right) >= halfWidth + 0.15f;

    private bool CanEnterLane(RaceObstacle lead, float offset, TrafficWindow traffic, float halfWidth) =>
        offset >= traffic.Left && offset <= traffic.Right
        && RaceBotMath.IsPracticalPassTarget(_lateralOffsetMeters, offset, lead.Participant.Speed)
        && !IsPassTargetOccupied(offset, lead.Participant.Car.SessionId, lead.LongitudinalMeters, false)
        && HasReliablePredictivePassSurface(offset, PassSurfacePreviewSeconds, halfWidth, checkLane: true);

    private bool CanPosition(float offset, float halfWidth, Vector3 forward, Vector3 lateral) =>
        float.IsFinite(GetPredictiveLaneChangeCost(offset, 0, halfWidth, 1.8f, forward, lateral))
        && HasReliablePredictivePassSurface(offset, PassPreviewSeconds, halfWidth, checkLane: true);

    // Let Classic plan grid merges and stopped queues, keeping the same braking
    // envelope as the actor when the intended lane is still occupied.
    private float TrafficSpeedLimit()
    {
        var tangent = GetCurrentSplineSample(out _).Tangent with { Y = 0 };
        if (tangent.LengthSquared() < 1e-6f) return float.PositiveInfinity;
        var forward = Vector3.Normalize(tangent);
        return InspectRaceTraffic(forward, Vector3.Cross(Vector3.UnitY, forward),
            _racePhysicsWorld!.GetVehicleHalfWidthMeters(EntryCar.Model), -6, 6).SpeedCap;
    }

    private TrafficWindow InspectRaceTraffic(Vector3 forward, Vector3 lateral, float halfWidth,
        float left, float right)
    {
        var window = new TrafficWindow
        {
            Left = float.NegativeInfinity, Right = float.PositiveInfinity, Ahead = 100, Behind = 100,
            SpeedCap = float.PositiveInfinity
        };
        foreach (var car in _entryCarManager.EntryCars)
        {
            if (!TryGetRaceParticipant(car, out var other)
                || Math.Abs(other.Status.Position.Y - Status.Position.Y) >= 3) continue;
            float gap = GetRaceLongitudinalDistance(other, forward);
            if (Math.Abs(gap) >= 100) continue;
            var delta = other.Status.Position - Status.Position;
            float side = GetParticipantRelativeLateral(other, delta, lateral);
            // Until a grid row has merged, its spline cursor can lag the actual body by
            // several metres. Never infer more separation than exists in world space.
            if (Math.Abs(gap) < 30)
                gap = MathF.CopySign(Math.Min(Math.Abs(gap), delta.Length()), gap);
            if (gap >= 0 && gap < window.Ahead)
            {
                window.Ahead = gap;
                window.FrontSpeed = other.Speed;
                window.FrontOffset = side;
            }
            if (gap < 0 && -gap < window.Behind)
            {
                window.Behind = -gap;
                window.RearSpeed = other.Speed;
                window.RearOffset = side;
                window.RearAttacking = other.AiState?._overtakeTargetSessionId == EntryCar.SessionId;
            }

            float required = RaceBotMath.RequiredPassSeparation(halfWidth,
                _racePhysicsWorld!.GetVehicleHalfWidthMeters(car.Model), false)
                + (other.AiState == null ? PlayerSideReserveMeters : 0);
            float length = gap >= 0 ? EntryCar.VehicleLengthPreMeters + car.VehicleLengthPostMeters
                : EntryCar.VehicleLengthPostMeters + car.VehicleLengthPreMeters;
            length = Math.Max(length, _racePhysicsWorld.GetVehicleHalfLengthMeters(EntryCar.Model)
                                      + _racePhysicsWorld.GetVehicleHalfLengthMeters(car.Model));
            float closing = CurrentSpeed - other.Speed;
            float center = PhysicalLateralOffsetMeters + side;
            // Bots have a lane target. Project a human's measured lateral velocity instead.
            float movement = other.AiState is { } bot ? bot._targetLateralOffsetMeters - center
                : Vector3.Dot(other.Status.Velocity, other.Projection?.LateralDirection ?? lateral) * 0.6f;
            float drift = Math.Clamp(movement, -1.6f, 1.6f);
            if (Math.Abs(gap) < length + TrafficBufferMeters + Math.Max(0, gap >= 0 ? closing : -closing) * 1.6f
                && Math.Abs(side) > 0.8f)
            {
                window.Alongside = true;
                float predicted = center + drift;
                // The authored line can move from one edge of the road to the other.
                // Reserve room ahead of the point where it pushes a neighbour back in.
                float reservation = side > 0 ? Math.Min(right, Math.Min(center, predicted))
                    : Math.Max(left, Math.Max(center, predicted));
                float separation = MathF.CopySign(required + 0.35f, side);
                float limit = reservation - separation;
                // A bot's projected merge can demand space beyond the actual road.
                // Keep its body clear, share the remaining room and drop back if behind.
                if (other.AiState != null && limit * side < 0
                    && !HasReliablePredictivePassSurface(limit, PassPreviewSeconds, halfWidth))
                {
                    // A following bot can brake in its lane. Keep the required body
                    // clearance if it draws alongside, without the extra 35 cm of drift.
                    bool following = UsingRacecraft && !IsOvertaking && !_gridLineMergePending
                        && gap > 0 && !other.ExternallyControlled && other.Speed >= 8;
                    limit = LimitMergeReservation(limit, center,
                        following ? MathF.CopySign(required, side) : separation,
                        gap - length, closing, following ? PhysicalLateralOffsetMeters : null);
                    if (gap > 0)
                    {
                        float retreat = Math.Max(0, length + TrafficBufferMeters - gap) / PassPreviewSeconds;
                        window.SpeedCap = Math.Min(window.SpeedCap, Math.Max(0, other.Speed - retreat));
                    }
                }
                if (side > 0)
                    window.Right = Math.Min(window.Right, limit);
                else
                    window.Left = Math.Max(window.Left, limit);
            }
            if (gap <= 0) continue;
            bool laneEnds = side > 0 ? center - left < required : right - center < required;
            // While following, allow for steering lag as a slower bot moves back
            // towards our lane. A reserved line can still be missed under braking.
            float projectedSide = Math.Abs(side + drift);
            // A car beside us may still be holding its lane to avoid contact. Open a
            // gap behind it before its steering target can safely move back across.
            bool closingLane = other.AiState?._mergingFromClosingLane == true;
            bool mergingIntoPath = other.AiState == null
                ? projectedSide < required
                : (closingLane && Math.Abs(center) > halfWidth)
                  || (!IsOvertaking && closing > 0 && side * movement < 0 && projectedSide < required + 0.5f);
            if (!laneEnds && Math.Abs(side) >= required && !mergingIntoPath)
            {
                // Both cars can still be drifting across the grid after their lane targets stop moving.
                if (_gridPathBlend is <= 0 or >= 1 || gap > RaceBotMath.RaceGridMergeFrontClearanceMeters
                    || other.ExternallyControlled || other.Speed < 8
                    || !GridPathsConverge(gap - length, closing, side, required,
                        Vector3.Dot(Status.Velocity - other.Status.Velocity, lateral), EntryCar.AiDeceleration))
                    continue;
            }
            // Do not accelerate through a closing gap, even if another car has the pass reservation.
            bool merging = closingLane || _gridLineMergePending || other.AiState?._gridLineMergePending == true;
            float buffer = other.AiState == null || merging ? RaceBotMath.EmergencyObstacleDistanceMeters : TrafficBufferMeters;
            float space = gap - length - buffer;
            float reactionTime = other.AiState == null ? 0.45f : merging ? MergeReactionSeconds
                : 0.17f - 0.06f * EntryCar.RaceAggression;
            float safeSpeed = MathF.Sqrt(Math.Max(0, other.Speed * other.Speed
                + 2 * EntryCar.AiDeceleration * (space - reactionTime * CurrentSpeed)));
            // A braking queue compresses on a descent. Leave the corner braking
            // margin if the car ahead is itself following within a second.
            const float queueHeadwaySeconds = 1;
            if (other.AiState is { ClosestAiObstacleDistance: > 0 } front
                && closing > 0 && front.TargetSpeed < other.Speed
                && front.ClosestAiObstacleDistance < other.Speed * queueHeadwaySeconds
                && delta.Y < -0.05f * gap)
                safeSpeed = Math.Min(safeSpeed, RaceBotMath.CornerApproachSpeedLimit(other.Speed,
                    space - reactionTime * CurrentSpeed, EntryCar.AiDeceleration));
            window.SpeedCap = Math.Min(window.SpeedCap, Math.Max(0, Math.Min(safeSpeed,
                other.Speed + ClosingLimit(space, other.AiState != null && !merging && other.Speed >= 8))));
        }
        return window;
    }

    private void ObserveRacecraft(Span<float> input, float freeSpeed, float left, float right,
        Vector3 forward, Vector3 lateral, TrafficWindow traffic)
    {
        input.Clear();
        input[0] = CurrentSpeed / 65;
        input[1] = EntryCar.RaceDifficulty;
        input[2] = EntryCar.RaceAggression;
        input[3] = EntryCar.RaceVehicleProfile!.LateralGripG / 2;
        input[4] = PhysicalLateralOffsetMeters / 6;
        input[5] = Vector3.Dot(Status.Velocity, lateral) / Math.Max(1, CurrentSpeed);
        input[6] = freeSpeed / 75;
        input[7] = Math.Clamp((freeSpeed - CurrentSpeed) / 10, -1, 1);

        int pointId = CurrentSplinePointId;
        var layout = _raceLayout!;
        int remaining = _spline.Points.Length;
        float distance = 0;
        for (int i = 0; i < 3; i++)
        {
            float ahead = Math.Min(layout.LengthMeters - 0.1f, Math.Clamp(CurrentSpeed, 10, 100) * (0.5f + i));
            while (distance < ahead)
            {
                ref readonly var current = ref _spline.Points[pointId];
                // At a hillclimb finish the last segment is the last available heading.
                if (layout.IsPointToPoint && current.NextId == layout.Route[^1]) break;
                // A zero-length cycle must not stall obstacle detection. Reject
                // the observation through the normal race-wide failure path.
                if (--remaining < 0 || (uint)current.NextId >= _spline.Points.Length)
                {
                    input[8] = float.NaN;
                    return;
                }
                distance += current.Length;
                pointId = current.NextId;
            }
            ref readonly var point = ref _spline.Points[pointId];
            var direction = (uint)point.NextId < _spline.Points.Length
                ? Vector3.Normalize(_spline.Points[point.NextId].Position - point.Position)
                : new Vector3(float.NaN);
            int start = 8 + 4 * i;
            input[start] = Math.Min(1, 50 / Math.Max(1, point.Radius));
            input[start + 1] = Math.Min(1, point.SideLeft / 10);
            input[start + 2] = Math.Min(1, point.SideRight / 10);
            input[start + 3] = MathF.Atan2(Vector3.Dot(direction, lateral), Vector3.Dot(direction, forward)) / MathF.PI;
        }
        input[20] = traffic.Ahead / 100;
        input[21] = traffic.Ahead == 100 ? 0 : (CurrentSpeed - traffic.FrontSpeed) / 25;
        input[22] = traffic.FrontOffset / 6;
        // Encode actual conflicts, including the larger safety margin around
        // a client, without introducing a player-only feature unseen in training.
        input[23] = Math.Clamp((CurrentSpeed - traffic.SpeedCap) / 10, 0, 1);
        input[24] = traffic.Behind / 100;
        input[25] = traffic.Behind == 100 ? 0 : (traffic.RearSpeed - CurrentSpeed) / 25;
        input[26] = traffic.RearOffset / 6;
        input[27] = Math.Clamp((traffic.RearSpeed - CurrentSpeed) * 2 / Math.Max(1, traffic.Behind - 5), 0, 1);
        input[28] = left / 6;
        input[29] = right / 6;
        input[30] = traffic.Alongside ? 1 : 0;
        input[31] = IsOvertaking ? 1 : traffic.RearAttacking ? -1 : 0;
        input[32 + (int)_lastMove] = 1;
    }
}
