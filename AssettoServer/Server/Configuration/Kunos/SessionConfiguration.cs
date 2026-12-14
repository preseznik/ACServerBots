using AssettoServer.Shared.Model;
using AssettoServer.Utils;
using JetBrains.Annotations;

namespace AssettoServer.Server.Configuration.Kunos;

[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
public class SessionConfiguration : Session
{
    [IniField("NAME")] public override string? Name { get; set; } = "Default";
    [IniField("TIME")] public override int Time { get; set; } = 60;
    [IniField("LAPS")] public override int Laps { get; set; }
    [IniField("WAIT_TIME")] public uint WaitTime { get; set; }
    [IniField("IS_OPEN")] public IsOpenMode IsOpen { get; set; } = IsOpenMode.Open;
    [IniField("INFINITE")] public bool Infinite { get; set; }
    public bool IsTimedRace => Time > 0 && Laps == 0;

    internal bool CanExtend(bool hillclimb) => !Infinite && !(hillclimb && Type == SessionType.Race)
        && (Type == SessionType.Race && Laps is > 0 and < ushort.MaxValue
            || Laps == 0 && Time is > 0 and <= 1435);

    // The schedule is shared with restarts and subsequent events. Extend only the active copy.
    internal SessionConfiguration? Extended(bool hillclimb)
    {
        if (!CanExtend(hillclimb)) return null;
        var copy = (SessionConfiguration)MemberwiseClone();
        if (Laps > 0) copy.Laps++;
        else copy.Time += 5;
        return copy;
    }
}

public enum IsOpenMode : ushort
{
    Closed = 0,
    Open = 1,
    CloseAtStart = 2
}
