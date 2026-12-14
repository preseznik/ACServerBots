namespace AssettoServer.Network.ClientMessages;

[OnlineEvent(Key = "ASRC_HostCommand")]
internal sealed class RaceHostCommandPacket : OnlineEvent<RaceHostCommandPacket>
{
    public const byte Apply = 1, Skip = 2, Restart = 3;

    [OnlineEventField(Name = "revision")] public uint Revision;
    [OnlineEventField(Name = "action")] public byte Action;
    [OnlineEventField(Name = "skill")] public byte Skill;
    [OnlineEventField(Name = "skillVariance")] public byte SkillVariance;
    [OnlineEventField(Name = "aggression")] public byte Aggression;
    [OnlineEventField(Name = "aggressionVariance")] public byte AggressionVariance;
}

[OnlineEvent(Key = "ASRC_HostState")]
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
}
