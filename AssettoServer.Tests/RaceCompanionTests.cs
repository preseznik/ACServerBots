using AssettoServer.Server.Configuration.Kunos;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;

namespace AssettoServer.Tests;

public class RaceCompanionTests
{
    [Test]
    public void PaceRequiresTwoCleanFlyingLapsFromTheSameOccupant()
    {
        var pace = new RacePaceAdvisor();
        pace.Record(1, 21, 130000, true); // out lap
        pace.Record(1, 21, 89000, false);
        pace.Record(1, 21, 0, true);
        pace.Record(1, 21, 999999999, true);
        pace.Invalidate(1);
        pace.Record(1, 21, 105000, true);
        pace.Record(1, 21, 91000, true);
        Assert.That(pace.Pace(1, 21), Is.Zero);
        pace.Record(1, 21, 93000, true);
        Assert.That(pace.Pace(1, 21), Is.EqualTo(92000));
        pace.Record(1, 21, 155000, true);
        Assert.That(pace.Pace(1, 21), Is.EqualTo(93000));
        pace.Record(1, 21, 96000, true);
        Assert.That(pace.Pace(1, 21), Is.EqualTo(96000));
        Assert.That(pace.Pace(1, 22), Is.Zero);
        pace.Record(1, 22, 100000, true);
        Assert.That(pace.Pace(1, 21), Is.Zero);
        Assert.That(pace.Pace(1, 22), Is.Zero);
    }

    [Test]
    public void ResettingOneBotDoesNotDiscardOtherSamples()
    {
        var pace = new RacePaceAdvisor();
        for (byte slot = 1; slot <= 2; slot++)
            for (int i = 0; i < 3; i++)
                pace.Record(slot, 0, 96000, true);
        pace.Reset(1);
        Assert.That(pace.Pace(1, 0), Is.Zero);
        Assert.That(pace.Pace(2, 0), Is.EqualTo(96000));
    }

    [TestCase(75, 100000, 102000, 80)]
    [TestCase(75, 100000, 98000, 70)]
    [TestCase(75, 100000, 100250, 75)]
    [TestCase(75, 0, 98000, 75)]
    [TestCase(75, 100000, 0, 75)]
    [TestCase(75, 100000, 140000, 85)]
    [TestCase(75, 100000, 60000, 65)]
    [TestCase(98, 100000, 120000, 100)]
    [TestCase(2, 100000, 80000, 0)]
    public void SuggestionsAreDirectionalAndBounded(byte skill, int own, int bots, byte expected)
        => Assert.That(RacePaceAdvisor.Suggest(skill, (uint)own, (uint)bots), Is.EqualTo(expected));

    [TestCase(SessionType.Practice, 10, 0, 15, 0)]
    [TestCase(SessionType.Qualifying, 8, 0, 13, 0)]
    [TestCase(SessionType.Race, 30, 0, 35, 0)]
    [TestCase(SessionType.Race, 0, 12, 0, 13)]
    public void ExtensionsKeepOriginalSchedule(SessionType type, int time, int laps, int newTime, int newLaps)
    {
        var scheduled = new SessionConfiguration { Type = type, Time = time, Laps = laps, WaitTime = 30 };
        var active = scheduled.Extended(hillclimb: false)!;
        Assert.That((active.Time, active.Laps, active.Type, active.WaitTime), Is.EqualTo((newTime, newLaps, type, 30u)));
        Assert.That((scheduled.Time, scheduled.Laps), Is.EqualTo((time, laps)));
        scheduled.Infinite = true;
        Assert.That(scheduled.Extended(hillclimb: false), Is.Null);
    }

    [Test]
    public void PointToPointAndMaximumLengthRacesCannotGainAnExtraLap()
    {
        var race = new SessionConfiguration { Type = SessionType.Race, Time = 0, Laps = 1 };
        Assert.That(race.Extended(hillclimb: true), Is.Null);
        race.Laps = ushort.MaxValue;
        Assert.That(race.Extended(hillclimb: false), Is.Null);
    }

    [Test]
    public void AnnouncementsAndWarningsMustBeSingleLineAndFitTheWireField()
    {
        Assert.That(RaceHostControl.ValidMessage("Leave room at turn 1"), Is.True);
        Assert.That(RaceHostControl.ValidMessage("   "), Is.False);
        Assert.That(RaceHostControl.ValidMessage("Hello\nSomeone: test"), Is.False);
        Assert.That(RaceHostControl.ValidMessage(new string('a', 95)), Is.True);
        Assert.That(RaceHostControl.ValidMessage(new string('š', 48)), Is.False);
    }
}
