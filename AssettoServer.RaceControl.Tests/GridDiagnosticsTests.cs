using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Staging;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class GridDiagnosticsTests
{
    [Test]
    public void DuplicateCarsKeepTheirRowsAndOnlyTheEditedRowChanges()
    {
        var grid = RaceControlPreset.CreateDefault("ac", "server").Grid;
        grid[0].DriverName = "Private Driver";
        grid[0].TeamName = "Private Team";
        grid[0].DriverSteamIds.Add("76561198000000001");
        grid[1].SkinId = "01 Race";
        var before = GridDiagnostics.Grid(grid);
        grid[0].CarId = "ktm_xbow_r";
        var after = GridDiagnostics.Grid(grid);

        Assert.That(before, Does.Contain("row=1 car=bmw_m3_e30").And.Contain("row=2 car=bmw_m3_e30"));
        Assert.That(after, Does.Contain("row=1 car=ktm_xbow_r").And.Contain("row=2 car=bmw_m3_e30 skin=\"01 Race\""));
        Assert.That(after, Does.Contain("reserved=True").And.Not.Contain("Private").And.Not.Contain("7656119"));
    }

    [TestCase(@"C:\Users\Private\mod")]
    [TestCase("../../private")]
    [TestCase("car\r\n[forged] restart result=started")]
    [TestCase("car\u2028forged")]
    [TestCase("car?password=secret")]
    [TestCase("steam_76561198000000001")]
    [TestCase("server_192.168.10.5")]
    public void ImportedIdsCannotInjectLinesPathsOrIdentifiers(string id)
    {
        Assert.That(GridDiagnostics.ContentId(id), Is.EqualTo("<redacted>"));
    }

    [Test]
    public async Task EntrySummaryReadsFinalFileAndNeverCopiesDriverDataOrPaths()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, false, "car_a", "car_b");
        var preset = factory.CreatePreset(2, false);
        preset.Grid[0].DriverName = "Private Driver";
        preset.Grid[0].TeamName = "Private Team";
        preset.Grid[0].DriverSteamIds.Add("76561198000000001");
        var stager = new ServerInstanceStager(new RaceControlPaths(factory.DataRoot), new(), new());
        var instance = await stager.StageAsync(preset, factory.Scan());
        var path = Path.Combine(instance.RootPath, "presets", instance.PresetName, "entry_list.ini");
        var summary = GridDiagnostics.EntryList(instance);

        Assert.That(summary, Does.Contain("CAR_0 row=1 model=car_a skin=skin_00 ai=none spectator=False reserved=True"));
        Assert.That(summary, Does.Not.Contain("Private").And.Not.Contain("7656119").And.Not.Contain(factory.Root));

        File.WriteAllText(path, "[CAR_0]\nMODEL=ktm_xbow_r\nSKIN=76561198000000001\nAI=Private\nPASSWORD=Private\n");
        Assert.That(GridDiagnostics.EntryList(instance), Does.Contain("model=ktm_xbow_r skin=<redacted> ai=unknown")
            .And.Not.Contain("Private"));
        File.Delete(path);
        Assert.That(GridDiagnostics.EntryList(instance), Is.EqualTo("result=unavailable error=FileNotFoundException"));
    }

    [Test]
    public void LiveLogDetectsPlayerTakingTheCarAndIgnoresRoutineTelemetry()
    {
        var previous = new LiveRaceSnapshot
        {
            ServerRunning = true,
            Cars = [new() { SessionId = 0, Model = "ktm_xbow_r", IsBot = true }]
        };
        var current = new LiveRaceSnapshot
        {
            ServerRunning = true,
            Cars = [new() { SessionId = 0, Model = "ktm_xbow_r", IsBot = true, SpeedKmh = 75, Name = "Private" }]
        };

        Assert.That(GridDiagnostics.LiveGridChanged(null, current), Is.True);
        Assert.That(GridDiagnostics.LiveGridChanged(previous, current), Is.False);
        current.Cars[0].Model = "bmw_m3_e30";
        Assert.That(GridDiagnostics.LiveGridChanged(previous, current), Is.True);
        current.Cars[0].Model = "ktm_xbow_r";
        current.Cars[0].IsBot = false;
        current.Cars[0].IsConnected = true;
        Assert.That(GridDiagnostics.LiveGridChanged(previous, current), Is.True);
        Assert.That(GridDiagnostics.LiveGrid(current), Is.EqualTo("[CAR_0 model=ktm_xbow_r skin=<none> bot=False connected=True]"));
        current.ServerRunning = false;
        Assert.That(GridDiagnostics.LiveGridChanged(previous, current), Is.False);
    }
}
