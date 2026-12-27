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
    public async Task UnpackedCarStagesAndSharesOnlyReviewedPhysicsWithoutEditingTheInstallation()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, true, "unpacked", "packed");
        string root = Path.Combine(factory.AcRoot, "content", "cars", "unpacked");
        File.Delete(Path.Combine(root, "data.acd"));
        string data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        File.WriteAllText(Path.Combine(data, "car.ini"), "[BASIC]");
        File.WriteAllBytes(Path.Combine(data, "power.lut"), [0, 1, 255]);
        var preset = factory.CreatePreset(bots: false);
        preset.Network.ReviewDownloads = true;
        var catalog = factory.Scan();
        var staged = await Stager(factory).StageAsync(preset, catalog, reviewDownloads: items =>
        {
            var item = items.Single(i => i.Id == "unpacked");
            Assert.That(item.UnpackedPhysics, Is.True);
            return new([item], 1);
        });

        string cars = Path.Combine(staged.RootPath, "content", "cars");
        Assert.That(File.ReadAllBytes(Path.Combine(cars, "unpacked", "data", "power.lut")), Is.EqualTo(new byte[] { 0, 1, 255 }));
        Assert.That(File.Exists(Path.Combine(cars, "unpacked", "data.acd")), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(cars, "packed", "data.acd")), Is.EqualTo("checksum"));
        Assert.That(File.Exists(Path.Combine(root, "data.acd")), Is.False);
        Assert.That(Directory.GetFiles(data), Has.Length.EqualTo(2));
        using var zip = ZipFile.OpenRead(Path.Combine(staged.RootPath, "presets", staged.PresetName, "cm_content", "car-unpacked.zip"));
        Assert.That(zip.GetEntry("content/cars/unpacked/data/car.ini"), Is.Not.Null);
        Assert.That(zip.GetEntry("content/cars/unpacked/data/power.lut")?.Length, Is.EqualTo(3));

        File.WriteAllText(Path.Combine(data, "private.bak"), "private");
        var rendered = new ServerConfigurationRenderer().Render(preset, catalog);
        var downloads = EventDownload.Inspect(factory.AcRoot, rendered, default);
        Assert.That(downloads.Single(item => item.Id == "unpacked").Unavailable, Does.Contain("excluded"));
    }

    [Test]
    public async Task FirstLoadIndexUsesTheSelectedSkinAndIsIncludedOnlyInStagingAndReviewedZip()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(4, true, "custom");
        string car = Path.Combine(factory.AcRoot, "content", "cars", "custom");
        string data = Directory.CreateDirectory(Path.Combine(car, "data")).FullName;
        File.Delete(Path.Combine(car, "data.acd"));
        File.WriteAllText(Path.Combine(data, "car.ini"), "[BASIC]");
        File.WriteAllText(Path.Combine(data, "lods.ini"), "[LOD_0]\nFILE=body.kn5");
        Directory.CreateDirectory(Path.Combine(car, "extension"));
        File.WriteAllText(Path.Combine(car, "extension", "ext_config.ini"),
            "[MODEL_REPLACEMENT_0]\nFILE=body.kn5\nSKINS=skin_00\nHIDE=HIDDEN");
        using (var writer = new BinaryWriter(File.Create(Path.Combine(car, "body.kn5"))))
        {
            writer.Write("sc6969"u8);
            writer.Write(5);
            writer.Write(0); // textures
            writer.Write(0); // materials
            foreach (var (name, children) in new[] { ("ROOT", 2), ("BODY", 1), ("DOOR", 0), ("HIDDEN", 1), ("CHILD", 0) })
            {
                writer.Write(1); // transform
                writer.Write(name.Length);
                writer.Write(System.Text.Encoding.ASCII.GetBytes(name));
                writer.Write(children);
                writer.Write(true);
                writer.Write(new byte[64]);
            }
        }

        var preset = factory.CreatePreset(bots: false);
        preset.Network.ReviewDownloads = true;
        var staged = await Stager(factory).StageAsync(preset, factory.Scan(),
            reviewDownloads: items => new([items.Single(i => i.Id == "custom")], 1));
        const string relative = "content/cars/custom/data/proview_nodes.ini";
        const string expected = "[NODES]\r\nBODY=0\r\n____DOOR=0\r\nSUSP_LF=0\r\nSUSP_RF=0\r\nSUSP_LR=0\r\nSUSP_RR=0\r\n";
        Assert.That(File.Exists(Path.Combine(factory.AcRoot, relative)), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(staged.RootPath, relative)), Is.EqualTo(expected));
        using var zip = ZipFile.OpenRead(Path.Combine(staged.RootPath, "presets", staged.PresetName, "cm_content", "car-custom.zip"));
        using var reader = new StreamReader(zip.GetEntry(relative)!.Open());
        Assert.That(reader.ReadToEnd(), Is.EqualTo(expected));
    }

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
