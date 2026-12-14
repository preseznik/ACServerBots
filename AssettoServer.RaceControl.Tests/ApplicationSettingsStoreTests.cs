using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Storage;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class ApplicationSettingsStoreTests
{
    [Test]
    public void Upgrade_KeepsLegacyAndOffersNewThemesOncePerNewVersion()
    {
        using var factory = new TestContentFactory();
        var store = new ApplicationSettingsStore(new RaceControlPaths(factory.DataRoot));
        Directory.CreateDirectory(factory.DataRoot);
        File.WriteAllText(store.SettingsPath, """{"Theme":"System","LastPageIndex":4}""");
        var settings = store.Load();
        Assert.That(settings.InterfaceTheme, Is.EqualTo(LauncherTheme.Legacy));
        Assert.That(settings.Theme, Is.EqualTo(AppThemeMode.System));
        Assert.That(settings.LastPageIndex, Is.EqualTo(4));
        Assert.That(settings.RecordInterfaceLaunch("0.1.13"), Is.True);
        store.Save(settings);
        settings = store.Load();
        Assert.That(settings.RecordInterfaceLaunch("0.1.13"), Is.False);
        Assert.That(settings.RecordInterfaceLaunch("0.1.12"), Is.False);
        Assert.That(settings.RecordInterfaceLaunch("0.1.14"), Is.True);
        settings.InterfaceTheme = LauncherTheme.PitWall;
        Assert.That(settings.RecordInterfaceLaunch("0.1.15"), Is.False);
        settings.InterfaceTheme = LauncherTheme.Legacy;
        Assert.That(settings.RecordInterfaceLaunch("0.1.15"), Is.False);
        Assert.That(settings.RecordInterfaceLaunch("0.1.16"), Is.True);
    }

    [Test]
    public void FreshInstallAndCapturedDefaults_DoNotCarryInterfaceHistory()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot, factory.Root);
        var settings = new ApplicationSettingsStore(paths).Load();
        Assert.That(settings.InterfaceTheme, Is.EqualTo(LauncherTheme.PitWall));
        Assert.That(settings.RecordInterfaceLaunch("0.1.13"), Is.False);
        settings.InterfaceTheme = LauncherTheme.NightStint;
        var store = new ApplicationSettingsStore(paths);
        store.Save(settings);
        Assert.That(store.Load().InterfaceTheme, Is.EqualTo(LauncherTheme.NightStint));
        settings.FavoriteCircuits.Add("imola");
        settings.RememberCircuit("spa");
        var defaults = ReleaseDefaults.SanitizeSettings(settings);
        Assert.That(defaults.LastInterfaceVersion, Is.Empty);
        Assert.That(defaults.RecentCircuits, Is.Empty);
        Assert.That(defaults.FavoriteCircuits, Is.Empty);
        Assert.That(defaults.InterfaceTheme, Is.EqualTo(LauncherTheme.PitWall));
    }

    [Test]
    public void BrowserPreferences_RoundTripWithoutAliasingOrDuplicateLayouts()
    {
        using var factory = new TestContentFactory();
        var store = new ApplicationSettingsStore(new RaceControlPaths(factory.DataRoot));
        var settings = new ApplicationSettings { InterfaceTheme = LauncherTheme.Works, CircuitLayout = CircuitView.Tiles };
        settings.FavoriteCircuits.Add("ring/gp");
        for (int i = 0; i < 12; i++) settings.RememberCircuit($"track/{i}");
        settings.RememberCircuit("TRACK/2");
        var copy = settings.Copy();
        copy.RecentCircuits.Clear();
        copy.FavoriteCircuits.Clear();
        store.Save(settings);
        var loaded = store.Load();
        Assert.That(loaded.InterfaceTheme, Is.EqualTo(LauncherTheme.Works));
        Assert.That(loaded.CircuitLayout, Is.EqualTo(CircuitView.Tiles));
        Assert.That(loaded.FavoriteCircuits, Is.EqualTo(new[] { "ring/gp" }));
        Assert.That(loaded.RecentCircuits, Has.Count.EqualTo(10));
        Assert.That(loaded.RecentCircuits[0], Is.EqualTo("TRACK/2"));
        Assert.That(loaded.RecentCircuits, Does.Not.Contain("track/2"));
    }

    [Test]
    public void SaveAndLoad_RoundTripsThemeAndStartupPreferences()
    {
        using var factory = new TestContentFactory();
        var store = new ApplicationSettingsStore(new RaceControlPaths(factory.DataRoot));
        var settings = new ApplicationSettings
        {
            Theme = AppThemeMode.Light,
            LoadMostRecentPresetOnStartup = true,
            RememberLastPage = true,
            LastPageIndex = 4,
            ConfirmBeforeStoppingServerOnExit = false,
            CompactGridRows = true,
            CheckForUpdatesOnStartup = false,
            IncludePreviewUpdates = true,
            AdvancedDiagnosticLogging = true,
            AssettoCorsaRoot = @"C:\Games\Assetto Corsa",
            ServerPayloadPath = @"C:\Servers\AssettoServer",
            LastFpsTrackId = "bo2_nuketown_2020",
            LastFpsTrackLayoutId = "night",
            WebUiEnabled = true,
            WebUiBindAddress = "192.168.1.25",
            WebUiPort = 8872,
        };

        store.Save(settings);
        var loaded = store.Load();

        Assert.Multiple(() =>
        {
            Assert.That(loaded.Theme, Is.EqualTo(AppThemeMode.Light));
            Assert.That(loaded.LoadMostRecentPresetOnStartup, Is.True);
            Assert.That(loaded.LastPageIndex, Is.EqualTo(4));
            Assert.That(loaded.ConfirmBeforeStoppingServerOnExit, Is.False);
            Assert.That(loaded.CompactGridRows, Is.True);
            Assert.That(loaded.CheckForUpdatesOnStartup, Is.False);
            Assert.That(loaded.IncludePreviewUpdates, Is.True);
            Assert.That(loaded.AdvancedDiagnosticLogging, Is.True);
            Assert.That(loaded.AssettoCorsaRoot, Is.EqualTo(@"C:\Games\Assetto Corsa"));
            Assert.That(loaded.ServerPayloadPath, Is.EqualTo(@"C:\Servers\AssettoServer"));
            Assert.That(loaded.LastFpsTrackId, Is.EqualTo("bo2_nuketown_2020"));
            Assert.That(loaded.LastFpsTrackLayoutId, Is.EqualTo("night"));
            Assert.That(loaded.WebUiEnabled, Is.True);
            Assert.That(loaded.WebUiBindAddress, Is.EqualTo("192.168.1.25"));
            Assert.That(loaded.WebUiPort, Is.EqualTo(8872));
        });
    }

    [Test]
    public void Defaults_EnableLoopbackWebGui()
    {
        using var factory = new TestContentFactory();
        var store = new ApplicationSettingsStore(new RaceControlPaths(factory.DataRoot));

        var loaded = store.Load();

        Assert.Multiple(() =>
        {
            Assert.That(loaded.WebUiEnabled, Is.True);
            Assert.That(loaded.WebUiBindAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(loaded.WebUiPort, Is.EqualTo(8772));
            Assert.That(loaded.AdvancedDiagnosticLogging, Is.False);
        });
    }
}
