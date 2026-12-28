using System;
using System.IO;
using System.Threading.Tasks;
using AssettoServer.RaceControl.Core.History;
using AssettoServer.Server;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;
using Microsoft.Data.Sqlite;
using NUnit.Framework;

namespace AssettoServer.Tests;

public class HistoryRecorderTests
{
    private static HistorySession Race(HistoryOptions options, SessionType kind = SessionType.Race)
        => new("Season 1", "Cup", "monza", "", 5793, kind, options);

    [TestCase(true)]
    [TestCase(false)]
    public void DisconnectOnlyRetiresAnUnfinishedDriver(bool finished)
    {
        var race = Race(new(Enabled: true));
        var player = new EntryCarResult(1, "Driver") { NumLaps = 1, RacePos = 0, HasCompletedLastLap = finished };
        race.Drive(player, 0, "Ferrari", 1, "steam:1", "Driver", false, 181357);

        Assert.That(RaceParticipantPolicy.TryMarkDnf(player, "Driver"), Is.EqualTo(!finished));
        race.Disconnected(0, "steam:1");
        Assert.That(RaceParticipantPolicy.TryMarkDnf(player, "Driver"), Is.False);
        var entry = race.Capture("finished", (_, _) => true)!.Entries[0];
        Assert.That(entry.Finished, Is.EqualTo(finished));
        Assert.That(entry.Dnf, Is.EqualTo(!finished));
        Assert.That(entry.Drivers[0].Disconnected, Is.EqualTo(!finished));
        Assert.That(entry.Drivers[0].Times, Is.EqualTo(new uint[] { 181357 }));
    }

    [Test]
    public void ActualDriversCountOnceEvenWhenDisconnected()
    {
        var race = Race(new(Enabled: true, MinimumHumans: 2));
        var bot = new EntryCarResult(9, "Bot") { NumLaps = 1, HasCompletedLastLap = true };
        var player = new EntryCarResult(1, "Driver") { NumLaps = 1, RacePos = 1 };
        race.Drive(bot, 0, "RSS", 2, "bot:0", "Bot", true, 80000);
        race.Drive(new EntryCarResult(null) { IsSpectator = true }, 2, "RSS", 3, "steam:3", "Viewer", false);
        race.Drive(player, 1, "Fiesta", 1, "steam:1", "Driver", false, 99000);
        race.Disconnected(1, "steam:1");
        race.Drive(player, 1, "Fiesta", 1, "steam:1", "Renamed", false);
        Assert.That(race.Capture("finished", (_, _) => true), Is.Null);
        race.Drive(player, 1, "Fiesta", 1, "steam:2", "Co-driver", false);
        var run = race.Capture("finished", (_, _) => true)!;
        Assert.That(run.Entries, Has.Length.EqualTo(2));
        var car = run.Entries[1];
        Assert.That(car.Drivers, Has.Length.EqualTo(2));
        Assert.That(car.Drivers[0].Disconnected, Is.True);
        Assert.That(car.Dnf, Is.True);
        Assert.That(car.Position, Is.EqualTo(2));
        Assert.That(race.Capture("finished", (_, _) => false)!.Entries[1].Position, Is.Zero);
    }

    [TestCase(SessionType.Practice)]
    [TestCase(SessionType.Qualifying)]
    [TestCase(SessionType.Race)]
    public void OnlyCleanLapsQualifyByDefault(SessionType kind)
    {
        var run = Race(new(Enabled: true), kind);
        var car = new EntryCarResult(null) { NumLaps = 2 };
        run.Drive(car, 0, "Fiesta", 1, "lan:1", "Driver", false, 70000, false);
        run.Drive(car, 0, "Fiesta", 1, "lan:1", "Driver", false, 82000);
        var driver = run.Capture("finished", (_, _) => true)!.Entries[0].Drivers[0];
        Assert.That(driver.Times, Is.EqualTo(new uint[] { 82000 }));
        Assert.That(driver.Laps, Is.EqualTo(2));
    }

    [Test]
    public void BotOnlyRequiresOptIn()
    {
        foreach (var options in new[] { new HistoryOptions(), new(Enabled: true), new(Enabled: true, HumanOnly: false) })
        {
            var race = Race(options);
            race.Drive(new EntryCarResult(null) { NumLaps = 1 }, 0, "RSS", 1, "bot:1", "Bot", true, 91000);
            Assert.That(race.Capture("finished", (_, _) => true) != null, Is.EqualTo(!options.HumanOnly));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChatIndependentOfHistoryAndNeverSavesCommands(bool chat)
    {
        var file = Path.GetTempFileName();
        try
        {
            var config = HistoryConfig.Default with { Options = new(Enabled: !chat, Chat: chat) };
            var recorder = new HistoryRecorder(file, config, "Cup", "monza", "", 5793);
            recorder.Chat("A", " /admin secret");
            recorder.Chat("A", "Good race");
            await recorder.CloseAsync();
            using var db = new SqliteConnection($"Data Source={file};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT group_concat(json_extract(body,'$.message')) FROM chat";
            Assert.That(Convert.ToString(cmd.ExecuteScalar()), Is.EqualTo(chat ? "Good race" : ""));
        }
        finally { File.Delete(file); }
    }
}
