using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;

namespace AssettoServer.Tests;

public class RaceActivityLogTests
{
    [Test]
    public void PublicChatExcludesCommandsAndRetainsOnlyRecentMessages()
    {
        var log = new RaceActivityLog();
        log.Chat("Driver", "/admin private");
        log.Chat("Driver", "  /whisper 1 private");
        Assert.That(log.Capture(-1)!.Chat, Is.Empty);
        for (int i = 0; i <= RaceActivityLog.Limit; i++) log.Chat("Driver", $"Lap {i}");
        var snapshot = log.Capture(-1)!;
        Assert.That(snapshot.Chat, Has.Length.EqualTo(RaceActivityLog.Limit));
        Assert.That(snapshot.Chat[0].Message, Is.EqualTo("Lap 1"));
        Assert.That(snapshot.Chat[^1].Message, Is.EqualTo($"Lap {RaceActivityLog.Limit}"));
        Assert.That(log.Capture(snapshot.Version), Is.Null);
    }

    [Test]
    public void LauncherCanOnlyBroadcastPlainTextToItsOwnServerRun()
    {
        var log = new RaceActivityLog();
        var broadcasts = new List<string>();
        Assert.That(log.TrySend(Guid.NewGuid(), "stale", broadcasts.Add), Is.False);
        Assert.That(log.TrySend(null, "missing run", broadcasts.Add), Is.False);
        foreach (var text in new[] { " ", " /admin example", "one\ntwo", "A\0B",
                     new string('a', LiveRaceActivity.MaxMessageLength + 1) })
            Assert.That(log.TrySend(log.RunId, text, broadcasts.Add), Is.False);
        Assert.That(log.TrySend(log.RunId, "  Štart 🏁  ", broadcasts.Add), Is.True);
        Assert.That(broadcasts, Is.EqualTo(new[] { "[Race Control] Štart 🏁" }));
        Assert.That(log.Capture(-1)!.Chat, Is.Empty);
        log.Chat(null, broadcasts.Single());
        var line = log.Capture(0)!.Chat.Single();
        Assert.That((line.Sender, line.Message), Is.EqualTo(("Race Control", "Štart 🏁")));
        Assert.That(line.FromServer, Is.True);
    }

    [Test]
    public void DriverDisplayNameCannotTurnPlayerChatIntoAnAnnouncement()
    {
        var log = new RaceActivityLog();
        log.Chat("Server", "[Race Control] Driver message");
        var line = log.Capture(0)!.Chat.Single();
        Assert.That(line.FromServer, Is.False);
        Assert.That(line.Message, Is.EqualTo("[Race Control] Driver message"));
    }
}
