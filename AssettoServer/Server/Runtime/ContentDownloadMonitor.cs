using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Shared.Model;

namespace AssettoServer.Server.Runtime;

public sealed class ContentDownloadMonitor
{
    internal const int RecentLimit = 8;
    private readonly List<Transfer> _active = new();
    private readonly List<Transfer> _recent = new();
    private int _nextClient;
    private long _version;
    private long _nextCapture;
    private readonly DownloadHistoryWriter? _history;

    internal ContentDownloadMonitor(string? statsDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(statsDirectory)) _history = new DownloadHistoryWriter(statsDirectory);
    }

    private sealed class Transfer(IPAddress? address, int client, string fileName, long length)
    {
        public IPAddress? Address { get; } = address;
        public int Client { get; } = client;
        public long Sent;
        public DownloadState State = DownloadState.Sending;
        private long? _sampleAt;
        private long _sampleBytes;
        private long? _rate;

        public LiveDownload Snapshot(long now)
        {
            long sent = Interlocked.Read(ref Sent);
            // Measure between snapshots so the limiter's initial burst isn't counted twice.
            if (_sampleAt == null || now - _sampleAt >= 1000)
            {
                if (_sampleAt is { } previous)
                    _rate = (sent - _sampleBytes) * 1000 / (now - previous);
                _sampleBytes = sent;
                _sampleAt = now;
            }
            return new LiveDownload(Client, fileName, sent, length, State == DownloadState.Sending ? _rate : null, State);
        }
    }

    internal async Task SendAsync(IPAddress? address, string fileName, Stream source, Stream destination,
        CancellationToken aborted)
    {
        // CM downloads before joining. Only a temporary client number goes to the live panel.
        address = address?.MapToIPv6();
        long length = source.Length;
        Transfer transfer;
        lock (_active)
        {
            var known = address == null ? null : _active.Concat(_recent).FirstOrDefault(t => address.Equals(t.Address));
            transfer = new Transfer(address, known?.Client ?? ++_nextClient, fileName, length);
            _active.Add(transfer);
        }

        var state = DownloadState.Failed;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long sent = 0;
            while (sent < length)
            {
                int read = await source.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, length - sent), aborted);
                if (read == 0) throw new EndOfStreamException();
                await destination.WriteAsync(buffer.AsMemory(0, read), aborted);
                sent = Interlocked.Add(ref transfer.Sent, read);
            }
            state = DownloadState.Sent;
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            // The client closed its HTTP request.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            lock (_active)
            {
                transfer.State = aborted.IsCancellationRequested ? DownloadState.Interrupted : state;
                _active.Remove(transfer);
                _recent.Insert(0, transfer);
                if (_recent.Count > RecentLimit) _recent.RemoveAt(RecentLimit);
                _version++;
            }
            // Count every request once, even if it falls out of the live list between snapshots.
            _history?.Record(fileName, transfer.State, transfer.Sent, address);
        }
    }

    internal LiveDownloads? Capture(Guid runId, long? publishedVersion, long now)
    {
        if (now < _nextCapture) return null;
        _nextCapture = now + 500;
        lock (_active)
        {
            if (_active.Count == 0 && publishedVersion == _version) return null;
            if (_active.Count > 0) _version++;
            return new LiveDownloads(runId, _version, _active.Concat(_recent).Select(t => t.Snapshot(now)).ToArray());
        }
    }
}
