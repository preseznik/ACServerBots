using System;
using System.Linq;

namespace AssettoServer.Shared.Model;

public sealed record LiveChatLine(DateTimeOffset At, string Sender, string Message, bool FromServer = false);
public sealed record LiveConnectionLine(DateTimeOffset At, string Driver, bool Connected, int Slot, string Model);

public enum DownloadState { Sending, Sent, Interrupted, Failed }
public sealed record LiveDownload(int Client, string FileName, long BytesSent, long TotalBytes,
    long? BytesPerSecond, DownloadState State);
public sealed record LiveDownloads(Guid RunId, long Version, LiveDownload[] Transfers);

public sealed record DownloadReceipt(DateTimeOffset FinishedAt, string FileName, DownloadState State,
    long BytesSent, string? ClientKey)
{
    public const string DirectoryVariable = "ASRC_DOWNLOAD_STATS_DIRECTORY";
}

public sealed record LiveRaceActivity(Guid RunId, long Version, LiveChatLine[] Chat, LiveConnectionLine[] Connections)
{
    // AC encodes the UTF-32 character count in one byte. Leave room for the server prefix.
    public const int MaxMessageLength = 200;

    public static bool CanSend(string? text) => !string.IsNullOrWhiteSpace(text)
        && text.Length <= MaxMessageLength && !text.TrimStart().StartsWith('/')
        && !text.Any(char.IsControl);
}
