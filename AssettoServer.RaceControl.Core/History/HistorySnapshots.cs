using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;

namespace AssettoServer.RaceControl.Core.History;

internal sealed class HistorySnapshots(string database) : BackgroundService
{
    private readonly string _folder = Path.Combine(Path.GetDirectoryName(database)!, "HistoryBackups");
    private readonly object _gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal string? Error { get; private set; }

    private FileInfo[] Files()
    {
        if (!Directory.Exists(_folder)) return [];
        if (new DirectoryInfo(_folder).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Invalid history backup folder.");
        return new DirectoryInfo(_folder).GetFiles("history-*.json")
            .Where(f => f.Name.Length == 45 && !f.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && Guid.TryParseExact(f.Name[8..^5], "N", out _))
            .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
    }

    internal object List()
    {
        lock (_gate)
        {
            try { return Files().Select(f => new { f.Name, at = f.LastWriteTimeUtc, bytes = f.Length }).ToArray(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error = "Cannot list server backups. Check folder permissions.";
                return Array.Empty<object>();
            }
        }
    }

    internal HistoryBackup Read(string name)
    {
        lock (_gate)
        {
            var file = Files().SingleOrDefault(f => f.Name == name)
                ?? throw new InvalidDataException("Backup unavailable. Refresh the list.");
            using var input = file.OpenRead();
            return JsonSerializer.Deserialize<HistoryBackup>(input, Json) ?? throw new InvalidDataException();
        }
    }

    internal void Save(bool manual = false)
    {
        lock (_gate)
        {
            if (!manual && !File.Exists(database)) return;
            using var db = new HistoryDatabase(database);
            var options = db.Config.Options;
            if (!manual && options.BackupHours == 0) return;
            var files = Files();
            if (!manual && files.Length > 0 &&
                files[0].LastWriteTimeUtc.AddHours(options.BackupHours) > DateTime.UtcNow) return;

            Directory.CreateDirectory(_folder);
            string path = Path.Combine(_folder, $"history-{Guid.NewGuid():N}.json");
            string temp = path + ".tmp";
            try
            {
                var open = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) open.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var stream = new FileStream(temp, open))
                {
                    JsonSerializer.Serialize(stream, db.Backup(), Json);
                    stream.Flush(true);
                }
                File.Move(temp, path);
                foreach (var old in files.Skip(Math.Max(1, options.KeepBackups) - 1)) old.Delete();
                Error = null;
            }
            finally { File.Delete(temp); }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or JsonException)
            {
                Error = "Automatic backup failed. Check disk space and folder permissions.";
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
