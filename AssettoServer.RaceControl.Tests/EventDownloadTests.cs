using System.IO.Compression;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using AssettoServer.RaceControl.Core.Validation;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class EventDownloadTests
{
    private static ServerInstanceStager Stager(TestContentFactory factory) =>
        new(new RaceControlPaths(factory.DataRoot), new RaceControlValidator(), new ServerConfigurationRenderer());

    [Test]
    public async Task OptInPackagesOnlyReviewedEventModsOnceInInstallableZipRoots()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, true, "car_a", "car_b", "car_c");
        var preset = factory.CreatePreset(4, false);
        preset.Network.JoinPassword = "secret";
        preset.Network.ReviewDownloads = true;
        var catalog = factory.Scan();
        var car = catalog.Cars.Single(c => c.Id == "car_a");
        File.WriteAllText(Path.Combine(car.RootPath, "ui", "ui_car.json"), """{"name":"Car A","version":"1.0"}""");
        File.WriteAllText(Path.Combine(car.RootPath, "private.txt"), "not part of the mod");
        File.WriteAllText(Path.Combine(car.RootPath, "installer.exe"), "");
        File.WriteAllText(Path.Combine(car.RootPath, "backup.zip"), "");
        Directory.CreateDirectory(Path.Combine(car.RootPath, "backup"));
        File.WriteAllText(Path.Combine(car.RootPath, "backup", "settings.json"), "private");
        File.WriteAllText(Path.Combine(car.RootPath, "car.kn5"), "model");
        Directory.CreateDirectory(Path.Combine(car.RootPath, "data"));
        File.WriteAllText(Path.Combine(car.RootPath, "data", "car.ini"), "unpacked");
        File.WriteAllText(catalog.Tracks.Single().UiPath!, """{"name":"Test","version":"2.1"}""");

        var staged = await Stager(factory).StageAsync(preset, catalog, reviewDownloads: items =>
        {
            Assert.That(items.Select(item => item.Id), Is.EqualTo(new[] { "test_track", "car_a", "car_b", "car_c" }));
            return new(items.Where(item => item.Id is "test_track" or "car_a").ToArray(), 2);
        });

        string dir = Path.Combine(staged.RootPath, "presets", staged.PresetName);
        Assert.That(staged.DownloadSummary, Does.Contain("2 ZIP").And.Contain("2 MiB/s"));
        string content = Path.Combine(dir, "cm_content");
        string manifest = File.ReadAllText(Path.Combine(content, "content.json"));
        Assert.That(manifest, Does.Not.Contain("secret").And.Not.Contain(factory.Root));
        using var doc = JsonDocument.Parse(manifest);
        var cars = doc.RootElement.GetProperty("cars");
        Assert.That(cars.EnumerateObject().Single().Name, Is.EqualTo("car_a"));
        var carEntry = cars.GetProperty("car_a");
        var trackEntry = doc.RootElement.GetProperty("track");
        Assert.That(carEntry.GetProperty("version").GetString(), Is.EqualTo("1.0"));
        Assert.That(trackEntry.GetProperty("version").GetString(), Is.EqualTo("2.1"));
        Assert.That(Directory.GetFiles(content, "*.zip"), Has.Length.EqualTo(2));
        using var carZip = ZipFile.OpenRead(Path.Combine(staged.RootPath, carEntry.GetProperty("file").GetString()!));
        Assert.That(carZip.Entries.Select(e => e.FullName), Is.EquivalentTo(new[]
        {
            "content/cars/car_a/ui/ui_car.json", "content/cars/car_a/skins/skin_00/ui_skin.json",
            "content/cars/car_a/skins/skin_00/preview.jpg", "content/cars/car_a/car.kn5",
            "content/cars/car_a/collider.kn5", "content/cars/car_a/data.acd"
        }));
        using var trackZip = ZipFile.OpenRead(Path.Combine(staged.RootPath, trackEntry.GetProperty("file").GetString()!));
        Assert.That(trackZip.GetEntry("content/tracks/test_track/track.kn5"), Is.Not.Null);
        using var wrapper = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "cm_wrapper_params.json")));
        Assert.That(wrapper.RootElement.GetProperty("downloadPasswordOnly").GetBoolean(), Is.True);
        Assert.That(wrapper.RootElement.GetProperty("downloadSpeedLimit").GetInt64(), Is.EqualTo(2097152));
        Assert.That(File.ReadAllText(Path.Combine(dir, "extra_cfg.yml")), Does.Contain("EnableServerDetails: true"));
    }

    [Test]
    public async Task SharingRequiresFreshConsentAndCannotLeakThroughPayloadOrSimulation()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        string source = Path.Combine(factory.PayloadRoot, "presets", ServerInstanceStager.PresetName);
        Directory.CreateDirectory(Path.Combine(source, "cm_content"));
        File.WriteAllText(Path.Combine(source, "cm_content", "content.json"), "stale");
        File.WriteAllText(Path.Combine(source, "cm_wrapper_params.json"), "stale");
        var preset = factory.CreatePreset(bots: false);
        var catalog = factory.Scan();
        var stager = Stager(factory);
        var staged = await stager.StageAsync(preset, catalog, reviewDownloads: _ => throw new AssertionException("Off"));
        string dir = Path.Combine(staged.RootPath, "presets", staged.PresetName);
        string manifest = Path.Combine(dir, "cm_content", "content.json");
        Assert.That(File.Exists(manifest), Is.False);
        Assert.That(File.Exists(Path.Combine(dir, "cm_wrapper_params.json")), Is.False);
        preset.Network.ReviewDownloads = true;
        await stager.StageAsync(preset, catalog, reviewDownloads: items => new([items[0]], 0));
        Assert.That(File.ReadAllText(manifest), Does.Not.Contain("cars").And.Not.Contain("version"));
        await stager.StageAsync(preset, catalog, reviewDownloads: _ => null);
        Assert.That(File.Exists(manifest), Is.False);
        await stager.StageAsync(preset, catalog);
        Assert.That(File.Exists(manifest), Is.False);
        Assert.That(preset.ForStaging(forceLan: true).Network.ReviewDownloads, Is.False);
        preset.Mode = EventMode.Fps;
        Assert.That(preset.ForStaging().Network.ReviewDownloads, Is.False);
    }

    [Test]
    public void StockCarsAndContentOutsideTheInstallationCannotBeSelected()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, true, "bmw_m3_e30", "ks_ferrari_f2004", "mod");
        var preset = factory.CreatePreset(3, false);
        var catalog = factory.Scan();
        var rendered = new ServerConfigurationRenderer().Render(preset, catalog);
        var other = rendered.Track with { RootPath = factory.PayloadRoot };
        var items = EventDownload.Inspect(factory.AcRoot, rendered with { Track = other }, default);
        Assert.That(items.Count, Is.EqualTo(4));
        Assert.That(items.Where(item => item.Id != "mod").All(item => item.Unavailable != null), Is.True);
        preset.Network.ReviewDownloads = true;
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Stager(factory).StageAsync(preset, catalog, reviewDownloads: all => new(all, 1)));
    }

    [Test]
    public void ReviewUsesFinalGridAndChangedFilesCannotBePublished()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, true, "a", "b", "c");
        var preset = factory.CreatePreset(3, false);
        var catalog = factory.Scan();
        var reduced = new ServerConfigurationRenderer().Render(preset, catalog, 2);
        var offered = EventDownload.Inspect(factory.AcRoot, reduced, default);
        Assert.That(offered.Select(i => i.Id), Is.EqualTo(new[] { "test_track", "a", "b" }));
        preset.Network.ReviewDownloads = true;
        Assert.ThrowsAsync<IOException>(async () =>
            await Stager(factory).StageAsync(preset, catalog, reviewDownloads: items =>
            {
                File.AppendAllText(catalog.Tracks.Single().UiPath!, "changed");
                return new([items[0]], 1);
            }));
        Assert.That(Directory.EnumerateFiles(factory.DataRoot, "content.json", SearchOption.AllDirectories), Is.Empty);
    }
}
