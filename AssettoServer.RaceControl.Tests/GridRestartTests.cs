using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class GridRestartTests
{
    [Test]
    public void RestartOnlyUsesGridEditsFromTheRunningEvent()
    {
        var editor = RaceControlPreset.CreateDefault("ac", "server");
        var staged = editor.ForStaging();
        editor.Network.Hosting = HostingMode.Public;
        editor.TrackId = "other_track";
        editor.Sessions.RaceLaps++;
        editor.Bots.Enabled = false;
        Assert.That(staged.ForGridRestart(editor), Is.Null);

        editor.Grid[1].DriverSteamIds.Add("76561198000000001");
        var changed = staged.ForGridRestart(editor)!;
        Assert.That(changed.Grid[1].DriverSteamIds, Is.EqualTo(editor.Grid[1].DriverSteamIds));
        Assert.That(changed.Network.Hosting, Is.EqualTo(HostingMode.Lan));
        Assert.That(changed.TrackId, Is.EqualTo("magione"));
        Assert.That(changed.Sessions.RaceLaps, Is.EqualTo(editor.Sessions.RaceLaps - 1));
        Assert.That(changed.Bots.Enabled, Is.True);
        Assert.That(changed.ForGridRestart(editor), Is.Null);

        editor.Grid.Reverse();
        Assert.That(changed.ForGridRestart(editor)!.Grid[0].DriverSteamIds, Has.Count.EqualTo(1));
        editor.Grid.Reverse();
        editor.Sessions.ExpectedPlayers = ExpectedPlayersMode.Manual;
        Assert.That(changed.ForGridRestart(editor)!.Sessions.ExpectedPlayers, Is.EqualTo(ExpectedPlayersMode.Manual));
        editor.Id = Guid.NewGuid();
        Assert.That(changed.ForGridRestart(editor), Is.Null);
    }

    [Test]
    public async Task ChangedGridReplacesEntriesChecksumsAndLiveSlotMappingAfterPreparation()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, false, "car_a", "car_b", "car_c");
        var paths = new RaceControlPaths(factory.DataRoot);
        var stager = new ServerInstanceStager(paths, new(), new());
        var editor = factory.CreatePreset(2, false);
        var original = editor.ForStaging();
        var catalog = factory.Scan();
        var active = await stager.StageAsync(original, catalog);
        string entries = Path.Combine(active.RootPath, "presets", active.PresetName, "entry_list.ini");
        editor.Grid[1].CarId = "car_c";
        editor.Grid[1].BallastKg = 15;
        editor.Grid.Insert(0, new GridSlotPreset { Mode = SlotMode.Spectator, CarId = "car_a" });
        int stops = 0;
        var updated = await stager.StageAsync(original.ForGridRestart(editor)!, catalog, stopBeforeReplace: () =>
        {
            Assert.That(IniDocument.Load(entries).Get("CAR_1", "MODEL"), Is.EqualTo("car_b"));
            stops++;
            return Task.CompletedTask;
        });

        Assert.That(stops, Is.EqualTo(1));
        Assert.That(updated.RootPath, Is.EqualTo(active.RootPath));
        Assert.That(updated.ExecutablePath, Is.EqualTo(active.ExecutablePath));
        Assert.That(updated.ShutdownFilePath, Is.EqualTo(active.ShutdownFilePath));
        Assert.That(updated.SourceSlotIndexes, Is.EqualTo(new[] { 1, 2, 0 }));
        var summary = GridDiagnostics.EntryList(updated);
        Assert.That(summary, Does.Contain("CAR_0 row=2 model=car_a").And.Contain("CAR_1 row=3 model=car_c")
            .And.Contain("CAR_2 row=1 model=car_a").And.Not.Contain("car_b"));
        Assert.That(IniDocument.Load(entries).Get("CAR_1", "MODEL"), Is.EqualTo("car_c"));
        Assert.That(IniDocument.Load(entries).Get("CAR_1", "BALLAST"), Is.EqualTo("15"));
        Assert.That(File.Exists(Path.Combine(active.RootPath, "content", "cars", "car_c", "data.acd")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(active.RootPath, "content", "cars", "car_b")), Is.False);
        Assert.That(Directory.GetDirectories(paths.HistoryDirectory), Has.Length.EqualTo(1));
    }

    [Test]
    public async Task CancelledDownloadReviewKeepsTheOriginalServerRunning()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, false, "car_a", "car_b");
        var paths = new RaceControlPaths(factory.DataRoot);
        var stager = new ServerInstanceStager(paths, new(), new());
        var editor = factory.CreatePreset(2, false);
        editor.Network.ReviewDownloads = true;
        var catalog = factory.Scan();
        var original = editor.ForStaging();
        var active = await stager.StageAsync(original, catalog);
        editor.Grid[1].CarId = "car_a";
        bool stopped = false;
        Assert.ThrowsAsync<OperationCanceledException>(() => stager.StageAsync(original.ForGridRestart(editor)!, catalog,
            reviewDownloads: _ => throw new OperationCanceledException(),
            stopBeforeReplace: () => { stopped = true; return Task.CompletedTask; }));
        Assert.That(stopped, Is.False);
        Assert.That(Directory.GetDirectories(paths.InstancesDirectory), Is.EqualTo(new[] { active.RootPath }));
        Assert.That(Directory.GetDirectories(paths.HistoryDirectory), Is.Empty);
        Assert.That(File.Exists(Path.Combine(active.RootPath, "content", "cars", "car_b", "data.acd")), Is.True);
    }
}
