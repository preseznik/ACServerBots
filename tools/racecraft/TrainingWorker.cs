// Compiled only with -p:RacecraftTraining=true. No sockets or plugins. One stepped
// episode per reset on a private pair of inherited stdin/stdout pipes.
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.RaceSimulation;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;

namespace AssettoServer.Server.Ai.Physics
{
    public sealed partial class RaceBotPhysicsWorld
    {
        // A flying start has no time to settle from the authored spline height.
        // At Imola the resulting 30 cm drop can trigger recovery on the rebound.
        internal RaceGridPose AlignRollingStart(RaceGridPose pose)
        {
            if (!TryGetTrackSurface(pose.Position, out float height, out _, requirePhysicalHit: true)
                || Math.Abs(height - pose.Position.Y) > MaximumAtlasRayHeightErrorMeters)
                return pose;
            return pose with { Position = pose.Position with { Y = height } };
        }

        internal void Launch(byte id, Vector3 velocity)
        {
            var body = _simulation.Bodies[_bodies[id].Handle];
            body.Velocity.Linear = velocity;
            body.Awake = true;
        }

        // A previous episode's final contact cannot be a new episode's pass trigger.
        internal void ClearContactHistory()
        {
            _stepIndex += RaceBotMath.RecentVehicleContactStepWindow + 1;
            _contactMetrics.BeginStep(_stepIndex);
        }
    }
}

namespace AssettoServer.Server.Ai
{
    public partial class AiState
    {
        internal void RollingStart(int point, float offset, float speed)
        {
            var pose = CreateSplinePose(point);
            Vector3 forward = Vector3.Transform(Vector3.UnitZ, pose.Orientation);
            Vector3 right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
            ref readonly var p = ref _spline.Points[point];
            offset = RaceBotMath.ClampLaneOffset(offset, p.SideLeft, p.SideRight,
                _racePhysicsWorld!.GetVehicleHalfWidthMeters(EntryCar.Model), 0.6f);
            pose = pose with { Position = pose.Position + right * offset };
            Teleport(point, _racePhysicsWorld.AlignRollingStart(pose));
            _gridLineMergePending = _gridLineMergeBlocked = false;
            _gridPathBlendStarted = true;
            _gridPathBlend = 1;
            CurrentSpeed = speed;
            Status.Velocity = speed * forward;
            _racePhysicsWorld.Launch(EntryCar.SessionId, Status.Velocity);
        }

        internal void SetScenarioSeed(int seed)
        {
            _racePersonalitySeed = seed;
            RefreshRacePace();
        }
    }

    public partial class AiBehavior
    {
        private sealed record Scenario(int Steps, int Ego, int Seed, bool Grid, float Origin,
            float[] Gaps, float[] Offsets, float[] Speeds, float[] Skills, float[] Aggression,
            string Driver, string Opponent, string? Model, string? Rival, int? Stopped = null);

        private sealed class Scripted : IRacecraftPolicy
        {
            public int Decide(ReadOnlySpan<float> input, int legalActions)
            {
                foreach (var move in new[] { Manoeuvre.AttackLeft, Manoeuvre.AttackRight,
                             Manoeuvre.DefendLeft, Manoeuvre.DefendRight })
                {
                    if ((legalActions & RacecraftDriver.Choices(move)) != 0)
                        return (int)move * RacecraftDriver.BrakeOptions;
                }
                return 0;
            }
        }

        private sealed class TrainingPipe : IRacecraftPolicy
        {
            private readonly Stream _out = Console.OpenStandardOutput();
            private readonly BinaryReader _in = new(Console.OpenStandardInput());
            private const int Reset = 254, Quit = 255;
            private int _command = Reset;
            public bool Sent;
            public bool Interrupted => _command >= Reset;
            public readonly float[] Frame = new float[RacecraftDriver.Inputs + 18];

            public Scenario? Next()
            {
                if (_command == Quit) return null;
                if (_command != Reset) throw new InvalidDataException("Expected reset");
                var scenario = JsonSerializer.Deserialize<Scenario>(_in.ReadBytes(_in.ReadUInt16()))
                    ?? throw new InvalidDataException("Missing episode");
                _command = 0;
                return scenario;
            }

