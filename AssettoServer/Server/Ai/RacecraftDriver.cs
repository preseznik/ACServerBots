using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Shared.Model;
using Serilog;

namespace AssettoServer.Server.Ai;

// The action index is 3 * manoeuvre + brake preview (normal, early, earlier).
internal enum Manoeuvre { Line, Left, Right, AttackLeft, AttackRight, DefendLeft, DefendRight, Yield }

internal interface IRacecraftPolicy
{
    int Decide(ReadOnlySpan<float> observation, int legalActions);
}

internal sealed class RacecraftDriver(IRacecraftPolicy policy)
{
    internal const int Inputs = 40;
    internal const int NormalBraking = 0b001_001_001_001_001_001_001_001;
    internal const int Actions = 24;
    internal const int BrakeOptions = 3;
    private readonly int[] _inferenceMicros = new int[4097];
    private long _inferenceTicks;
    public int Decisions { get; private set; }
    internal int[] ActionCounts { get; } = new int[Actions];
    public int Frames { get; private set; }
    public string? Failure { get; private set; }

    internal static RacecraftDriver? Create(ACServerConfiguration configuration, out string? reason)
    {
        reason = null;
        var settings = configuration.Extra.AiParams.Race;
        if (settings.DriverModel != RaceDriverModel.LearnedRacecraft)
            return null;

        reason = RaceDriverSupport.UnsupportedReason(configuration.CSPTrackOptions.Track,
            configuration.Server.TrackConfig, configuration.EntryList.Cars
                .Where(slot => slot.SpectatorMode == 0).Select(slot => slot.Model),
            settings.UpdateHz, settings.Physics.Fidelity == RacePhysicsFidelity.Balanced);
        if (reason != null)
        {
            Log.Warning("Opponent AI switched to Classic. {Reason}", reason);
            return null;
        }
        try
        {
            var driver = new RacecraftDriver(RacecraftNetwork.LoadEmbedded());
            Log.Information("Opponent AI: Learned Racecraft (Experimental), MX-5 Cup at Magione");
            return driver;
        }
        catch (Exception ex)
        {
            reason = $"Learned Racecraft model failed validation. {ex.Message}";
            Log.Warning(ex, "Opponent AI switched to Classic. {Reason}", reason);
            return null;
        }
    }

    internal static int Choices(Manoeuvre move) => 7 << ((int)move * BrakeOptions);
    internal static bool Allowed(int mask, int action) =>
        (uint)action < Actions && (mask & (1 << action)) != 0;

    public bool TryDecide(ReadOnlySpan<float> observation, int mask, out int action)
    {
        action = 0;
        if (Failure != null) return false;
        try
        {
            var started = Stopwatch.GetTimestamp();
            foreach (var value in observation)
                if (!float.IsFinite(value)) throw new InvalidDataException("Invalid race observation");
            action = policy.Decide(observation, mask);
            if (!Allowed(mask, action)) throw new InvalidDataException("Invalid or masked action");
            _inferenceTicks += Stopwatch.GetTimestamp() - started;
            Decisions++;
            ActionCounts[action]++;
            return true;
        }
        catch (Exception ex)
        {
            Failure = ex.Message;
            Log.Warning(ex, "Opponent AI switched to Classic. Learned Racecraft failed: {Reason}", Failure);
            return false;
        }
    }

    // One timing sample covers all evaluated cars in this 100 ms decision frame.
    public void EndFrame()
    {
        if (_inferenceTicks == 0) return;
        var micros = (int)Math.Min(_inferenceMicros.Length - 1,
            Math.Ceiling(_inferenceTicks * 1_000_000d / Stopwatch.Frequency));
        _inferenceMicros[micros]++;
        _inferenceTicks = 0;
        Frames++;
        if (Frames == 1)
            Log.Information("Learned Racecraft is driving. First tactical decisions: {Decisions}", Decisions);
    }

    public int P99Microseconds()
    {
        var remaining = (int)Math.Ceiling(Frames * 0.99);
        for (int i = 0; i < _inferenceMicros.Length; i++)
            if ((remaining -= _inferenceMicros[i]) <= 0) return i;
        return 0;
    }
}

// Fixed architecture, float32, row-major weights followed by each layer's biases.
// Only the actor is shipped. Training code and arbitrary model loading stay outside the release.
internal sealed class RacecraftNetwork : IRacecraftPolicy
{
    private const int Hidden = 64;
    private readonly float[] _weights;

    public static RacecraftNetwork LoadEmbedded()
    {
        using var stream = typeof(RacecraftNetwork).Assembly.GetManifestResourceStream("racecraft.magione.v2")
            ?? throw new InvalidDataException("Missing MX-5 Cup model");
        return new RacecraftNetwork(stream);
    }

    internal RacecraftNetwork(Stream stream)
    {
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x31435241 || reader.ReadInt32() != RacecraftDriver.Inputs
            || reader.ReadInt32() != Hidden || reader.ReadInt32() != RacecraftDriver.Actions)
            throw new InvalidDataException("Incompatible racecraft model");
        int count = (RacecraftDriver.Inputs + 1) * Hidden + (Hidden + 1) * (Hidden + RacecraftDriver.Actions);
        var bytes = reader.ReadBytes(count * sizeof(float));
        if (bytes.Length != count * sizeof(float) || !SHA256.HashData(bytes).AsSpan().SequenceEqual(reader.ReadBytes(32))
            || stream.ReadByte() != -1)
            throw new InvalidDataException("Corrupt racecraft model");
        _weights = new float[count];
        Buffer.BlockCopy(bytes, 0, _weights, 0, bytes.Length);
        if (!BitConverter.IsLittleEndian || _weights.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("Invalid racecraft weights");
    }

    public int Decide(ReadOnlySpan<float> observation, int legalActions)
    {
        Span<float> logits = stackalloc float[RacecraftDriver.Actions];
        Evaluate(observation, logits);
        int best = -1;
        for (int i = 0; i < logits.Length; i++)
        {
            if (!float.IsFinite(logits[i])) throw new InvalidDataException("Invalid racecraft score");
            if (RacecraftDriver.Allowed(legalActions, i) && (best < 0 || logits[i] > logits[best]))
                best = i;
        }
        return best;
    }

    internal void Evaluate(ReadOnlySpan<float> observation, Span<float> scores)
    {
        if (observation.Length != RacecraftDriver.Inputs || scores.Length != RacecraftDriver.Actions)
            throw new ArgumentException("Invalid model dimensions");
        Span<float> first = stackalloc float[Hidden];
        Span<float> second = stackalloc float[Hidden];
        var offset = Dense(observation, first, 0, true);
        offset = Dense(first, second, offset, true);
        Dense(second, scores, offset, false);
    }

    private int Dense(ReadOnlySpan<float> input, Span<float> output, int offset, bool activate)
    {
        int bias = offset + input.Length * output.Length;
        for (int row = 0; row < output.Length; row++)
        {
            float sum = _weights[bias + row];
            int i = 0;
            for (; i + Vector<float>.Count <= input.Length; i += Vector<float>.Count)
                sum += Vector.Dot(new Vector<float>(input.Slice(i)), new Vector<float>(_weights, offset + i));
            for (; i < input.Length; i++) sum += input[i] * _weights[offset + i];
            output[row] = activate ? MathF.Tanh(sum) : sum;
            offset += input.Length;
        }
        return bias + output.Length;
    }
}
