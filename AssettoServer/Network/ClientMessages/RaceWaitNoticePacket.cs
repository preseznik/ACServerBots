namespace AssettoServer.Network.ClientMessages;

[OnlineEvent(Key = "ASRC_RaceWaitNotice")]
internal sealed class RaceWaitNoticePacket : OnlineEvent<RaceWaitNoticePacket>
{
    [OnlineEventField(Name = "ready")] public byte Ready;
    [OnlineEventField(Name = "required")] public byte Required;
}
