using AssettoServer.RaceControl.Core.Content;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class CircuitSearchTests
{
    [Test]
    public void MatchesCombinedFieldsAndBothC1SpellingsWithoutChangingTheTrack()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var track = factory.Scan().Tracks.Single() with
        {
            Name = "Shuto Expressway - С1 Outer Loop", LayoutName = "C1 Outer Loop Ta",
            TrackId = "shutoko_revival_project_094_ptb1", LayoutId = "c1_outer_loop_ta", Country = "Japan", City = "Tokyo"
        };
        var label = new CircuitSearch(track);
        Assert.That(label.Name, Is.EqualTo("Shuto Expressway"));
        Assert.That(label.Layout, Is.EqualTo("C1 Outer Loop TA"));
        foreach (var query in new[] { "C1", "С1", "tokyo C1 out", "Japan 094_ptb1", "c1_outer_loop_ta", " " })
            Assert.That(label.Matches(CircuitSearch.Terms(query)), Is.True, query);
        Assert.That(label.Matches(CircuitSearch.Terms("C1 inner")), Is.False);
        Assert.That(track.Key, Is.EqualTo("shutoko_revival_project_094_ptb1/c1_outer_loop_ta"));
    }

    [Test]
    public void AccentInsensitiveSearchAndShortAliases_AvoidFalseC1Match()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var track = factory.Scan().Tracks.Single() with { Name = "Nürburgring - GP", LayoutName = "Layout Gp", LayoutId = "tc1" };
        var label = new CircuitSearch(track);
        Assert.That(label.Name, Is.EqualTo("Nürburgring"));
        Assert.That(label.Layout, Is.EqualTo("Grand Prix"));
        Assert.That(label.Matches(CircuitSearch.Terms("grand prix nurburgring")), Is.True);
        Assert.That(label.Matches(CircuitSearch.Terms("C1")), Is.False);
    }

    [TestCase("14800m", 14800)]
    [TestCase("3.602", 3602)]
    [TestCase("4.326m", 4326)]
    [TestCase("4,31 km", 4310)]
    [TestCase("200", 200)]
    [TestCase("0", null)]
    [TestCase("unknown", null)]
    public void ParsesMetricLayoutLengths(string input, double? meters) =>
        Assert.That(CircuitSearch.ParseLength(input), Is.EqualTo(meters).Within(0.001));

    [Test]
    public void OutlineUsesPlanCoordinatesAndRejectsTruncation()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var file = factory.Scan().Tracks.Single().FastLanePath;
        var points = RaceBotTrackPreflightInspector.ReadOutline(file);
        Assert.That(points, Has.Count.EqualTo(32));
        Assert.That(points[0].X, Is.EqualTo(100));
        Assert.That(points[8].Y, Is.GreaterThan(90));
        using (var stream = File.OpenWrite(file)) stream.SetLength(10);
        Assert.Throws<InvalidDataException>(() => RaceBotTrackPreflightInspector.ReadOutline(file));
    }
}
