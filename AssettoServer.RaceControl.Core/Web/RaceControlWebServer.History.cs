using System.Text.Json;
using AssettoServer.RaceControl.Core.History;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;

namespace AssettoServer.RaceControl.Core.Web;

public sealed partial class RaceControlWebServer
{
    private IResult Leaderboards(HttpContext context, string? season)
    {
        bool admin = !PlayersOnly && IsAdminRequest(context);
        var access = Access(context);
        if (!admin && !File.Exists(_paths.LeaderboardsFile)) return Results.Ok(new { access = "off" });
        try
        {
            using var db = new HistoryDatabase(_paths.LeaderboardsFile);
            var config = db.Config;
            var options = config.Options;
            var mine = access.SteamId == null ? null : "steam:" + access.SteamId;
            bool personal = !admin && !options.Public;
            if (!admin && (!options.Enabled || (personal && (!options.Personal || mine == null))))
                return Results.Ok(new { access = "off" });
            if (context.Request.Query.ContainsKey("probe"))
                return Results.Ok(new { access = admin ? "admin" : personal ? "personal" : "public" });
            season ??= config.Season;
            var data = db.Runs(season == "*" ? null : season);
            var cutoff = options.RetentionDays == 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddDays(-options.RetentionDays);
            var visible = data.Where(r => r.Started >= cutoff).ToArray();
            var scoring = config.Scoring(season);
            return Results.Ok(new
            {
                access = admin ? "admin" : personal ? "personal" : "public",
                config = admin ? config : null,
                seasons = config.Seasons, season,
                options.RankBots, options.HumanPositions,
                scoring, currentScoring = admin ? config.Scoring(config.Season) : null,
                championship = personal || season == "*" ? null : Championship.Calculate(visible, scoring, options.RankBots),
                snapshots = admin ? _snapshots.List() : null, backupError = admin ? _snapshots.Error : null,
                runs = ProjectRuns(visible, options, admin, personal, mine)
            });
        }
        catch (Exception e) when (e is SqliteException or IOException or JsonException)
        {
            return Results.Problem("History could not be read.");
        }
    }

    // Only opaque, response-local numbers reach the browser. Compute ranks before applying privacy or car filters.
    internal static object[] ProjectRuns(IEnumerable<HistoryRun> runs, HistoryOptions options, bool admin,
        bool personal, string? mine)
    {
        var ids = new Dictionary<string, int>();
        var output = new List<object>();
        foreach (var run in runs)
        {
            var entries = run.Entries;
            var humans = entries.Where(e => e.Drivers.Any(d => !d.Bot) && e.Position > 0).OrderBy(e => e.Position).ToArray();
            uint? fastest = entries.SelectMany(e => e.Drivers).SelectMany(d => d.Times).Cast<uint?>().Min();
            var cars = new List<object>();
            for (int i = 0; i < entries.Length; i++)
            {
                var car = entries[i];
                var drivers = new List<object>();
                for (int j = 0; j < car.Drivers.Length; j++)
                {
                    var driver = car.Drivers[j];
                    if (personal && driver.Key != mine) continue;
                    if (!admin && driver.Bot && !options.ShowBots && !options.RankBots) continue;
                    if (!ids.TryGetValue(driver.Key, out int id)) ids.Add(driver.Key, id = ids.Count + 1);
                    uint? best = driver.Times.Cast<uint?>().Min();
                    drivers.Add(new
                    {
                        id, index = j, driver.Name, driver.Bot, driver.Disconnected, driver.Laps, best,
                        fastest = best.HasValue && best == fastest, verified = driver.Key.StartsWith("steam:"),
                        self = driver.Key == mine
                    });
                }
                if (drivers.Count == 0) continue;
                cars.Add(new
                {
                    index = i, car.Model, car.Grid, car.Position, car.Total, car.Laps, car.Finished, car.Dnf,
                    team = personal ? "" : car.Team, drivers,
                    humanPosition = Array.IndexOf(humans, car) + 1,
                    show = options.ShowBots || car.Drivers.Any(d => !d.Bot)
                });
            }
            if (cars.Count != 0)
                output.Add(new { run.Id, run.Season, run.Started, run.Event, run.Track, run.Layout, run.Kind,
                    run.Status, run.Metres, cars });
        }
        return output.ToArray();
    }

    private IResult HistoryAdmin(HttpContext context, string action)
    {
        if (PlayersOnly || !IsAdminRequest(context)) return Results.StatusCode(403);
        using var db = new HistoryDatabase(_paths.LeaderboardsFile);
        db.Prune(db.Config.Options.RetentionDays);
        return action switch
        {
            "chat" => Results.Ok(db.Chat()),
            "backup" => Results.File(JsonSerializer.SerializeToUtf8Bytes(db.Backup(), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                "application/json", "race-control-history.json"),
            _ => Results.NotFound()
        };
    }

    private async Task<IResult> ChangeHistoryAsync(HttpContext context, CancellationToken token)
    {
        if (PlayersOnly || !IsAdminRequest(context)) return Results.StatusCode(403);
        if (!await _actionLock.WaitAsync(0, token)) return Results.Conflict(new { message = "Another action is running." });
        try
        {
            if (!context.Request.HasJsonContentType()) return Results.BadRequest();
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = 128 * 1024 * 1024;
            var change = await context.Request.ReadFromJsonAsync<HistoryChange>(token);
            if (change == null) return Results.BadRequest();
            if (change.Action == "snapshot")
            {
                _snapshots.Save(manual: true);
                RecordAction(context, "History backup", true);
                return Results.Ok(new { message = "Backup saved." });
            }
            if (_control.GetState().ServerState != "STOPPED")
                return Results.Conflict(new { message = "Stop the race server before changing recorded history." });
            if (change.Action == "restore" && change.Snapshot != null)
                change = change with { Backup = _snapshots.Read(change.Snapshot) };
            using var db = new HistoryDatabase(_paths.LeaderboardsFile);
            db.Change(change);
            RecordAction(context, "History " + change.Action, true);
            return Results.Ok(new { message = "History updated." });
        }
        catch (InvalidDataException e) { return Results.BadRequest(new { message = e.Message }); }
        catch (Exception e) when (e is JsonException or SqliteException or IOException or UnauthorizedAccessException)
        {
            return Results.BadRequest(new { message = "Cannot save history. Check the backup and available space." });
        }
        finally { _actionLock.Release(); }
    }
}
