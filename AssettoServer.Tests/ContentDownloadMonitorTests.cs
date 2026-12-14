using System.Net;
using System.Text.Json;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;

namespace AssettoServer.Tests;

public sealed class ContentDownloadMonitorTests
{
    [Test]
    public async Task HistorySurvivesRestartAndCountsEveryTransferWithoutSavingAddresses()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var monitor = new ContentDownloadMonitor(directory.FullName);
            var client = IPAddress.Parse("192.0.2.15");
            for (int i = 0; i <= ContentDownloadMonitor.RecentLimit; i++)
                await monitor.SendAsync(client, "track.zip", new MemoryStream([1, 2]), Stream.Null, default);
            var restarted = new ContentDownloadMonitor(directory.FullName);
            await restarted.SendAsync(client.MapToIPv6(), "car.zip", new MemoryStream([3]), Stream.Null, default);
            await restarted.SendAsync(IPAddress.Loopback, "car.zip", new MemoryStream([4]), Stream.Null,
                new CancellationToken(canceled: true));

            var lines = directory.EnumerateFiles("*.jsonl").OrderBy(f => f.Name)
                .SelectMany(f => File.ReadLines(f.FullName)).ToArray();
            Assert.That(lines, Has.Length.EqualTo(ContentDownloadMonitor.RecentLimit + 3));
            Assert.That(string.Join("", lines), Does.Not.Contain("192.0.2.15").And.Not.Contain("127.0.0.1"));
            var receipts = lines.Select(line => JsonSerializer.Deserialize<DownloadReceipt>(line)!).ToArray();
            Assert.That(receipts[0].ClientKey, Is.Not.Null.And.Not.Empty);
            Assert.That(receipts[^2].ClientKey, Is.EqualTo(receipts[0].ClientKey));
            Assert.That(receipts[^1].ClientKey, Is.Not.EqualTo(receipts[0].ClientKey));
            Assert.That(receipts[^1].State, Is.EqualTo(DownloadState.Interrupted));
            Assert.That(receipts[^1].BytesSent, Is.Zero);
        }
        finally { directory.Delete(true); }
    }

    [Test]
    public async Task UnavailableStatisticsStorageDoesNotBreakTheDownload()
    {
        string blocked = Path.GetTempFileName();
        try
        {
            var monitor = new ContentDownloadMonitor(blocked);
            using var target = new MemoryStream();
            await monitor.SendAsync(IPAddress.Loopback, "track.zip", new MemoryStream([1, 2]), target, default);
            Assert.That(target.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(monitor.Capture(Guid.NewGuid(), null, 0)!.Transfers[0].State, Is.EqualTo(DownloadState.Sent));
        }
        finally { File.Delete(blocked); }
    }

    [Test]
    public async Task CountsWrittenBytesAndKeepsConcurrentRequestsSeparate()
    {
        var monitor = new ContentDownloadMonitor();
        var run = Guid.NewGuid();
        var address = IPAddress.Parse("192.0.2.15");
        using var output = new PausedOutput();
        using var stop = new CancellationTokenSource();
        var sending = monitor.SendAsync(address, "track.zip", new MemoryStream(new byte[200000]), output, stop.Token);
        await output.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await monitor.SendAsync(address.MapToIPv6(), "car.zip", new MemoryStream([1, 2]), Stream.Null, default);
            await monitor.SendAsync(IPAddress.Loopback, "car.zip", new MemoryStream([1, 2]), Stream.Null, default);
            long now = Environment.TickCount64;
            var snapshot = monitor.Capture(run, null, now)!;
            var rows = snapshot.Transfers;
            Assert.That(rows, Has.Length.EqualTo(3));
            Assert.That(rows[0].State, Is.EqualTo(DownloadState.Sending));
            Assert.That(rows[0].BytesSent, Is.EqualTo(output.Length).And.InRange(1L, 199999L));
            Assert.That(rows[0].BytesPerSecond, Is.Null);
            Assert.That(rows[0].Client, Is.EqualTo(rows[2].Client).And.Not.EqualTo(rows[1].Client));
            Assert.That(rows[2].State, Is.EqualTo(DownloadState.Sent));
            Assert.That(JsonSerializer.Serialize(snapshot), Does.Not.Contain("192.0.2.15"));
            Assert.That(monitor.Capture(run, snapshot.Version, now + 100), Is.Null);
            var paused = monitor.Capture(run, snapshot.Version, now + 1000)!;
            Assert.That(paused.Transfers[0].BytesPerSecond, Is.Zero);
            stop.Cancel();
            await sending;
            var final = monitor.Capture(run, paused.Version, now + 1500)!;
            Assert.That(final.Transfers[0].State, Is.EqualTo(DownloadState.Interrupted));
            Assert.That(final.Transfers[0].BytesSent, Is.EqualTo(output.Length));
            Assert.That(monitor.Capture(run, final.Version, now + 2000), Is.Null);
        }
        finally
        {
            stop.Cancel();
            await sending;
        }
    }

    [Test]
    public async Task ShortTransfersAreRetainedBetweenPollsAndFailedWritesAreNotCounted()
    {
        var monitor = new ContentDownloadMonitor();
        var run = Guid.NewGuid();
        long now = Environment.TickCount64;
        var empty = monitor.Capture(run, null, now)!;
        Assert.That(empty.Transfers, Is.Empty);
        for (int i = 0; i < ContentDownloadMonitor.RecentLimit; i++)
            await monitor.SendAsync(IPAddress.Loopback, $"{i}.zip", new MemoryStream([1]), Stream.Null, default);
        Assert.ThrowsAsync<NotSupportedException>(() => monitor.SendAsync(IPAddress.Loopback, "failed.zip",
            new MemoryStream([1]), new MemoryStream([], writable: false), default));
        var final = monitor.Capture(run, empty.Version, now + 500)!;
        Assert.That(final.Transfers, Has.Length.EqualTo(ContentDownloadMonitor.RecentLimit));
        Assert.That(final.Transfers[0].State, Is.EqualTo(DownloadState.Failed));
        Assert.That(final.Transfers[0].BytesSent, Is.Zero);
        Assert.That(final.Transfers[1].BytesSent, Is.EqualTo(1));
        Assert.That(final.Transfers.Select(t => t.FileName), Does.Not.Contain("0.zip"));
        Assert.That(monitor.Capture(run, empty.Version, now + 1000)!.Version, Is.EqualTo(final.Version));
    }

    private sealed class PausedOutput : MemoryStream
    {
        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Length == 0) await base.WriteAsync(buffer, cancellationToken);
            else
            {
                Blocked.SetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        }
    }
}
