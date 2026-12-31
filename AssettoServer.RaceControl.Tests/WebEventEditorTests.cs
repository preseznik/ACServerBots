using System.IO.Compression;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

[TestFixture]
public sealed class WebEventEditorTests
{
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, true)]
    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    [TestCase(true, true, true)]
    public void SelectedSessionsSurviveSaveApplyAndContentManager(bool practice, bool qualifying, bool race)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        if (!race) host.Preset.Sessions.ExpectedPlayers = ExpectedPlayersMode.Registered;
        var draft = WebRace.From(host.Preset) with
        {
            PracticeEnabled = practice, QualifyingEnabled = qualifying, RaceEnabled = race,
            Practice = 17, Qualifying = 9, Laps = 5, RaceOverTimeSeconds = 120, ResultScreenSeconds = 13
        };
        var id = editor.Save(host, new(null, host.Revision, false, draft), _ => []);
        var saved = JsonSerializer.SerializeToElement(editor.Describe(host, id));
        var active = editor.ForActivation(host, new(id, saved.GetProperty("revision").GetString()!, host.Revision), _ => []);
        var reopened = WebRace.From(active);
        Assert.That((reopened.RaceOverTimeSeconds, reopened.ResultScreenSeconds), Is.EqualTo((120, 13)));
        Assert.That((reopened.Practice, reopened.Qualifying, reopened.Laps), Is.EqualTo((17, 9, 5)));
        Assert.That((reopened.PracticeEnabled, reopened.QualifyingEnabled, reopened.RaceEnabled),
            Is.EqualTo((practice, qualifying, race)));
        var renderer = new ServerConfigurationRenderer();
        var rendered = renderer.Render(active, host.Catalog);
        var ini = rendered.ServerConfiguration;
        Assert.That(ini.Get("SERVER", "RACE_OVER_TIME"), Is.EqualTo("120"));
        Assert.That(ini.Get("SERVER", "RESULT_SCREEN_TIME"), Is.EqualTo("13"));
        Assert.That(ini.Get("PRACTICE", "TIME"), Is.EqualTo(practice ? "17" : null));
        Assert.That(ini.Get("QUALIFY", "TIME"), Is.EqualTo(qualifying ? "9" : null));
        Assert.That(ini.Get("RACE", "LAPS"), Is.EqualTo(race ? "5" : null));
        Assert.That(rendered.ExtraConfiguration, Does.Not.Contain("RequiredRacePlayers:"));
        Assert.That(rendered.ExtraConfiguration, Does.Contain("AllowMidRaceBotTakeover: " + (race ? "true" : "false")));
        var cm = new CmPresetService();
        cm.ExportNew(active, host.Catalog, renderer);
        var imported = cm.Import(cm.List(files.AcRoot).Single(), files.AcRoot, files.PayloadRoot).Sessions;
        Assert.That((imported.RaceOverTimeSeconds, imported.ResultScreenSeconds), Is.EqualTo((120, 13)));
        Assert.That((imported.PracticeEnabled, imported.QualifyingEnabled, imported.RaceEnabled),
            Is.EqualTo((practice, qualifying, race)));
    }

    [Test]
    public void TimerChangesArePerPresetAndOmittedFieldsKeepSavedValues()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        new PresetStore(paths).Save(host.Preset);
        var original = WebRace.From(host.Preset);
        var draft = original with { RaceOverTimeSeconds = 0, ResultScreenSeconds = 1 };
        var id = editor.Save(host, new(host.Preset.Id, host.Revision, false, draft), _ => []);
        var revision = JsonSerializer.SerializeToElement(editor.Describe(host, id)).GetProperty("revision").GetString()!;
        Assert.That(revision, Is.Not.EqualTo(host.Revision));
        var legacy = original with { RaceOverTimeSeconds = null, ResultScreenSeconds = null };
        editor.Save(host, new(id, revision, false, legacy), _ => []);
        var active = editor.ForActivation(host, new(id, revision, host.Revision), _ => []);
        Assert.That((active.Sessions.RaceOverTimeSeconds, active.Sessions.ResultScreenSeconds), Is.EqualTo((0, 1)));
        Assert.That((host.Preset.Sessions.RaceOverTimeSeconds, host.Preset.Sessions.ResultScreenSeconds), Is.EqualTo((60, 30)));
    }

    [TestCase(-1, 30)]
    [TestCase(60, 0)]
    [TestCase(60, -1)]
    public void InvalidTimersCannotBeSavedOrRendered(int finish, int results)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var editor = new WebEventEditor(new RaceControlPaths(files.DataRoot));
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        var draft = WebRace.From(host.Preset) with { RaceOverTimeSeconds = finish, ResultScreenSeconds = results };
        Assert.Throws<EditorError>(() => editor.Save(host, new(null, host.Revision, false, draft), _ => []));
        host.Preset.Sessions.RaceOverTimeSeconds = finish;
        host.Preset.Sessions.ResultScreenSeconds = results;
        Assert.Throws<InvalidOperationException>(() => new ServerConfigurationRenderer().Render(host.Preset, host.Catalog));
    }

    [Test]
    public void LegacyRaceOnlyPresetKeepsRaceAndCannotSaveOrRenderAnEmptySchedule()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var editor = new WebEventEditor(new RaceControlPaths(files.DataRoot));
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        host.Preset.Sessions = JsonSerializer.Deserialize<SessionOptions>("""{"PracticeEnabled":false,"RaceLaps":5}""")!;
        var draft = WebRace.From(host.Preset);
        Assert.That(draft.RaceEnabled, Is.True);
        Assert.That((draft.RaceOverTimeSeconds, draft.ResultScreenSeconds), Is.EqualTo((60, 30)));
        var empty = draft with { RaceEnabled = false };
        Assert.That(() => editor.Save(host, new(null, host.Revision, false, empty), _ => []),
            Throws.TypeOf<EditorError>().With.Message.Contains("at least one session"));
        var revision = host.Revision;
        host.Preset.Sessions.RaceEnabled = false;
        Assert.That(host.Revision, Is.Not.EqualTo(revision));
        Assert.Throws<InvalidOperationException>(() => new ServerConfigurationRenderer().Render(host.Preset, host.Catalog));
    }

    [Test]
    public void GridOnlyEditDiffersFromAppliedRevisionUntilActivated()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        var id = host.Preset.Id;
        new PresetStore(paths).Save(host.Preset);
        var race = WebRace.From(host.Preset.ForStaging());
        race.Grid[0].DriverName = "New driver";
        editor.Save(host, new(id, host.Revision, false, race), _ => []);

        var pending = JsonSerializer.SerializeToElement(editor.Describe(host, id));
        var saved = pending.GetProperty("revision").GetString()!;
        Assert.That(saved, Is.Not.EqualTo(pending.GetProperty("hostRevision").GetString()));
        var applied = editor.ForActivation(host, new(id, saved, host.Revision), _ => []);
        Assert.That(WebEventEditor.Revision(applied), Is.EqualTo(saved));
    }

    [Test]
    public void SavedGridIsIndependentAndActivationRequiresStoppedCurrentHost()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), false, false);
        var original = host.Revision;
        Assert.That(JsonSerializer.Serialize(editor.Describe(host, null)), Does.Not.Contain("Network")
            .And.Not.Contain("ServerPayloadPath").And.Not.Contain("AssettoCorsaRoot"));
        var race = WebRace.From(host.Preset.ForStaging()) with
            { Name = "First", Laps = 12, RegistrationOpen = true, RegistrationNote = "Join by 8" };
        race.Grid[1].DriverName = "Changed";
        var id = editor.Save(host, new(null, original, false, race), _ => []);
        Assert.That(host.Revision, Is.EqualTo(original));
        Assert.That(id, Is.Not.EqualTo(host.Preset.Id));
        var store = new PresetStore(paths);
        var saved = store.Load(store.List().Single().Path);
        var selection = new WebApply(id, WebEventEditor.Revision(saved), original);
        Assert.Throws<EditorError>(() => editor.ForActivation(host, selection, _ => []));
        host = host with { Stopped = true };
        var active = editor.ForActivation(host, selection, _ => []);
        Assert.That(active.Grid[1].DriverName, Is.EqualTo("Changed"));
        Assert.That(active.Sessions.RaceLaps, Is.EqualTo(12));
        Assert.That(active.Registration.IsOpen, Is.True);
        Assert.That(active.Registration.Note, Is.EqualTo("Join by 8"));
        Assert.That(host.Preset.Registration.IsOpen, Is.False);
        Assert.That(active.Network, Is.EqualTo(host.Preset.Network));
        var edit = new WebSave(id, selection.Revision, false, race with { Name = "Rename" });
        editor.Save(host, edit, _ => []);
        Assert.That(store.List().Single().Name, Is.EqualTo("Rename"));
        Assert.Throws<EditorError>(() => editor.Save(host, edit, _ => []));
        Assert.Throws<EditorError>(() => editor.ForActivation(host, selection, _ => []));
        race.Grid[0].SkinId = "missing";
        Assert.Throws<EditorError>(() => editor.Save(host, new(null, original, true, race), _ => []));
    }

    [Test]
    public void DesktopPasswordsStayInTheirOwnPresetAndNeverReachTheEditor()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, false);
        var saved = files.CreatePreset();
        saved.Network.AdminPassword = "private-desktop-password";
        var store = new PresetStore(paths);
        var path = store.Save(saved);
        var description = JsonSerializer.Serialize(editor.Describe(host, saved.Id));
        Assert.That(description, Does.Not.Contain(saved.Network.AdminPassword));
        var edit = new WebSave(saved.Id, WebEventEditor.Revision(saved), false, WebRace.From(saved) with { Laps = 3 });
        editor.Save(host, edit, _ => []);
        var updated = store.Load(path);
        Assert.That(updated.Network.AdminPassword, Is.EqualTo(saved.Network.AdminPassword));
        var selection = new WebApply(saved.Id, WebEventEditor.Revision(updated), host.Revision);
        Assert.That(editor.ForActivation(host, selection, _ => []).Network, Is.EqualTo(host.Preset.Network));
    }

    private static MemoryStream Zip(params string[] names)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var name in names)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("{}");
            }
        }
        stream.Position = 0;
        return stream;
    }

    [TestCase("content/cars/new/../../other/data/car.ini")]
    [TestCase(@"content\cars\new\..\other.ini")]
    [TestCase("content/cars/new/car.ini:alternate.ini")]
    [TestCase("/content/cars/new/data/car.ini")]
    [TestCase("content/cars/new/extension/test.lua")]
    [TestCase("content/cars/second/data/car.ini")]
    [TestCase("content/cars/new/COM1.ini")]
    public void BadArchiveLeavesNoPartialInstall(string bad)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        using var zip = Zip("content/cars/new/data/car.ini", "content/cars/new/skins/red/ui_skin.json", bad);
        Assert.ThrowsAsync<EditorError>(() => WebContentInstaller.InstallAsync(files.AcRoot, zip, default));
        Assert.That(Directory.GetDirectories(Path.Combine(files.AcRoot, "content", "cars")), Has.Length.EqualTo(1));
        Assert.That(Directory.GetDirectories(files.AcRoot, ".asrc-*"), Is.Empty);
    }

    [Test]
    public async Task InstallAddsNewFoldersAndRefusesReplacement()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        using var car = Zip("content/cars/new/data/car.ini", "content/cars/new/skins/red/ui_skin.json");
        await WebContentInstaller.InstallAsync(files.AcRoot, car, default);
        Assert.That(files.Scan().Cars.Single(c => c.Id == "new").HasPhysics, Is.True);
        using var duplicate = Zip("content/cars/NEW/data/car.ini", "content/cars/NEW/skins/red/ui_skin.json");
        Assert.ThrowsAsync<EditorError>(() => WebContentInstaller.InstallAsync(files.AcRoot, duplicate, default));
        using var track = Zip("content/tracks/new_track/new_track.kn5", "content/tracks/new_track/ui/ui_track.json");
        await WebContentInstaller.InstallAsync(files.AcRoot, track, default);
        Assert.That(files.Scan().Tracks.Any(t => t.TrackId == "new_track"), Is.True);
    }

    [TestCase("cars", "car_one")]
    [TestCase("tracks", "test_track")]
    public async Task BackupPreservesFilesAndDeleteRequiresExactFolder(string kind, string id)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, true);
        var item = new WebContentFolder(host, kind, id);
        var root = Path.Combine(files.AcRoot, "content", kind, id);
        var original = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(files.AcRoot, p).Replace('\\', '/'), File.ReadAllBytes);
        using var backup = new MemoryStream();
        await item.BackupAsync(backup, default);
        using (var zip = new ZipArchive(backup, ZipArchiveMode.Read, true))
        {
            Assert.That(zip.Entries.Where(e => e.Name != "").Select(e => e.FullName), Is.EquivalentTo(original.Keys));
            foreach (var (name, bytes) in original)
            {
                using var data = new MemoryStream();
                zip.GetEntry(name)!.Open().CopyTo(data);
                Assert.That(data.ToArray(), Is.EqualTo(bytes));
            }
        }
        Assert.Throws<EditorError>(() => item.Delete(id, default));
        Assert.That(Directory.Exists(root), Is.True);
        item.Delete($"content/{kind}/{id}", default);
        Assert.That(Directory.Exists(root), Is.False);
        Assert.That(Directory.Exists(Path.Combine(files.AcRoot, "content", "weather")), Is.True);
    }

    [Test]
    public void FolderManagementIsRestrictedToDedicatedCatalogEntries()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var host = new WebEventState(files.CreatePreset(), files.Scan(), true, true);
        Assert.Throws<EditorError>(() => new WebContentFolder(host with { CanInstall = false }, "cars", "car_one"));
        Assert.Throws<EditorError>(() => new WebContentFolder(host, "cars", "../tracks"));
        Assert.Throws<EditorError>(() => new WebContentFolder(host, "weather", "3_clear"));
        Assert.Throws<EditorError>(() => new WebContentFolder(host, "tracks", "test_track/layout"));
        Assert.Throws<EditorError>(() => new WebContentFolder(host, "cars", "unknown"));
        Assert.That(new WebContentFolder(host, "cars", "car_one").Preview(), Does.EndWith("preview.jpg"));
    }

    private static async Task<Stream> Folder(params string[] names)
    {
        using var form = new MultipartFormDataContent("test-upload");
        foreach (string name in names)
            form.Add(new StringContent("{}"), "file", Uri.EscapeDataString(name));
        var result = new MemoryStream();
        await form.CopyToAsync(result);
        result.Position = 0;
        return result;
    }

    [Test]
    public async Task FolderUploadHandlesUnicodeAndRefusesOverwrites()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        using var body = await Folder("content/cars/new/data/car.ini", "content/cars/new/skins/red/ui_skin.json",
            "content/cars/new/ui/Žiga 1.txt");
        await WebContentInstaller.InstallAsync(files.AcRoot, body, default, "test-upload");
        Assert.That(File.Exists(Path.Combine(files.AcRoot, "content/cars/new/ui/Žiga 1.txt")), Is.True);
        body.Position = 0;
        Assert.ThrowsAsync<EditorError>(() => WebContentInstaller.InstallAsync(files.AcRoot, body, default, "test-upload"));
    }

    [TestCase("content/cars/new/../other/data/car.ini")]
    [TestCase("content/cars/new/extension/test.lua")]
    [TestCase("content/tracks/new/ui/ui_track.json")]
    public async Task InvalidFolderUploadLeavesNoPartialFiles(string bad)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        using var body = await Folder("content/cars/new/data/car.ini", bad);
        Assert.ThrowsAsync<EditorError>(() => WebContentInstaller.InstallAsync(files.AcRoot, body, default, "test-upload"));
        Assert.That(Directory.Exists(Path.Combine(files.AcRoot, "content/cars/new")), Is.False);
        Assert.That(Directory.GetDirectories(files.AcRoot, ".asrc-*"), Is.Empty);
    }
}
