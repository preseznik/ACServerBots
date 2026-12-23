using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class ServerConfigurationRendererTests
{
    [TestCase(null, "4", "335.712")]
    [TestCase(220d, "4", "220")]
    [TestCase(null, "8", "167.856")]
    [TestCase(null, "NaN", "200")]
    public void Render_GearingCeilingOnlySupplementsMissingTopSpeed(double? declaredTopSpeed,
        string finalDrive, string expectedSpeed)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var catalog = factory.Scan();
        var car = catalog.Cars.Single() with { TopSpeedKmh = declaredTopSpeed };
        var data = Path.Combine(car.RootPath, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "drivetrain.ini"),
            $"[TRACTION]\nTYPE=RWD\n[GEARS]\nCOUNT=6\nGEAR_6=0.8571\nFINAL={finalDrive}");
        File.WriteAllText(Path.Combine(data, "engine.ini"), "[ENGINE_DATA]\nLIMITER=8600");
        File.WriteAllText(Path.Combine(data, "tyres.ini"), "[FRONT]\nRADIUS=0.32\n[REAR]\nRADIUS=0.355");

        var rendered = new ServerConfigurationRenderer().Render(factory.CreatePreset(), catalog with { Cars = [car] });

        Assert.Multiple(() =>
        {
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  MaxSpeedKph: " + expectedSpeed));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("        TopSpeedKph: " + expectedSpeed));
            Assert.That(rendered.ExtraConfiguration, Does.Not.Contain("FullPaceTopSpeedKph:"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  MaxSpeedVariationPercent: 0"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("        MaxBrakeDeceleration: 8.5"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("        LateralGripG: 1.0"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("        EngineMaxRpm: 8600"));
            Assert.That(rendered.ExtraConfiguration, Does.Not.Contain("GearRpmPerKph:"));
        });
    }

    [TestCase("17900", "17280", 17900)]
    [TestCase("19000", "17280", 18000)]
    [TestCase("NaN", "17280", 17280)]
    [TestCase("0", "0", 18000)]
    public void Render_UsesCarGearingEvenWithUiTopSpeed(string aiUp, string autoUp, int expectedShift)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var catalog = factory.Scan();
        var data = Directory.CreateDirectory(Path.Combine(catalog.Cars.Single().RootPath, "data")).FullName;
        File.WriteAllText(Path.Combine(data, "engine.ini"), "[ENGINE_DATA]\nMINIMUM=7800\nLIMITER=18000");
        File.WriteAllText(Path.Combine(data, "ai.ini"), $"[GEARS]\nUP={aiUp}");
        File.WriteAllText(Path.Combine(data, "tyres.ini"), "[FRONT]\nRADIUS=0.31\n[REAR]\nRADIUS=0.33");
        File.WriteAllText(Path.Combine(data, "drivetrain.ini"), $"""
            [TRACTION]
            TYPE=RWD
            [GEARS]
            COUNT=2
            GEAR_1=3.053
            GEAR_2=2.333
            FINAL=6
            [AUTO_SHIFTER]
            UP={autoUp}
            """);

        var yaml = new ServerConfigurationRenderer().Render(factory.CreatePreset(), catalog).ExtraConfiguration;
        Assert.Multiple(() =>
        {
            Assert.That(yaml, Does.Contain("TopSpeedKph: 220"));
            Assert.That(yaml, Does.Contain("EngineIdleRpm: 7800"));
            Assert.That(yaml, Does.Contain("EngineMaxRpm: 18000"));
            Assert.That(yaml, Does.Contain("GearCount: 2"));
            Assert.That(yaml, Does.Contain($"UpshiftRpm: {expectedShift}"));
            Assert.That(yaml, Does.Match(@"GearRpmPerKph: \[147\.24\d*, 112\.51\d*\]"));
        });
    }

    [TestCase(null, "605", 605)]
    [TestCase(840d, "605", 840)]
    [TestCase(null, "0", 1200)]
    public void Render_UsesCarMassWhenUiWeightIsMissing(double? uiMass, string totalMass, int expected)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var catalog = factory.Scan();
        var car = catalog.Cars.Single() with { MassKg = uiMass };
        var data = Directory.CreateDirectory(Path.Combine(car.RootPath, "data"));
        File.WriteAllText(Path.Combine(data.FullName, "car.ini"), $"[BASIC]\nTOTALMASS={totalMass}");
        var result = new ServerConfigurationRenderer().Render(factory.CreatePreset(), catalog with { Cars = [car] });
        Assert.That(result.ExtraConfiguration, Does.Contain($"        MassKg: {expected}"));
    }

    [TestCase("1", "1.54", "1.54", "14.71")]
    [TestCase("1", "NaN", "1.0", "14.71")]
    [TestCase("1", "0.2", "1.0", "14.71")]
    [TestCase("1", "20", "1.0", "14.71")]
    [TestCase("2", "1.54", "1.0", "8.5")]
    [TestCase("invalid", "1.54", "1.0", "8.5")]
    public void Render_UsesDefaultCompoundAndWeakerAxlePerDirection(
        string index, string rearGrip, string expectedGrip, string expectedBraking)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var catalog = factory.Scan();
        var data = Directory.CreateDirectory(Path.Combine(catalog.Cars.Single().RootPath, "data"));
        File.WriteAllText(Path.Combine(data.FullName, "tyres.ini"), $"""
            [COMPOUND_DEFAULT]
            INDEX={index}
            [FRONT]
            DY_REF=1.8
            DX_REF=1.8
            [REAR]
            DY_REF=1.8
            DX_REF=1.8
            [FRONT_1]
            DY_REF=1.6
            DX_REF=1.5
            [REAR_1]
            DY_REF={rearGrip}
            DX_REF=1.6
            """);
        var yaml = new ServerConfigurationRenderer().Render(factory.CreatePreset(), catalog).ExtraConfiguration;
        Assert.That(yaml, Does.Contain("        LateralGripG: " + expectedGrip));
        Assert.That(yaml, Does.Contain("        MaxBrakeDeceleration: " + expectedBraking));
    }

    [Test]
    public void Render_PhysicalGridLimitTruncatesOverstatedUiCapacity()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(20, true, "car_one");
        var preset = factory.CreatePreset(12);

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan(), 7);

        Assert.Multiple(() =>
        {
            Assert.That(rendered.EffectiveGrid, Has.Count.EqualTo(7));
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "MAX_CLIENTS"), Is.EqualTo("7"));
            Assert.That(rendered.EntryList.Sections.Count(section => section.Name.StartsWith("CAR_", StringComparison.Ordinal)), Is.EqualTo(7));
        });
    }

    [Test]
    public void Render_TrimsLastEntriesToPitCapacityAndKeepsMixedModels()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(2, true, "car_one", "car_two");
        var preset = factory.CreatePreset(3);

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.EffectiveGrid, Has.Count.EqualTo(2));
            Assert.That(rendered.Cars.Select(car => car.Id), Is.EquivalentTo(new[] { "car_one", "car_two" }));
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "MAX_CLIENTS"), Is.EqualTo("2"));
            Assert.That(rendered.EntryList.Get("CAR_0", "MODEL"), Is.EqualTo("car_one"));
            Assert.That(rendered.EntryList.Get("CAR_1", "MODEL"), Is.EqualTo("car_two"));
            Assert.That(rendered.EntryList.Get("CAR_0", "AI"), Is.EqualTo("auto"));
        });
    }

    [Test]
    public void Render_DisablingBotsMakesEveryEntryHumanOnlyWithoutChangingPresetModes()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset(2, false);
        preset.Grid[0].Mode = SlotMode.Fixed;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.EntryList.Get("CAR_0", "AI"), Is.EqualTo("none"));
            Assert.That(rendered.EntryList.Get("CAR_1", "AI"), Is.EqualTo("none"));
            Assert.That(preset.Grid[0].Mode, Is.EqualTo(SlotMode.Fixed));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("EnableAi: false"));
        });
    }

    [Test]
    public void Render_MissingWeatherSelectionFallsBackToInstalledClearWeather()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Conditions.WeatherId = null!;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.That(rendered.ServerConfiguration.Get("WEATHER_0", "GRAPHICS"), Is.EqualTo("3_clear"));
    }

    [Test]
    public void Render_TimeOfDayHourWritesEquivalentAssettoCorsaSunAngle()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Conditions.TimeOfDayHour = 18;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(preset.Conditions.SunAngleDegrees, Is.EqualTo(80));
            Assert.That(preset.Conditions.TimeOfDayHour, Is.EqualTo(18));
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "SUN_ANGLE"), Is.EqualTo("80"));
        });
    }

    [Test]
    public void Render_PlayerJoinSlotSelectionIsWrittenToRaceConfiguration()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Bots.JoinSlotSelection = PlayerJoinSlotSelection.Last;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.That(rendered.ExtraConfiguration,
            Does.Contain("    JoinSlotSelection: Last"));
    }

    [Test]
    public void Render_ParodyDriverNameToggleIsWrittenToAiConfiguration()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Bots.UseParodyNames = true;
        preset.Bots.NamePrefix = "Custom";

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("  UseParodyNames: true"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("  NamePrefix: \"Custom\""));
        });
    }

    [Test]
    public void Render_RacecraftVarianceAndPerSlotOverridesAreWritten()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Bots.DifficultyVariancePercent = 22;
        preset.Bots.AggressionVariancePercent = 35;
        preset.Grid[0].Difficulty = 0.91;
        preset.Grid[0].Aggression = 0.73;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("    DifficultyVariancePercent: 22"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("    AggressionVariancePercent: 35"));
            Assert.That(rendered.EntryList.Get("CAR_0", "AI_DIFFICULTY"), Is.EqualTo("0.91"));
            Assert.That(rendered.EntryList.Get("CAR_0", "AI_AGGRESSION"), Is.EqualTo("0.73"));
            Assert.That(rendered.EntryList.Get("CAR_1", "AI_DIFFICULTY"), Is.EqualTo("-1"));
            Assert.That(rendered.EntryList.Get("CAR_1", "AI_AGGRESSION"), Is.EqualTo("-1"));
        });
    }

    [Test]
    public void Render_SpectatorsAreAppendedWithoutConsumingPhysicalGridSlots()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(2, true, "race_car", "camera_car");
        var preset = factory.CreatePreset(4);
        preset.Sessions.ReverseGrid = true;
        preset.Grid[0].CarId = "camera_car";
        preset.Grid[0].Mode = SlotMode.Spectator;
        preset.Grid[1].CarId = "race_car";
        preset.Grid[1].Mode = SlotMode.Auto;
        preset.Grid[2].CarId = "race_car";
        preset.Grid[2].Mode = SlotMode.None;
        preset.Grid[3].CarId = "camera_car";
        preset.Grid[3].Mode = SlotMode.Spectator;

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.EffectiveGrid.Select(slot => slot.Mode),
                Is.EqualTo(new[] { SlotMode.Auto, SlotMode.None, SlotMode.Spectator, SlotMode.Spectator }));
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "MAX_CLIENTS"), Is.EqualTo("4"));
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "REVERSED_GRID_RACE_POSITIONS"), Is.EqualTo("2"));
            Assert.That(rendered.EntryList.Get("CAR_0", "SPECTATOR_MODE"), Is.EqualTo("0"));
            Assert.That(rendered.EntryList.Get("CAR_2", "SPECTATOR_MODE"), Is.EqualTo("1"));
            Assert.That(rendered.EntryList.Get("CAR_2", "AI"), Is.EqualTo("none"));
            Assert.That(rendered.Cars.Select(car => car.Id), Is.EquivalentTo(new[] { "race_car", "camera_car" }));
            Assert.That(rendered.RacingCars.Select(car => car.Id), Is.EqualTo(new[] { "race_car" }));
        });
    }

    [Test]
    public void Render_FpsUsesCarrierRolesLongPracticeAndAuthoritativeConfiguration()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, "carrier", "unused_car");
        var preset = factory.CreatePreset(4);
        preset.Mode = EventMode.Fps;
        preset.Fps.CarrierCarId = "carrier";
        preset.Fps.TimeLimitMinutes = 10;
        preset.Fps.KillLimit = 20;
        preset.Fps.Theme = FpsVisualTheme.Modern;
        preset.Fps.MatchType = FpsMatchType.HardcoreTeamDeathmatch;
        preset.Fps.HeadshotsOnly = true;
        preset.Fps.InfiniteSprint = true;
        preset.Fps.DisableHealthRegeneration = true;
        preset.Fps.StartWithBotsOnly = true;
        preset.Fps.Loadouts.HumanDefault.FieldUpgrade = FpsFieldUpgrade.DeadSilence;
        preset.Fps.Loadouts.HumanDefault.Perks = [FpsPerk.Ninja, FpsPerk.Vision, FpsPerk.GearHead];
        preset.Fps.Arena = Arena();
        preset.Grid[0].Mode = SlotMode.Auto;
        preset.Grid[1].Mode = SlotMode.Fixed;
        preset.Grid[2].Mode = SlotMode.None;
        preset.Grid[3].Mode = SlotMode.Spectator;
        preset.Grid[0].FpsTeam = FpsTeamAssignment.Team1;
        preset.Grid[1].FpsTeam = FpsTeamAssignment.Team2;
        foreach (var slot in preset.Grid) slot.CarId = "unused_car";

        var rendered = new ServerConfigurationRenderer().Render(preset, factory.Scan());

        Assert.Multiple(() =>
        {
            Assert.That(rendered.ServerConfiguration.Get("SERVER", "CLIENT_SEND_INTERVAL_HZ"), Is.EqualTo("60"));
            Assert.That(rendered.ServerConfiguration.Get("PRACTICE", "INFINITE"), Is.EqualTo("1"));
            Assert.That(rendered.ServerConfiguration.Sections.Any(section => section.Name == "RACE"), Is.False);
            Assert.That(rendered.EffectiveGrid.Select(slot => slot.CarId), Is.All.EqualTo("carrier"));
            Assert.That(rendered.EntryList.Get("CAR_0", "FPS_ROLE"), Is.EqualTo("Auto"));
            Assert.That(rendered.EntryList.Get("CAR_1", "FPS_ROLE"), Is.EqualTo("Bot"));
            Assert.That(rendered.EntryList.Get("CAR_2", "FPS_ROLE"), Is.EqualTo("Human"));
            Assert.That(rendered.EntryList.Get("CAR_3", "FPS_ROLE"), Is.EqualTo("Spectator"));
            Assert.That(rendered.EntryList.Get("CAR_0", "FPS_TEAM"), Is.EqualTo("Team1"));
            Assert.That(rendered.EntryList.Get("CAR_1", "FPS_TEAM"), Is.EqualTo("Team2"));
            Assert.That(rendered.EntryList.Get("CAR_0", "AI"), Is.EqualTo("none"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("MinimumCSPVersion: 4053"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("Fps:"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  Theme: Modern"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("  MatchType: HardcoreTeamDeathmatch"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  HeadshotsOnly: true"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  InfiniteSprint: true"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("  DisableHealthRegeneration: true"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("  StartWithBotsOnly: true"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("  KillLimit: 20"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("    AllowedMainWeapons: [AssaultRifle, CompactSmg]"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("AllowedFieldUpgrades: [MunitionsBox, DeadSilence, TrophySystem]"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("FieldUpgrade: DeadSilence"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("Perks: [Ninja, Vision, GearHead]"));
            Assert.That(rendered.ExtraConfiguration,
                Does.Contain("      SecondaryWeapon: Colt1911"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("    GeometryPath: fps-arena-geometry.bin"));
            Assert.That(rendered.ExtraConfiguration, Does.Contain("    NavigationPath: fps-arena-navigation.bin"));
        });

        static FpsArenaDefinition Arena() => new()
        {
            TrackId = "test_track",
            BoundsMin = new() { X = -10, Y = -2, Z = -10 },
            BoundsMax = new() { X = 10, Y = 5, Z = 10 },
            SpawnPoints =
            [
                new() { Position = new() { X = -5, Y = 0, Z = 0 } },
                new() { Position = new() { X = 5, Y = 0, Z = 0 } },
            ],
            Navigation = new()
            {
                NodeCount = 64,
                ComponentCount = 1,
                ConnectedSpawnCount = 2,
            },
        };
    }
}
