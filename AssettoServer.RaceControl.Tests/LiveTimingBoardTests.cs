using AssettoServer.RaceControl.Core.Runtime;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class LiveTimingBoardTests
{
    private readonly LiveTimingBoard _board = new();

    [Test]
    public void TracksMixedFieldFromGridThroughPassesToOfficialFinish()
    {
        var human = new LiveRaceCar { IsActive = true, IsConnected = true, SessionId = 1, Name = "Alex",
            GridPosition = 2, NormalizedPosition = 0.97f };
        var bot = new LiveRaceCar { IsActive = true, IsBot = true, Name = "Bot", GridPosition = 1, NormalizedPosition = 0.99f };
        var snapshot = new LiveRaceSnapshot
        {
            Session = new() { Type = "Race", Phase = "countdown" },
            Cars = [human, bot, new() { SessionId = 2, Name = "Empty" }]
        };

        _board.Update(snapshot);
        Assert.That(_board.Rows.Select(row => row.Driver), Is.EqualTo(new[] { "Bot", "Alex" }));
        Assert.That(_board.Rows[0].Last, Is.EqualTo("—"));
        snapshot.Session.Phase = "racing";
        bot.NormalizedPosition = 0.01f;
        _board.Update(snapshot);
        Assert.That(bot.RacePosition, Is.EqualTo(1), "Crossing the start puts the leader ahead of the rear grid.");
        human.NormalizedPosition = 0.02f;
        _board.Update(snapshot);
        Assert.That(_board.Rows[0].IsBot, Is.False);
        bot.Lap = 1;
        bot.LastLapMilliseconds = bot.BestLapMilliseconds = 82317;
        bot.CurrentLapMilliseconds = 3456;
        _board.Update(snapshot);
        var leader = _board.Rows[0];
        Assert.That((leader.SessionId, leader.Position, leader.Driver, leader.IsBot, leader.Laps),
            Is.EqualTo((0, 1, "Bot", true, 1u)));
        Assert.That((leader.Current, leader.Last, leader.Best), Is.EqualTo(("0:03.456", "1:22.317", "1:22.317")));

        bot.HasFinished = human.HasFinished = true;
        human.Lap = 1;
        human.RacePosition = 1;
        bot.RacePosition = 2;
        bot.NormalizedPosition = 0.95f;
        _board.Update(snapshot);
        Assert.That(_board.Rows[0].Current, Is.EqualTo("FIN"));
        Assert.That(_board.Rows[0].Driver, Is.EqualTo("Alex"));
        human.IsActive = false;
        _board.Update(snapshot);
        Assert.That(_board.Rows.Single().Position, Is.EqualTo(1));
        _board.Update(null);
        Assert.That(_board.Rows, Is.Empty);
    }

    [Test]
    public void ANewFrameAdvancesTheClockWithoutReplacingTheRow()
    {
        var snapshot = new LiveRaceSnapshot { Cars = [new() { IsActive = true, CurrentLapMilliseconds = 1300 }] };
        _board.Update(snapshot);
        var row = _board.Rows.Single();
        string? changed = null;
        row.PropertyChanged += (_, e) => changed = e.PropertyName;
        snapshot.Cars[0] = new() { IsActive = true, CurrentLapMilliseconds = 1400 };
        _board.Update(snapshot);
        Assert.That(_board.Rows.Single(), Is.SameAs(row));
        Assert.That(changed, Is.EqualTo(nameof(row.Current)));
        Assert.That(row.Current, Is.EqualTo("0:01.400"));
    }

    [TestCase("Practice")]
    [TestCase("Qualifying")]
    public void UsesBestValidLapInTimedSessionsAndClearsForFps(string type)
    {
        var snapshot = new LiveRaceSnapshot
        {
            Session = new() { Type = type },
            Cars = [
                new() { IsActive = true, SessionId = 0, BestLapMilliseconds = 999_999_999 },
                new() { IsActive = true, SessionId = 1, BestLapMilliseconds = 80555, LastLapMilliseconds = 81311 },
                new() { IsActive = true, SessionId = 2, BestLapMilliseconds = 80123 },
            ]
        };
        _board.Update(snapshot);
        Assert.That(_board.Rows.Select(row => row.SessionId), Is.EqualTo(new[] { 2, 1, 0 }));
        Assert.That(_board.Rows[1].Best, Is.EqualTo("1:20.555"));
        Assert.That(_board.Rows[1].Last, Is.EqualTo("1:21.311"));
        Assert.That(_board.Rows[2].Best, Is.EqualTo("—"));
        snapshot.IsFps = true;
        _board.Update(snapshot);
        Assert.That(_board.Rows, Is.Empty);
    }
}