            public int Decide(ReadOnlySpan<float> input, int legalActions)
            {
                input.CopyTo(Frame);
                return Exchange(legalActions);
            }

            public int Exchange(int mask)
            {
                Sent = true;
                Frame[RacecraftDriver.Inputs] = mask;
                _out.Write(MemoryMarshal.AsBytes(Frame.AsSpan()));
                _out.Flush();
                _command = _in.ReadByte();
                if (Interrupted) return 0;
                if (!RacecraftDriver.Allowed(mask, _command))
                    throw new InvalidDataException($"Invalid training action {_command} for mask {mask}");
                return _command;
            }
        }

        private const int MaximumTrainingParticipants = 8;

        internal void RunTraining(ManualServerClock clock, CancellationToken token)
        {
            var grid = _configuration.EntryList.Cars;
            if (_runtimeOptions is not { IsRaceSimulation: true } || _raceLayout == null
                || _racePhysicsWorld == null || _configuration.Extra.AiParams.Race.UpdateHz != 60
                || _raceLayout.IsPointToPoint || grid.Count is < 1 or > MaximumTrainingParticipants
                || _configuration.Extra.AiParams.Race.Physics.Fidelity != RacePhysicsFidelity.Balanced
                || grid.Any(c => c.Model != grid[0].Model || c.AiMode != AiMode.Fixed || c.SpectatorMode != 0))
                throw new InvalidOperationException("Training needs a closed circuit, one car model, up to eight fixed bots and Balanced physics at 60 Hz");
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            var pipe = new TrainingPipe();
            try
            {
                while (!token.IsCancellationRequested && pipe.Next() is { } scenario)
                    RunEpisode(clock, pipe, scenario, token);
            }
            catch (EndOfStreamException) { }
            catch (IOException) when (token.IsCancellationRequested) { }
        }

