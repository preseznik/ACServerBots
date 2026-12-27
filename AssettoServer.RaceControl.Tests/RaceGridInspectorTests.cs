using System.IO.Compression;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class RaceGridInspectorTests
{
    [Test]
    public void GridCacheFollowsRoadAndServerInputsButNotCars()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var paths = new RaceControlPaths(factory.DataRoot);
        var inspector = new RaceGridInspector(paths, factory.AcRoot, factory.PayloadRoot);
        var catalog = factory.Scan();
        var track = catalog.Tracks.Single();
        var report = new RaceGridReport(3, "Missing AC_START_3.", 1);
        inspector.Store(track, report);
        File.AppendAllText(catalog.Cars.Single().ColliderPath!, "new collider");
        Assert.That(inspector.ReadCached(track), Is.EqualTo(report));

        foreach (var input in new[] { track.FastLanePath, Path.Combine(track.RootPath, "track.kn5"),
                     track.ModelsIniPath, Path.Combine(factory.PayloadRoot, ServerPayloadLocator.ExecutableName),
                     Path.Combine(factory.PayloadRoot, "AssettoServer.dll") })
        {
            File.AppendAllText(input, "changed");
            Assert.That(inspector.ReadCached(track), Is.Null, input);
            inspector.Store(track, report);
        }

        string path = PreparedPhysicsAssetCache.GetGridPath(paths, factory.PayloadRoot, track);
        File.WriteAllText(path, "{broken");
        Assert.That(inspector.ReadCached(track), Is.Null);
    }

    [TestCase("{}")]
    [TestCase("{\"Slots\":3}")]
    [TestCase("{\"Slots\":0,\"Limit\":null,\"Corrected\":0}")]
    [TestCase("{\"Slots\":1,\"Limit\":null,\"Corrected\":0}")]
    [TestCase("{\"Slots\":255,\"Limit\":null,\"Corrected\":0}")]
    [TestCase("{\"Slots\":2,\"Limit\":null,\"Corrected\":3}")]
    public void BadReportsDoNotDeclareAUsableGrid(string json) =>
        Assert.That(RaceGridReport.Parse(json), Is.Null);

    [Test]
    public void BlockedReportRetainsReasonWithoutSuggestingAZeroCarRace()
    {
        var report = RaceGridReport.Parse("""{"Slots":0,"Limit":"No road at AC_START_0.","Corrected":0}""");
        Assert.That(report, Is.Not.Null);
        Assert.That(() => report!.RequireUsablePositions(8), Throws.InvalidOperationException
            .With.Message.Contains("AC_START_0").And.Message.Not.Contains("to 0 cars"));
    }

    [Test]
    public async Task CachedBotGridProblemDoesNotPreventHumanOnlyRacing()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var catalog = factory.Scan();
        var paths = new RaceControlPaths(factory.DataRoot);
        var inspector = new RaceGridInspector(paths, factory.AcRoot, factory.PayloadRoot);
        inspector.Store(catalog.Tracks.Single(), new RaceGridReport(0, "Missing AC_START_0.", 0));
        var stager = new ServerInstanceStager(paths, new(), new());
        var instance = await stager.StageAsync(factory.CreatePreset(2, false), catalog);
        Assert.That(instance.SlotCount, Is.EqualTo(2));
        Assert.That(instance.BotSlotCount, Is.Zero);
    }

    [TestCase(3, true, true, 4)]
    [TestCase(4, false, false, 3)]
    [TestCase(4, false, true, 0)]
    public async Task CachedGridDistinguishesUnsafePositionsFromNormalCapacity(
        int drivers, bool spectator, bool gap, int expectedSlots)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, "car_one");
        var paths = new RaceControlPaths(factory.DataRoot);
        var renderer = new ServerConfigurationRenderer();
        var stager = new ServerInstanceStager(paths, new(), renderer);
        var preset = factory.CreatePreset(drivers + (spectator ? 1 : 0));
        preset.Grid[0].Mode = SlotMode.None;
        if (spectator) preset.Grid[^1].Mode = SlotMode.Spectator;
        var catalog = factory.Scan();
        var rendered = renderer.Render(preset, catalog);
        var inspector = new RaceGridInspector(paths, factory.AcRoot, factory.PayloadRoot);
        inspector.Store(rendered.Track, new RaceGridReport(3, gap ? "Missing AC_START_3." : null, 0));
        var file = PreparedPhysicsAssetCache.GetRacePath(paths, preset, rendered);
        using (var stream = File.Create(file))
        using (var compressed = new BrotliStream(stream, CompressionLevel.Fastest))
        using (var writer = new BinaryWriter(compressed))
        {
            writer.Write("ASRPHY01"u8);
            writer.Write(9);
            writer.Write(3);
        }

        if (expectedSlots == 0)
        {
            Directory.CreateDirectory(paths.WorkingInstanceDirectory);
            string previous = Path.Combine(paths.WorkingInstanceDirectory, "previous.txt");
            File.WriteAllText(previous, "last working instance");
            var error = Assert.ThrowsAsync<InvalidOperationException>(async () => await stager.StageAsync(preset, catalog));
            Assert.That(error!.Message, Does.Contain("AC_START_3").And.Contain("from 4 to 3"));
            Assert.That(File.Exists(previous), Is.True);
        }
        else
        {
            var result = await stager.StageAsync(preset, catalog);
            Assert.That(result.SlotCount, Is.EqualTo(expectedSlots));
            Assert.That(result.PhysicsCacheHit, Is.True);
        }
        Assert.That(preset.Grid, Has.Count.EqualTo(4));
    }
}
