using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class RaceStartRequirementTests
{
    private const string Alice = "76561198000000001";
    private const string Bob = "76561198000000002";
    private const string Carol = "76561198000000003";

    [Test]
    public void RegistrationRosterIsDeduplicatedAndRenderedWithItsCount()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Sessions.ExpectedPlayers = ExpectedPlayersMode.Registered;
        var requirement = RaceStartRequirement.Resolve(preset, [Alice, Alice, Bob]);

        string configuration = new ServerConfigurationRenderer().Render(preset, factory.Scan(),
            startRequirement: requirement).ExtraConfiguration;

        Assert.That(configuration, Does.Contain("RequiredRacePlayers: 2")
            .And.Contain($"RegisteredRaceDrivers: [{Alice}, {Bob}]")
            .And.Contain("RestartSessionOnFirstHumanConnect: false"));
    }

    [Test]
    public void RegistrationModeRejectsAFullGridThatCannotSeatItsRoster()
    {
        var preset = new RaceControlPreset();
        preset.Sessions.ExpectedPlayers = ExpectedPlayersMode.Registered;
        preset.Grid = [new() { DriverSteamIds = [Alice, Bob] }, new() { DriverSteamIds = [Carol] }];

        Assert.That(RaceStartRequirement.Resolve(preset, [Alice, Bob]).Validate(preset, preset.Grid),
            Does.Contain("cannot seat all registered drivers"));
        preset.Grid[1].DriverSteamIds.Clear();
        Assert.That(RaceStartRequirement.Resolve(preset, [Alice, Bob]).Validate(preset, preset.Grid), Is.Null);
        Assert.That(RaceStartRequirement.Resolve(preset).Validate(preset, preset.Grid), Does.Contain("No players registered"));
    }

    [Test]
    public void ManualCountRejectsARequirementGreaterThanThePhysicalGrid()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(6);
        var preset = factory.CreatePreset();
        preset.Grid.Add(new GridSlotPreset { CarId = preset.Grid[0].CarId, Mode = SlotMode.Auto });
        preset.Sessions.ExpectedPlayers = ExpectedPlayersMode.Manual;
        preset.Sessions.ManualPlayerCount = 3;
        var catalog = factory.Scan();

        Assert.That(() => new ServerConfigurationRenderer().Render(preset, catalog, physicalGridSlotLimit: 2),
            Throws.InvalidOperationException.With.Message.Contains("This grid stages 2"));
    }

    [Test]
    public void ManualCountExcludesSpectatorsAndUnreservedFixedBots()
    {
        var preset = new RaceControlPreset();
        preset.Bots.Enabled = true;
        preset.Sessions.ExpectedPlayers = ExpectedPlayersMode.Manual;
        preset.Grid = [new() { Mode = SlotMode.Auto }, new() { Mode = SlotMode.Fixed }, new() { Mode = SlotMode.Spectator }];

        Assert.That(RaceStartRequirement.Resolve(preset).Validate(preset, preset.Grid), Does.Contain("This grid stages 1"));
        preset.Grid[1].DriverSteamIds = [Alice];
        Assert.That(RaceStartRequirement.Resolve(preset).Validate(preset, preset.Grid), Is.Null);
    }
}
