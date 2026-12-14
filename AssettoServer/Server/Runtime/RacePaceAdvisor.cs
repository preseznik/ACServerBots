using System;
using System.Collections.Generic;
using AssettoServer.Server.Ai;

namespace AssettoServer.Server.Runtime;

// Owned by one session. Lap and contact callbacks can run on different client threads.
internal sealed class RacePaceAdvisor
{
    private sealed class Stint(uint driver)
    {
        public readonly uint Driver = driver;
        public readonly Queue<uint> Laps = new(3);
        public bool Invalid;
    }

    private readonly Dictionary<byte, Stint> _stints = [];

    public void Record(byte slot, uint driver, uint milliseconds, bool clean)
    {
        lock (_stints)
        {
            if (!_stints.TryGetValue(slot, out var stint) || stint.Driver != driver)
            {
                _stints[slot] = new Stint(driver);
                return; // Standing start, out lap or the first partial lap after an intervention.
            }
            if (clean && !stint.Invalid && milliseconds is > 0 and < 999999999)
            {
                if (stint.Laps.Count == 3) stint.Laps.Dequeue();
                stint.Laps.Enqueue(milliseconds);
            }
            stint.Invalid = false;
        }
    }

    public void Invalidate(byte slot)
    {
        lock (_stints)
            if (_stints.TryGetValue(slot, out var stint)) stint.Invalid = true;
    }

    public void Reset(byte slot)
    {
        lock (_stints) _stints.Remove(slot);
    }

    internal uint Pace(byte slot, uint driver)
    {
        lock (_stints)
            return _stints.TryGetValue(slot, out var stint) && stint.Driver == driver && stint.Laps.Count >= 2
                ? Median(stint.Laps.ToArray()) : 0;
    }

    internal static uint Median(uint[] laps)
    {
        if (laps.Length == 0) return 0;
        Array.Sort(laps);
        return (laps[(laps.Length - 1) / 2] + laps[laps.Length / 2]) / 2;
    }

    // Approximate the inverse of PaceFactor. Cornering and traffic make large corrections unreliable.
    internal static byte Suggest(byte current, uint own, uint bots)
    {
        if (own == 0 || bots == 0 || Math.Abs((double)bots / own - 1) < 0.003) return current;
        var target = RaceBotMath.PaceFactor(current / 100f) * bots / own;
        float skill = 100 * (target - RaceBotMath.PaceFactor(0)) / (RaceBotMath.PaceFactor(1) - RaceBotMath.PaceFactor(0));
        return (byte)Math.Clamp(MathF.Round(skill), Math.Max(0, current - 10), Math.Min(100, current + 10));
    }
}
