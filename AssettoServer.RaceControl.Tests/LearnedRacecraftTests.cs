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
    private const string Mx5Cup = "ks_mazda_mx5_cup";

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

    [TestCase(RaceDriverModel.Classic)]
    [TestCase(RaceDriverModel.LearnedRacecraft)]
    public void FullSpeedOnStraightsIsAnOptInStagedIndependentlyOfSkill(RaceDriverModel model)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, Mx5Cup);
        var source = factory.Scan();
        var catalog = source with { Tracks = [source.Tracks.Single() with { TrackId = "magione" }] };
        var preset = factory.CreatePreset(8);
        preset.TrackId = "magione";
        preset.Bots.DriverModel = model;
        preset.Grid[1].Difficulty = 0.6;
        var renderer = new ServerConfigurationRenderer();
        var original = renderer.Render(preset, catalog);
        Assert.That(original.ExtraConfiguration, Does.Not.Contain("FullSpeedOnStraights"));

        var store = new PresetStore(new RaceControlPaths(factory.DataRoot));
        var originalJson = File.ReadAllText(store.Save(preset));
        Assert.That(originalJson, Does.Not.Contain("FullSpeedOnStraights"));

        preset.Bots.FullSpeedOnStraights = true;
        var loaded = store.Load(store.Save(preset));
        var staged = loaded.ForStaging();
        loaded.Bots.FullSpeedOnStraights = false;
        Assert.That(File.ReadAllText(store.Save(loaded)), Is.EqualTo(originalJson));
        var rendered = renderer.Render(staged, catalog);
        Assert.That(rendered.ExtraConfiguration, Does.Contain("    FullSpeedOnStraights: true"));
        Assert.That(rendered.EntryList.ToString(), Is.EqualTo(original.EntryList.ToString()));
        Assert.That(staged.Bots.DriverModel, Is.EqualTo(model));
        Assert.That(staged.Bots.Difficulty, Is.EqualTo(preset.Bots.Difficulty));
    }

    [Test]
    public void SettingIsRaceWideWithHumanSlotsAndLeavesIndividualSkillAndAggressionAlone()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, Mx5Cup);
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
        factory.CreateInstallation(8, true, Mx5Cup);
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
        factory.CreateInstallation(8, true, Mx5Cup);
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

    [TestCase("imola", "", 4, 60, PhysicsFidelity.Balanced)]
    [TestCase("ks_nordschleife", "nordschleife", 12, 30, PhysicsFidelity.Efficient)]
    [TestCase("mod_track", "sprint", 24, 120, PhysicsFidelity.High)]
    public void LearnedRacecraftStagesMixedGridsAcrossLayoutsAndPhysicsSettings(
        string track, string layout, int count, int hz, PhysicsFidelity fidelity)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(count, true, "bmw_z4_gt3", "mod_car");
        var preset = factory.CreatePreset(count);
        var source = factory.Scan();
        var catalog = source with { Tracks = [source.Tracks.Single() with { TrackId = track, LayoutId = layout }] };
        preset.TrackId = track;
        preset.TrackLayoutId = layout;
        preset.Bots.UpdateHz = hz;
        preset.Bots.PhysicsFidelity = fidelity;
        preset.Bots.DriverModel = RaceDriverModel.LearnedRacecraft;
        preset.Bots.FullSpeedOnStraights = true;
        var result = new RaceControlValidator().Validate(preset, catalog);
        Assert.That(result.Messages.Any(m => m.Message.Contains("Classic")), Is.False);
        var config = new ServerConfigurationRenderer().Render(preset, catalog).ExtraConfiguration;
        Assert.That(config, Does.Contain("    DriverModel: LearnedRacecraft"));
        Assert.That(config, Does.Contain($"    UpdateHz: {hz}"));
        Assert.That(config, Does.Contain("    FullSpeedOnStraights: true"));
    }
}
