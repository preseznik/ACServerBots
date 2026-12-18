using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Validation;
using AssettoServer.Shared.Model;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class LearnedRacecraftTests
{
    [Test]
    public void MissingSettingIsClassicAndStagingFreezesTheSelectedModel()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var store = new PresetStore(new RaceControlPaths(factory.DataRoot));
        var preset = factory.CreatePreset();
        var path = store.Save(preset);
        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace("\"DriverModel\": \"Classic\",", ""));
        Assert.That(File.ReadAllText(path), Does.Not.Contain("DriverModel"));
        Assert.That(store.Load(path).Bots.DriverModel, Is.EqualTo(RaceDriverModel.Classic));
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        var loaded = store.Load(store.Save(preset));
        var staging = loaded.ForStaging();
        loaded.Bots.DriverModel = RaceDriverModel.Classic;
        Assert.That(staging.Bots.DriverModel, Is.EqualTo(RaceDriverModel.LearnedRacecraft));
    }

    [Test]
    public void SettingIsRaceWideWithHumanSlotsAndLeavesIndividualSkillAndAggressionAlone()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, RaceDriverSupport.Car);
        var preset = factory.CreatePreset(8);
        var source = factory.Scan();
        var catalog = source with { Tracks = [source.Tracks.Single() with { TrackId = "magione" }] };
        preset.TrackId = "magione";
        preset.Grid[0].Mode = preset.Grid[1].Mode = SlotMode.None;
        preset.Grid[2].Difficulty = 0.79;
        preset.Grid[3].Aggression = 0.96;
        var renderer = new ServerConfigurationRenderer();
        var classic = renderer.Render(preset, catalog);
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        var learned = renderer.Render(preset, catalog);

        Assert.Multiple(() =>
        {
            Assert.That(classic.ExtraConfiguration, Does.Not.Contain("DriverModel"));
            Assert.That(learned.ExtraConfiguration, Does.Contain("    DriverModel: LearnedRacecraft"));
            Assert.That(learned.EntryList.ToString(), Is.EqualTo(classic.EntryList.ToString()));
            Assert.That(learned.EntryList.ToString(), Does.Contain("AI_DIFFICULTY=0.79"));
            Assert.That(learned.EntryList.ToString(), Does.Contain("AI_AGGRESSION=0.96"));
        });
    }

    [Test]
    public void MidRaceTakeoverRequiresAnUnreservedAutoSlotInTheStagedGrid()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, RaceDriverSupport.Car);
        var preset = factory.CreatePreset(8);
        var source = factory.Scan();
        var catalog = source with { Tracks = [source.Tracks.Single() with { TrackId = "magione" }] };
        preset.TrackId = "magione";
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        preset.Bots.AllowMidRaceTakeover = true;
        foreach (var slot in preset.Grid) slot.Mode = SlotMode.Fixed;
        preset.Grid[0].Mode = preset.Grid[1].Mode = SlotMode.None;
        var renderer = new ServerConfigurationRenderer();
        var reserved = preset.Grid[7];
        const string off = "AllowMidRaceBotTakeover: false";
        Assert.That(renderer.Render(preset, catalog).ExtraConfiguration, Does.Contain(off));
        reserved.Mode = SlotMode.Auto;
        Assert.That(renderer.Render(preset, catalog, 7).ExtraConfiguration, Does.Contain(off));
        Assert.That(renderer.Render(preset, catalog).ExtraConfiguration, Does.Contain("AllowMidRaceBotTakeover: true"));
        reserved.DriverSteamIds.Add("76561198000000001");
        Assert.That(renderer.Render(preset, catalog).ExtraConfiguration, Does.Contain(off));
        Assert.That(preset.Bots.AllowMidRaceTakeover, Is.True);
    }

    [Test]
    public void SameVersionLegacyPayloadWithoutAModelGetsAnExplicitFallback()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, RaceDriverSupport.Car);
        var preset = factory.CreatePreset();
        preset.TrackId = "magione";
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        var file = Path.Combine(factory.PayloadRoot, "race-control-server.json");
        var capabilities = System.Text.Json.Nodes.JsonNode.Parse(Release.ReleaseIdentity.CapabilitiesJson)!.AsObject();
        capabilities.Remove("learnedRacecraft");
        File.WriteAllText(file, capabilities.ToJsonString());
        var catalog = factory.Scan();
        catalog = catalog with { Tracks = [catalog.Tracks.Single() with { TrackId = "magione" }] };
        var result = new RaceControlValidator().Validate(preset, catalog);
        Assert.That(result.Messages.Any(m => m.Message.Contains("selected server") && m.Message.Contains("Classic")), Is.True);
        var renderer = new ServerConfigurationRenderer();
        Assert.That(renderer.Render(preset, catalog).ExtraConfiguration, Does.Not.Contain("DriverModel"));
        File.WriteAllText(file, Release.ReleaseIdentity.CapabilitiesJson);
        Assert.That(renderer.Render(preset, catalog).ExtraConfiguration, Does.Contain("DriverModel: LearnedRacecraft"));
    }

    [Test]
    public void UnsupportedEventWarnsHostAndStagesClassicWithoutChangingThePreset()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        var catalog = factory.Scan();
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        var result = new RaceControlValidator().Validate(preset, catalog);
        Assert.That(result.Messages.Any(m => m.Severity == ValidationSeverity.Warning
            && m.Message.Contains("Magione") && m.Message.Contains("Classic")), Is.True);
        Assert.That(new ServerConfigurationRenderer().Render(preset, catalog).ExtraConfiguration,
            Does.Not.Contain("DriverModel"));
        Assert.That(preset.Bots.DriverModel, Is.EqualTo(RaceDriverModel.LearnedRacecraft));
    }

    [TestCase("imola", "", 4, 60, true, "Magione")]
    [TestCase("magione", "other", 8, 60, true, "Magione")]
    [TestCase("magione", "", 9, 60, true, "eight")]
    [TestCase("magione", "", 8, 30, true, "60 Hz")]
    [TestCase("magione", "", 8, 60, false, "Balanced")]
    [TestCase("magione", "", 0, 60, true, "MX-5")]
    public void UnsupportedInputsGiveSpecificReasons(string track, string layout, int count,
        int hz, bool balanced, string reason) =>
        Assert.That(RaceDriverSupport.UnsupportedReason(track, layout,
            Enumerable.Repeat(RaceDriverSupport.Car, count), hz, balanced), Does.Contain(reason));

    [Test]
    public void MixedCarGridsStayClassic() =>
        Assert.That(RaceDriverSupport.UnsupportedReason("magione", null,
            [RaceDriverSupport.Car, "bmw_z4_gt3"], 60, true), Does.Contain("MX-5"));
}
