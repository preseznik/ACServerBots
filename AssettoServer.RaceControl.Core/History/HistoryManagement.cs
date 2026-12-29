using System.Text.Json;

namespace AssettoServer.RaceControl.Core.History;

internal sealed record HistoryBackup(int Version, HistoryConfig Config, List<HistoryRun> Runs, List<HistoryChat> Chat);
internal sealed record HistoryChange(string Action, HistoryOptions? Options = null, string? Season = null,
    Guid? Run = null, int? Slot = null, int? Driver = null, uint? Lap = null, string? Track = null,
    string? Layout = null, string? Model = null, HistoryBackup? Backup = null,
    string? Snapshot = null, int[]? Points = null);

internal sealed partial class HistoryDatabase
{
    internal List<HistoryRun> Runs(string? season = null) => Read<HistoryRun>(
        "SELECT body FROM runs WHERE $p0='' OR json_extract(body,'$.season')=$p0 ORDER BY at DESC", season ?? "");

    internal List<HistoryChat> Chat(int limit = 500) => Read<HistoryChat>(
        "SELECT body FROM chat ORDER BY id DESC LIMIT $p0", limit);

    internal HistoryBackup Backup()
    {
        using var tx = _db.BeginTransaction(deferred: true);
        var backup = new HistoryBackup(1, Config, Runs(), Chat(-1));
        tx.Commit();
        return backup;
    }

    private void Configure(HistoryConfig config)
    {
        if (config.Options is not { MinimumHumans: >= 1 and <= 255, RetentionDays: >= 0 and <= 36500,
                BackupHours: >= 0 and <= 8760, KeepBackups: >= 1 and <= 100 }
            || config.Seasons == null || config.Seasons.Length == 0 || !config.Seasons.Contains(config.Season)
            || config.Seasons.Distinct(StringComparer.OrdinalIgnoreCase).Count() != config.Seasons.Length
            || config.Seasons.Any(s => string.IsNullOrWhiteSpace(s) || s == "*" || s.Length > 80 || s.Any(char.IsControl)))
            throw new InvalidDataException("Check the season, minimum participants, retention and backup settings.");
        if (config.Points?.Any(p => !config.Seasons.Contains(p.Key) || p.Value is not { Length: > 0 and <= 255 }
            || p.Value.Any(v => v is < 0 or > 100000)) == true)
            throw new InvalidDataException("Enter up to 255 whole points values from 0 to 100000.");
        Execute("INSERT OR REPLACE INTO config VALUES(1,$p0)", JsonSerializer.Serialize(config, Json));
        Prune(config.Options.RetentionDays);
    }

    internal void Change(HistoryChange edit)
    {
        using var tx = _db.BeginTransaction();
        var config = Config;
        switch (edit.Action)
        {
            case "settings" when edit.Options != null:
                Configure(config with { Options = edit.Options });
                break;
            case "points" when edit.Points != null && edit.Season == config.Season:
                var points = config.Points ?? new();
                points[config.Season] = edit.Points;
                Configure(config with { Points = points });
                break;
            case "season" when !string.IsNullOrWhiteSpace(edit.Season):
                string name = edit.Season.Trim();
                var rules = config.Points ?? new();
                rules[name] = config.Scoring(config.Season);
                Configure(config with { Season = name, Seasons = [.. config.Seasons, name], Points = rules });
                break;
            case "delete" when edit.Run != null:
                if (Execute("DELETE FROM runs WHERE id=$p0", edit.Run.ToString()!) == 0)
                    throw new InvalidDataException("This session has already been removed.");
                break;
            case "lap" when edit.Run != null && edit.Lap > 0:
                var run = Read<HistoryRun>("SELECT body FROM runs WHERE id=$p0", edit.Run.ToString()!).SingleOrDefault();
                var entry = run?.Entries.ElementAtOrDefault(edit.Slot ?? -1);
                var driver = entry?.Drivers.ElementAtOrDefault(edit.Driver ?? -1);
                if (run == null || entry == null || driver == null || !driver.Times.Contains(edit.Lap.Value))
                    throw new InvalidDataException("Reload the lap records before removing a time.");
                var times = driver.Times.ToList();
                times.Remove(edit.Lap.Value);
                entry.Drivers[edit.Driver!.Value] = driver with { Times = times.ToArray() };
                Save(run);
                break;
            case "clear-chat":
                Execute("DELETE FROM chat");
                break;
            case "clear-season" when config.Seasons.Contains(edit.Season):
                Execute("DELETE FROM runs WHERE json_extract(body,'$.season')=$p0", edit.Season!);
                break;
            case "reset-laps" when config.Seasons.Contains(edit.Season) && !string.IsNullOrEmpty(edit.Track):
                foreach (var item in Runs(edit.Season).Where(r => r.Track == edit.Track && r.Layout == edit.Layout))
                {
                    foreach (var car in item.Entries.Where(c => string.IsNullOrEmpty(edit.Model) || c.Model == edit.Model))
                        for (int i = 0; i < car.Drivers.Length; i++)
                            car.Drivers[i] = car.Drivers[i] with { Times = [] };
                    Save(item);
                }
                break;
            case "restore" when edit.Backup is { Version: 1, Config: not null, Runs: not null, Chat: not null } b:
                Restore(b);
                break;
            default:
                throw new InvalidDataException("Invalid leaderboard operation or backup format.");
        }
        tx.Commit();
    }

    private void Restore(HistoryBackup b)
    {
        // Restore typed data, never execute a user-supplied database or enable sharing from a backup.
        if (b.Config.Options == null) throw new InvalidDataException();
        var current = Config.Options;
        var settings = b.Config with { Options = b.Config.Options with { Public = false, Chat = false,
            BackupHours = current.BackupHours, KeepBackups = current.KeepBackups } };
        Configure(settings);
        Execute("DELETE FROM runs; DELETE FROM chat");
        var ids = new HashSet<Guid>();
        foreach (var run in b.Runs)
        {
            if (run == null || run.Id == Guid.Empty || !ids.Add(run.Id) || !settings.Seasons.Contains(run.Season)
                || run.Kind is not ("Race" or "Practice" or "Qualifying") || run.Track == null || run.Layout == null
                || run.Event == null || run.Metres < 0 || run.Entries is not { Length: > 0 }
                || run.Entries.Any(e => e == null || e.Model == null || e.Drivers is not { Length: > 0 }
                    || e.Drivers.Any(d => d == null || string.IsNullOrEmpty(d.Key) || d.Name == null || d.Times == null
                        || d.Times.Any(t => t is 0 or >= 999999999))))
                throw new InvalidDataException("Invalid session in backup.");
            Save(run);
        }
        foreach (var line in b.Chat.AsEnumerable().Reverse())
        {
            if (line == null || line.Sender == null || line.Message == null || !settings.Seasons.Contains(line.Season))
                throw new InvalidDataException("Invalid chat in backup.");
            Save(line);
        }
        Prune(settings.Options.RetentionDays);
    }
}
