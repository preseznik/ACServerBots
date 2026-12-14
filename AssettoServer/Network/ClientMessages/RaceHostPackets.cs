namespace AssettoServer.Network.ClientMessages;

[OnlineEvent(Key = "ASRC_RaceHostCommand")]
internal sealed class RaceHostCommandPacket : OnlineEvent<RaceHostCommandPacket>
{
    public const byte Apply = 1, Skip = 2, Restart = 3, Extend = 4, ForceStart = 5, Announce = 6, Reset = 7,
        Tune = 8, ClearTune = 9, Stop = 10, Resume = 11, Recover = 12, Retire = 13,
        Warn = 14, Pit = 15, Kick = 16, Ban = 17;

    [OnlineEventField(Name = "revision")] public uint Revision;
    [OnlineEventField(Name = "action")] public byte Action;
    [OnlineEventField(Name = "skill")] public byte Skill;
    [OnlineEventField(Name = "skillVariance")] public byte SkillVariance;
    [OnlineEventField(Name = "aggression")] public byte Aggression;
    [OnlineEventField(Name = "aggressionVariance")] public byte AggressionVariance;
    [OnlineEventField(Name = "target")] public byte Target;
    [OnlineEventField(Name = "ticket")] public uint Ticket;
    [OnlineEventField(Name = "message", Size = 96)] public string Message = string.Empty;
}

[OnlineEvent(Key = "ASRC_RaceHostState")]
internal sealed class RaceHostStatePacket : OnlineEvent<RaceHostStatePacket>
{
    [OnlineEventField(Name = "revision")] public uint Revision;
    [OnlineEventField(Name = "session")] public byte Session;
    [OnlineEventField(Name = "waiting")] public byte Waiting;
    [OnlineEventField(Name = "bots")] public byte Bots;
    [OnlineEventField(Name = "reply")] public byte Reply;
    [OnlineEventField(Name = "skill")] public byte Skill;
    [OnlineEventField(Name = "skillVariance")] public byte SkillVariance;
    [OnlineEventField(Name = "aggression")] public byte Aggression;
    [OnlineEventField(Name = "aggressionVariance")] public byte AggressionVariance;
    [OnlineEventField(Name = "ownPace")] public uint OwnPace;
    [OnlineEventField(Name = "botPace")] public uint BotPace;
    [OnlineEventField(Name = "sampleBots")] public byte SampleBots;
    [OnlineEventField(Name = "suggested")] public byte Suggested;
    [OnlineEventField(Name = "sameModel")] public byte SameModel;
    [OnlineEventField(Name = "canSkip")] public byte CanSkip;
    [OnlineEventField(Name = "canExtend")] public byte CanExtend;
}

[OnlineEvent(Key = "ASRC_RaceTiming")]
internal sealed class RaceTimingPacket : OnlineEvent<RaceTimingPacket>
{
    public const int Capacity = 16;
    public const byte Bot = 1, Finished = 2, Dnf = 4, Spectator = 8, Loading = 16;
    public const byte Running = 0, Waiting = 1, Countdown = 2, Over = 3, Unlimited = 4;

    [OnlineEventField(Name = "frame")] public uint Frame;
    [OnlineEventField(Name = "offset")] public byte Offset;
    [OnlineEventField(Name = "count")] public byte Count;
    [OnlineEventField(Name = "total")] public byte Total;
    [OnlineEventField(Name = "session")] public byte Session;
    [OnlineEventField(Name = "phase")] public byte Phase;
    [OnlineEventField(Name = "seconds")] public uint Seconds;
    [OnlineEventField(Name = "lapLimit")] public ushort LapLimit;
    [OnlineEventField(Name = "leaderLap")] public ushort LeaderLap;
    [OnlineEventField(Name = "connected")] public byte Connected;
    [OnlineEventField(Name = "ready")] public byte Ready;
    [OnlineEventField(Name = "required")] public byte Required;
    [OnlineEventField(Name = "slots", Size = Capacity)] public byte[] Slots = new byte[Capacity];
    [OnlineEventField(Name = "flags", Size = Capacity)] public byte[] Flags = new byte[Capacity];
    [OnlineEventField(Name = "laps", Size = Capacity)] public ushort[] Laps = new ushort[Capacity];
    [OnlineEventField(Name = "last", Size = Capacity)] public uint[] Last = new uint[Capacity];
    [OnlineEventField(Name = "best", Size = Capacity)] public uint[] Best = new uint[Capacity];
    [OnlineEventField(Name = "elapsed", Size = Capacity)] public uint[] Elapsed = new uint[Capacity];
}

[OnlineEvent(Key = "ASRC_RaceRoster")]
internal sealed class RaceRosterPacket : OnlineEvent<RaceRosterPacket>
{
    public const int Capacity = RaceTimingPacket.Capacity;
    public const byte Protected = 1, Tuned = 2, Stopped = 4, Manual = 8, GridOverride = 16;

    [OnlineEventField(Name = "frame")] public uint Frame;
    [OnlineEventField(Name = "offset")] public byte Offset;
    [OnlineEventField(Name = "count")] public byte Count;
    [OnlineEventField(Name = "tickets", Size = Capacity)] public uint[] Tickets = new uint[Capacity];
    [OnlineEventField(Name = "skill", Size = Capacity)] public byte[] Skill = new byte[Capacity];
    [OnlineEventField(Name = "aggression", Size = Capacity)] public byte[] Aggression = new byte[Capacity];
    [OnlineEventField(Name = "flags", Size = Capacity)] public byte[] Flags = new byte[Capacity];
    [OnlineEventField(Name = "ping", Size = Capacity)] public ushort[] Ping = new ushort[Capacity];
}
