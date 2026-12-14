using System.Globalization;
using System.Text.Json;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Runtime;

public sealed class DownloadTotals(string fileName)
{
    private readonly HashSet<string> _clients = new(StringComparer.Ordinal);

    public string FileName { get; } = fileName;
    public int Requests => Sent + Interrupted + Failed;
    public int Sent { get; private set; }
    public int Interrupted { get; private set; }
    public int Failed { get; private set; }
    public int Clients => _clients.Count;
    public long BytesSent { get; private set; }
    public string DataSent => BytesSent switch
    {
        >= 1_000_000_000 => $"{BytesSent / 1e9:0.00} GB",
        >= 1_000_000 => $"{BytesSent / 1e6:0.00} MB",
        >= 1_000 => $"{BytesSent / 1e3:0.0} KB",
        _ => $"{BytesSent:N0} B"
    };
    public DateTimeOffset LastTransfer { get; private set; }

    internal void Add(DownloadReceipt receipt)
    {
        switch (receipt.State)
        {
            case DownloadState.Sent: Sent++; break;
            case DownloadState.Interrupted: Interrupted++; break;
            case DownloadState.Failed: Failed++; break;
        }
        if (!string.IsNullOrEmpty(receipt.ClientKey)) _clients.Add(receipt.ClientKey);
        BytesSent += receipt.BytesSent;
        if (receipt.FinishedAt > LastTransfer) LastTransfer = receipt.FinishedAt.ToLocalTime();
    }
}

public sealed record DownloadStatistics(DownloadTotals Total, DownloadTotals[] Files, int Skipped)
{
    public static DownloadStatistics Read(string directory, DateTimeOffset? since = null)
    {
        var total = new DownloadTotals("All files");
        var files = new Dictionary<string, DownloadTotals>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0;
        if (!Directory.Exists(directory)) return new(total, [], 0);

        string? firstMonth = since?.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        foreach (var path in Directory.EnumerateFiles(directory, "????-??.jsonl"))
        {
            if (string.CompareOrdinal(Path.GetFileNameWithoutExtension(path), firstMonth) < 0) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                DownloadReceipt? receipt;
                try { receipt = JsonSerializer.Deserialize<DownloadReceipt>(line); }
                catch (JsonException) { receipt = null; }

                // A concurrent write or an interrupted process can leave an incomplete line.
                if (receipt == null || string.IsNullOrWhiteSpace(receipt.FileName) || receipt.FinishedAt == default
                    || receipt.BytesSent < 0 || receipt.State is not (DownloadState.Sent or DownloadState.Interrupted or DownloadState.Failed))
                {
                    skipped++;
                    continue;
                }
                if (receipt.FinishedAt < since) continue;
                if (!files.TryGetValue(receipt.FileName, out var file))
                    files.Add(receipt.FileName, file = new DownloadTotals(receipt.FileName));
                file.Add(receipt);
                total.Add(receipt);
            }
        }
        return new(total, files.Values.OrderByDescending(f => f.BytesSent).ThenBy(f => f.FileName).ToArray(), skipped);
    }
}
