using System;
using System.Collections.Generic;
using System.Linq;
using AssettoServer.Server.Ai;
using AssettoServer.Server.Ai.Physics;

namespace AssettoServer.Server.RaceSimulation;

// Judge actual car movement independently of either controller's pass reservations.
// Contact manifolds are cumulative and may be reported several times per physics step.
internal sealed class RacecraftMetrics(Action<RacecraftMetrics.Car, RacecraftMetrics.Car, float>? onContact = null)
{
    internal sealed class Score
    {
        public int Attacks { get; set; }
        public int CleanPasses { get; set; }
        public int Challenges { get; set; }
        public int LegalDefences { get; set; }
        public int Contacts { get; set; }
        public int Squeezes { get; set; }
        public int FieldRecoveries { get; set; }
        public double Meters { get; set; }
        internal float LapOffset;
    }

    private readonly Dictionary<byte, Score> _scores = [];
    private readonly Dictionary<(byte, byte), Battle> _pairs = [];
    private readonly Dictionary<byte, Car> _previous = [];
    private readonly HashSet<byte> _dirty = [];
    private readonly List<Car> _field = [];
    public int Incidents { get; private set; }

    internal readonly record struct Car(byte Id, float Progress, float Offset, float Speed,
        int Repositions, bool OffRoad = false);

    public Score For(byte id)
    {
        if (!_scores.TryGetValue(id, out var score)) _scores[id] = score = new Score();
        return score;
    }

    public object Summary() => new
    {
        incidents = Incidents,
        incidentsPer100Km = Incidents * 100000d / Math.Max(1, _scores.Values.Sum(score => score.Meters)),
        attacks = _scores.Values.Sum(score => score.Attacks),
        cleanPasses = _scores.Values.Sum(score => score.CleanPasses),
        challenges = _scores.Values.Sum(score => score.Challenges),
        legalDefences = _scores.Values.Sum(score => score.LegalDefences),
        squeezes = _scores.Values.Sum(score => score.Squeezes),
        fieldRecoveries = _scores.Values.Sum(score => score.FieldRecoveries),
        drivers = _scores
    };

    internal void Update(long now, IReadOnlyList<AiState> states, RaceBotPhysicsWorld physics)
    {
        if (states.Count == 0) return;
        _field.Clear();
        foreach (var state in states)
        {
            if (!state.Initialized || state.RaceLapProgress is not { } lapProgress) continue;
            var id = state.EntryCar.SessionId;
            For(id).FieldRecoveries = state.FieldRecoveries;
            bool offRoad = physics.TryGetBotTelemetry(id, out var t) && t.CourseBoundaryErrorMeters > 1;
            _field.Add(new Car(id, (float)(lapProgress * state.TrackLength), state.PhysicalLateralOffsetMeters,
                state.CurrentSpeed, state.Repositions, offRoad));
        }
        Observe(now, states[0].TrackLength, _field, physics.GetTouchingCount);
    }

    internal void Observe(long now, float length, IReadOnlyList<Car> field, Func<byte, byte, long> contacts)
    {
        _dirty.Clear();
        foreach (var car in field)
        {
            var score = For(car.Id);
            if (_previous.TryGetValue(car.Id, out var old))
            {
                float delta = car.Progress - old.Progress;
                float distance = Wrapped(delta, length);
                score.LapOffset += distance - delta;
                if (old.Repositions != car.Repositions || Math.Abs(distance) > 12)
                    _dirty.Add(car.Id);
                else score.Meters += Math.Max(0, distance);
            }
            else
            {
                // The grid may straddle the timing line. Unwrap once relative to
                // the front row, then track each crossing so lapping earns no pass.
                float delta = car.Progress - field[0].Progress;
                score.LapOffset = Wrapped(delta, length) - delta;
            }
            if (car.OffRoad) _dirty.Add(car.Id);
            _previous[car.Id] = car;
        }

        for (int i = 0; i < field.Count; i++)
        for (int j = i + 1; j < field.Count; j++)
        {
            var a = field[i];
            var b = field[j];
            if (!_pairs.TryGetValue((a.Id, b.Id), out var battle))
                _pairs[(a.Id, b.Id)] = battle = new Battle(contacts(a.Id, b.Id));
            long count = contacts(a.Id, b.Id);
            if (count > battle.Manifolds)
            {
                if (now - battle.LastContact > 500)
                {
                    Incidents++;
                    For(a.Id).Contacts++;
                    For(b.Id).Contacts++;
                    onContact?.Invoke(a, b, Wrapped(b.Progress - a.Progress, length));
                }
                battle.LastContact = now;
                _dirty.Add(a.Id);
                _dirty.Add(b.Id);
            }
            battle.Manifolds = count;
        }
        for (int i = 0; i < field.Count; i++)
        for (int j = i + 1; j < field.Count; j++)
        {
            var a = field[i];
            var b = field[j];
            float raceGap = b.Progress - a.Progress + (For(b.Id).LapOffset - For(a.Id).LapOffset);
            _pairs[(a.Id, b.Id)].Observe(now, a, b, raceGap,
                _dirty.Contains(a.Id) || _dirty.Contains(b.Id), this);
        }
    }

