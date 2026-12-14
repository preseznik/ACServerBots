using System;
using System.Collections.Generic;
using AssettoServer.Network.Tcp;
using AssettoServer.Shared.Model;

namespace AssettoServer.Server.Runtime;

internal sealed class RaceActivityLog
{
    internal const int Limit = 100;
    private const string Prefix = "[Race Control] ";
    private readonly Queue<LiveChatLine> _chat = new();
    private readonly Queue<LiveConnectionLine> _connections = new();
    private readonly object _lock = new();
    private long _version;

    public Guid RunId { get; } = Guid.NewGuid();

    public void Connected(ACTcpClient client, EventArgs _) => RecordConnection(client, true);
    public void Disconnected(ACTcpClient client, EventArgs _) => RecordConnection(client, false);

    private void RecordConnection(ACTcpClient client, bool connected) =>
        Append(_connections, new LiveConnectionLine(DateTimeOffset.UtcNow, client.Name ?? "Driver",
            connected, client.SessionId + 1, client.EntryCar.Model));

    public void Chat(string? sender, string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.TrimStart().StartsWith('/')) return;
        bool fromServer = sender == null;
        if (fromServer && message.StartsWith(Prefix, StringComparison.Ordinal))
        {
            sender = "Race Control";
            message = message[Prefix.Length..];
        }
        Append(_chat, new LiveChatLine(DateTimeOffset.UtcNow, sender ?? "Server", message, fromServer));
    }

    public bool TrySend(Guid? runId, string? message, Action<string> broadcast)
    {
        if (runId != RunId || !LiveRaceActivity.CanSend(message)) return false;
        broadcast(Prefix + message!.Trim());
        return true;
    }

    // TCP handlers only enqueue. The server update loop handles disk I/O outside the lock.
    private void Append<T>(Queue<T> entries, T line)
    {
        lock (_lock)
        {
            if (entries.Count == Limit) entries.Dequeue();
            entries.Enqueue(line);
            _version++;
        }
    }

    public LiveRaceActivity? Capture(long publishedVersion)
    {
        lock (_lock)
            return publishedVersion == _version ? null
                : new LiveRaceActivity(RunId, _version, _chat.ToArray(), _connections.ToArray());
    }
}