        private void RunEpisode(ManualServerClock clock, TrainingPipe pipe, Scenario s, CancellationToken token)
        {
            int count = s.Skills.Length;
            if (count < 1 || count > Math.Min(_entryCarManager.EntryCars.Length, MaximumTrainingParticipants)
                || (uint)s.Ego >= count || s.Steps is < 1 or > 10000
                || s.Aggression.Length != count || s.Opponent == "external"
                || (!s.Grid && (s.Gaps.Length < count || s.Offsets.Length < count || s.Speeds.Length < count)))
                throw new InvalidDataException("Invalid racecraft episode bounds");
            RacecraftDriver? NewDriver(string name, string? file)
            {
                if (name == "classic") return null;
                if (name == "script") return new RacecraftDriver(new Scripted());
                if (name == "external") return new RacecraftDriver(pipe);
                if (name == "embedded") return new RacecraftDriver(RacecraftNetwork.LoadEmbedded());
                if (name != "model" || file == null) throw new InvalidDataException("Unknown policy");
                using var stream = File.OpenRead(file);
                return new RacecraftDriver(new RacecraftNetwork(stream));
            }

            var driver = NewDriver(s.Driver, s.Model);
            var opponent = NewDriver(s.Opponent, s.Rival);
            var rng = new Random(s.Seed);
            // Training resets are independent events. Previous lap times must not seed the next grid.
            _sessionManager.CurrentSession.Results = null;
            if (!_sessionManager.RestartSession())
                throw new InvalidOperationException("Session cannot reset");
            clock.Advance(TimeSpan.FromSeconds(30));
            _sessionManager.CurrentSession.StartTimeMilliseconds = clock.ElapsedMilliseconds - (s.Grid ? 0 : 10000);
            _racePhysicsWorld!.ClearContactHistory();
            var states = new AiState[count];
            var layout = _raceLayout!;
            for (int i = 0; i < _entryCarManager.EntryCars.Length; i++)
            {
                var car = _entryCarManager.EntryCars[i];
                if (i >= count)
                {
                    car.DespawnAiStates();
                    continue;
                }
                car.ConfigureRacecraft(default, (s.Skills[i], s.Aggression[i]));
                var state = car.GetClosestAiState(default).AiState
                    ?? throw new InvalidOperationException("Missing race bot");
                if (!s.Grid)
                {
                    float distance = (s.Origin + s.Gaps[i] + layout.LengthMeters) % layout.LengthMeters;
                    int point = layout.Route[0];
                    foreach (int candidate in layout.Route)
                    {
                        if (layout.DistanceFromStart(candidate, 0, _spline.Points) > distance) break;
                        point = candidate;
                    }
                    state.RollingStart(point, s.Offsets[i], s.Speeds[i]);
                }
                state.SetScenarioSeed(rng.Next());
                state.Driver = i == s.Ego ? driver : opponent;
                states[i] = state;
            }
            var ego = states[s.Ego];
            if (s.Stopped is { } stopped && (!s.Grid || (uint)stopped >= count || stopped == s.Ego
                || !states[stopped].EntryCar.TrySetRaceControlMode(RaceControlBotControlMode.Stopped)))
                throw new InvalidDataException("Cannot hold this grid slot");
            var metrics = new RacecraftMetrics();
            var score = metrics.For((byte)s.Ego);
            int steps = 0;
            int peaks = 0;
            float peakOffRoad = 0;
            metrics.Update(clock.ElapsedMilliseconds, states, _racePhysicsWorld);
            while (!token.IsCancellationRequested)
            {
                bool done = steps == s.Steps || states.Any(state => state.Repositions != 0)
                    || (s.Grid && _sessionManager.CurrentSession.Results![ego.EntryCar.SessionId].HasCompletedLastLap);
                if (s.Driver == "external" || done)
                {
                    var f = pipe.Frame;
                    f.AsSpan().Clear();
                    int n = RacecraftDriver.Inputs + 1;
                    f[n++] = done ? 1 : 0;
                    f[n++] = steps;
                    f[n++] = (float)score.Meters;
                    f[n++] = score.Contacts;
                    f[n++] = score.CleanPasses;
                    f[n++] = score.LegalDefences;
                    f[n++] = score.Squeezes;
                    f[n++] = states.Sum(state => state.Repositions);
                    f[n++] = ego.CurrentSpeed;
                    f[n++] = ego.SteeringAngleRadians;
                    f[n++] = peakOffRoad;
                    f[n++] = score.Attacks;
                    f[n++] = score.Challenges;
                    f[n++] = metrics.Incidents;
                    f[n++] = ego.PassCommitCount;
                    f[n++] = count > 1 ? layout.SignedDistanceAhead((float)ego.RaceLapProgress! * layout.LengthMeters,
                        (float)states[s.Ego == 0 ? 1 : 0].RaceLapProgress! * layout.LengthMeters) : 0;
                    f[n] = peaks;
                    if (done)
                    {
                        pipe.Exchange(1);
                        break;
                    }
                }
                pipe.Sent = false;
                for (int i = 0; i < states.Length; i++)
                    states[i].DetectObstacles();
                if (driver?.Failure != null || opponent?.Failure != null)
                    throw new InvalidOperationException(driver?.Failure ?? opponent?.Failure);
                if (s.Driver == "external" && !pipe.Sent) pipe.Exchange(1);
                if (pipe.Interrupted) break;
                peakOffRoad = 0;
                for (int tick = 0; tick < 6; tick++)
                {
                    clock.AdvanceFixedStep(60);
                    foreach (var state in states) state.PrepareRacePhysics(1f / 60);
                    _racePhysicsWorld.Step(1f / 60);
                    foreach (var state in states) state.CompleteRacePhysics(1f / 60);
                    metrics.Update(clock.ElapsedMilliseconds, states, _racePhysicsWorld);
                    if (_racePhysicsWorld.TryGetBotTelemetry((byte)s.Ego, out var telemetry))
                        peakOffRoad = Math.Max(peakOffRoad, telemetry.CourseBoundaryErrorMeters);
                }
                if (peakOffRoad > 1) peaks++;
                steps++;
            }
        }
    }
}