    private static float Wrapped(float delta, float length) => delta > length / 2 ? delta - length
        : delta < -length / 2 ? delta + length : delta;

    private sealed class Battle(long manifolds)
    {
        private const float ClosingSpeedMetersPerSecond = 0.5f;
        public long Manifolds = manifolds;
        public long LastContact = -1000;
        private long _defenceAt = -1;
        private long _clearSince = -1;
        private long _ignoreUntil;
        private bool _aAttacking;
        private bool _clean;
        private bool _crossed;
        private bool _challenged;
        private float _previousGap;
        private float _previousLeadOffset;
        private bool _squeezed;

        internal void Observe(long now, Car a, Car b, float gap, bool dirty, RacecraftMetrics result)
        {
            if (dirty) _ignoreUntil = now + 2000;
            if (_defenceAt < 0)
            {
                if (now < _ignoreUntil || Math.Abs(gap) is < 2 or > 25
                    || Math.Min(a.Speed, b.Speed) < 5) return;
                _aAttacking = gap > 0;
                var trailing = _aAttacking ? a : b;
                var ahead = _aAttacking ? b : a;
                if (Math.Abs(gap) > 14 && trailing.Speed < ahead.Speed + ClosingSpeedMetersPerSecond) return;
                _defenceAt = now + 12000;
                _previousGap = Math.Abs(gap);
                _previousLeadOffset = ahead.Offset;
                _clearSince = -1;
                _challenged = _crossed = _squeezed = false;
                _clean = true;
                result.For(trailing.Id).Attacks++;
            }

            var attacker = _aAttacking ? a : b;
            var leader = _aAttacking ? b : a;
            float remaining = _aAttacking ? gap : -gap;
            float space = Math.Abs(a.Offset - b.Offset);
            if (dirty || Math.Abs(remaining - _previousGap) > 12) _clean = false;
            if (!_challenged && remaining <= 13)
            {
                result.For(leader.Id).Challenges++;
                _challenged = true;
            }
            if (Math.Abs(remaining) < 4.5f && space < RaceBotMath.MinimumPassingSeparationMeters)
            {
                _clean = false;
                if (!_squeezed && (leader.Offset - _previousLeadOffset) * (attacker.Offset - leader.Offset) > 0.01f)
                {
                    result.For(leader.Id).Squeezes++;
                    _squeezed = true;
                }
            }
            if (_previousGap > 0 && remaining <= 0) _crossed = true;
            if (_crossed && remaining <= -RaceBotMath.PassCompletionClearanceMeters)
            {
                if (_clearSince < 0) _clearSince = now;
                if (now - _clearSince >= 1000)
                {
                    if (_clean) result.For(attacker.Id).CleanPasses++;
                    Finish(now);
                    return;
                }
            }
            else _clearSince = -1;

            // A timed hold starts a three-second pause in scoring. The leader
            // must have a car length in hand for a second and no closing attacker.
            if (_previousGap <= 5 && remaining > 5) _defenceAt = Math.Max(_defenceAt, now + 1000);
            if (remaining > 40 || (remaining > 5 && now >= _defenceAt
                                   && attacker.Speed < leader.Speed + ClosingSpeedMetersPerSecond))
            {
                if (_challenged && _clean && !_crossed) result.For(leader.Id).LegalDefences++;
                Finish(now);
            }
            _previousGap = remaining;
            _previousLeadOffset = leader.Offset;
        }

        private void Finish(long now)
        {
            _defenceAt = -1;
            _ignoreUntil = now + 3000;
        }
    }
}
