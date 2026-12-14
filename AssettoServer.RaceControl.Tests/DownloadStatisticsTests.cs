using System.Text.Json;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.Shared.Model;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class DownloadStatisticsTests
{
    [Test]
    public void TotalsDeduplicateClientsAcrossFilesAndCountRetriesAndPartialBytes()
    {
        using var fixture = new TestContentFactory();
        var paths = new RaceControlPaths(fixture.DataRoot);
        string directory = paths.DownloadStatsDirectory;
        Assert.That(DownloadStatistics.Read(directory).Files, Is.Empty);
        Directory.CreateDirectory(directory);
        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        void Write(DateTimeOffset at, string file, DownloadState state, long bytes, string client)
        {
            var row = new DownloadReceipt(at, file, state, bytes, client);
            File.AppendAllText(Path.Combine(directory, $"{at:yyyy-MM}.jsonl"), JsonSerializer.Serialize(row) + "\n");
        }

        Write(start.AddMinutes(-1), "track.zip", DownloadState.Sent, 3_000_000_000, "a");
        Write(start, "car.zip", DownloadState.Interrupted, 400, "a");
        Write(start.AddMinutes(1), "car.zip", DownloadState.Sent, 1000, "a");
        Write(start.AddMinutes(2), "CAR.zip", DownloadState.Failed, 50, "b");
        Write(start.AddMinutes(3), "track.zip", DownloadState.Sent, 3_000_000_000, "a");
        File.AppendAllText(Path.Combine(directory, "2026-12.jsonl"), "{");

        var report = DownloadStatistics.Read(directory);
        Assert.That(report.Skipped, Is.EqualTo(1));
        Assert.That(report.Total.Clients, Is.EqualTo(2));
        Assert.That(report.Total.Requests, Is.EqualTo(5));
        Assert.That(report.Total.Sent, Is.EqualTo(3));
        Assert.That(report.Total.BytesSent, Is.EqualTo(6_000_001_450));
        Assert.That(report.Files, Has.Length.EqualTo(2));
        Assert.That(report.Files[0].FileName, Is.EqualTo("track.zip"));
        Assert.That(report.Files[0].Clients, Is.EqualTo(1));
        Assert.That(report.Files[1].Interrupted, Is.EqualTo(1));
        Assert.That(report.Files[1].Failed, Is.EqualTo(1));
        Assert.That(report.Files[1].BytesSent, Is.EqualTo(1450));
        Assert.That(report.Files[1].LastTransfer, Is.EqualTo(start.AddMinutes(2)));
        Assert.That(DownloadStatistics.Read(directory, start).Total.Requests, Is.EqualTo(4));
        Assert.That(DownloadStatistics.Read(directory, start.AddMinutes(3)).Total.Clients, Is.EqualTo(1));
        Assert.That(DownloadStatistics.Read(directory, start.AddDays(1)).Files, Is.Empty);
    }
}
