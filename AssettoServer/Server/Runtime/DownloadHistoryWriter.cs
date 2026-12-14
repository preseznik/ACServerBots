using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using AssettoServer.Shared.Model;
using Serilog;

namespace AssettoServer.Server.Runtime;

internal sealed class DownloadHistoryWriter(string directory)
{
    private readonly object _gate = new();
    private byte[]? _key;
    private bool _warned;

    public void Record(string fileName, DownloadState state, long sent, IPAddress? address)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var now = DateTimeOffset.UtcNow;
                string? client = address == null ? null : Convert.ToHexString(
                    HMACSHA256.HashData(_key ??= LoadKey(), address.GetAddressBytes()).AsSpan(0, 16));
                var receipt = new DownloadReceipt(now, Path.GetFileName(fileName), state, sent, client);
                string month = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                File.AppendAllText(Path.Combine(directory, month + ".jsonl"), JsonSerializer.Serialize(receipt) + "\n");
                _warned = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException
                                       or ArgumentException or NotSupportedException)
            {
                // Storage errors must not change the result of a ZIP download.
                if (!_warned) Log.Warning(ex, "Could not save Race Control download statistics");
                _warned = true;
            }
        }
    }

    private byte[] LoadKey()
    {
        // One private key per launcher data folder, independent of server and join passwords.
        string path = Path.Combine(directory, "client.key");
        if (!File.Exists(path))
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(RandomNumberGenerator.GetBytes(32));
        }
        byte[] key = File.ReadAllBytes(path);
        if (key.Length != 32) throw new IOException("Invalid download statistics key.");
        return key;
    }
}
