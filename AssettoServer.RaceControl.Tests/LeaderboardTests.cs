using System.Text.Json;
using AssettoServer.RaceControl.Core.History;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public class LeaderboardTests
{
    private static HistoryRun Sample() => new(Guid.NewGuid(), "Season 1", DateTimeOffset.UtcNow, "Cup", "monza",
        "", "Race", "finished", 5793, [
            new(0, "RSS", "", 2, 1, 1, 90000, true, false, [new("bot:0", "Bot", true, false, 1, [90000])]),
            new(1, "Fiesta", "Club", 1, 2, 2, 220000, true, false, [
                new("steam:456", "Driver", false, false, 2, [100000,120000]),
                new("lan:456", "Other", false, true, 0, [])])]);

    [Test]
    public void ScoringUsesFinishersAndSeasonSpecificRules()
    {
        using var db = new HistoryDatabase(":memory:");
        db.Change(new("points", Season:"Season 1", Points:[10,6]));
        db.Change(new("season", Season:"Winter"));
        Assert.That(db.Config.Scoring("Winter"), Is.EqualTo(new[]{10,6}));
        db.Change(new("points", Season:"Winter", Points:[3,2,1]));
        Assert.Throws<InvalidDataException>(() => db.Change(new("points", Season:"Winter", Points:[-1])));
        var run = Sample();
        var races = new[] {run, Sample(), Sample() with {Kind="Practice"}, Sample() with {Status="stopped"}};
        var table = Championship.Calculate(races, db.Config.Scoring("Season 1"), false);
        Assert.That(table, Has.Length.EqualTo(2));
        Assert.That(table.All(x => x.Points == 12 && x.Starts == 2 && x.Podiums == 2), Is.True);
        run.Entries[0] = run.Entries[0] with {Dnf=true,Finished=false};
        var bot = Championship.Calculate(races, db.Config.Scoring("Winter"), true).Single(x => x.Bot);
        Assert.That(bot.Points, Is.EqualTo(3));
        Assert.That(bot.Wins, Is.EqualTo(1));
    }

    [Test]
    public void SnapshotsRespectScheduleRetentionAndRestorePrivacy()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(temp.FullName,"test.sqlite");
            using var db = new HistoryDatabase(file);
            using var service = new HistorySnapshots(file);
            service.Save();
            Assert.That(temp.GetDirectories(), Is.Empty);
            db.Change(new("settings", new(Enabled:true, Chat:true, Public:true, BackupHours:1, KeepBackups:2)));
            db.Save(Sample());
            service.Save();
            service.Save();
            var dir = temp.GetDirectories().Single();
            var first = dir.GetFiles().Single();
            File.SetLastWriteTimeUtc(first.FullName, DateTime.UtcNow.AddHours(-2));
            service.Save();
            Assert.That(dir.GetFiles(), Has.Length.EqualTo(2));
            service.Save(manual:true);
            Assert.That(File.Exists(first.FullName), Is.False);
            Assert.Throws<InvalidDataException>(() => service.Read("../test.sqlite"));
            db.Change(new("clear-season", Season:"Season 1"));
            db.Change(new("restore", Backup:service.Read(dir.GetFiles()[0].Name)));
            Assert.That(db.Runs(), Has.Count.EqualTo(1));
            Assert.That(db.Config.Options.Public || db.Config.Options.Chat, Is.False);
            Assert.That(db.Config.Options.BackupHours, Is.EqualTo(1));
        }
        finally { temp.Delete(true); }
    }

    [Test]
    public void PersonalViewDoesNotLeakOpponentsOrIdentifiers()
    {
        var run = Sample();
        var rows = RaceControlWebServer.ProjectRuns([run, run], new(), false, true, "steam:456");
        var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(json, Does.Not.Contain("steam:").And.Not.Contain("lan:").And.Not.Contain("Bot").And.Not.Contain("Other").And.Not.Contain("Club"));
        var result = JsonDocument.Parse(json).RootElement;
        var car = result[0].GetProperty("cars")[0];
        Assert.That(car.GetProperty("position").GetInt32(), Is.EqualTo(2));
        Assert.That(car.GetProperty("humanPosition").GetInt32(), Is.EqualTo(1));
        var driver = car.GetProperty("drivers")[0];
        Assert.That(driver.GetProperty("self").GetBoolean(), Is.True);
        Assert.That(driver.GetProperty("fastest").GetBoolean(), Is.False);
        Assert.That(driver.GetProperty("id").GetInt32(), Is.EqualTo(result[1].GetProperty("cars")[0].GetProperty("drivers")[0].GetProperty("id").GetInt32()));
        Assert.That(RaceControlWebServer.ProjectRuns([run], new(), false, true, "steam:99"), Is.Empty);
    }

    [Test]
    public void RoundTripAndModerationAreTransactional()
    {
        using var db = new HistoryDatabase(":memory:");
        var run = Sample();
        Assert.That(db.Config.Options.Enabled || db.Config.Options.Chat || db.Config.Options.Public, Is.False);
        db.Change(new("settings", new(Enabled: true, Chat: true, Public: true)));
        db.Save(run);
        db.Save(run);
        db.Save(new HistoryChat(DateTimeOffset.UtcNow, run.Season, run.Track, "Driver", "Hi"));
        db.Change(new("season", Season:"Season 2"));
        Assert.Throws<InvalidDataException>(() => db.Change(new("season", Season:"*")));
        var backup = db.Backup();
        Assert.That(backup.Runs, Has.Count.EqualTo(1));
        db.Change(new("lap", Run:run.Id, Slot:1, Driver:0, Lap:100000));
        Assert.That(db.Runs("Season 1").Single().Entries[1].Drivers[0].Times, Is.EqualTo(new uint[]{120000}));
        db.Change(new("reset-laps", Season:run.Season, Track:run.Track, Layout:"", Model:"Fiesta"));
        var edited = db.Runs().Single();
        Assert.That(edited.Entries[0].Drivers[0].Times, Has.Length.EqualTo(1));
        Assert.That(edited.Entries[1].Drivers[0].Times, Is.Empty);
        db.Change(new("clear-chat"));
        Assert.That(db.Chat(), Is.Empty);
        Assert.Throws<InvalidDataException>(() => db.Change(new("restore", Backup:backup with { Runs = [run,run] })));
        Assert.That(db.Runs().Single().Entries[1].Drivers[0].Times, Is.Empty);
        db.Change(new("delete", Run:run.Id));
        Assert.That(db.Runs(), Is.Empty);
        db.Change(new("restore", Backup:backup));
        Assert.That(db.Config.Options.Public || db.Config.Options.Chat, Is.False);
        Assert.That(db.Runs().Single().Entries[1].Drivers[0].Times, Has.Length.EqualTo(2));
        db.Change(new("clear-season", Season:run.Season));
        Assert.That(db.Runs(), Is.Empty);
        Assert.That(db.Chat().Single().Message, Is.EqualTo("Hi"));
    }

    [Test]
    public void RetentionAppliesToChatAndSessionRecords()
    {
        using var db = new HistoryDatabase(":memory:");
        var run = Sample() with { Started = DateTimeOffset.UtcNow.AddDays(-8) };
        db.Save(run);
        db.Save(new HistoryChat(run.Started, run.Season, run.Track, "Driver", "Hi"));
        db.Change(new("settings", new(RetentionDays: 7)));
        Assert.That(db.Chat(), Is.Empty);
        Assert.That(db.Runs(), Is.Empty);
    }
}
