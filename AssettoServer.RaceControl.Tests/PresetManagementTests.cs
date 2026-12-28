using System.Text.Json;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

[TestFixture]
public sealed class PresetManagementTests
{
    [Test]
    public void SameNameNeedsConfirmationAndPreservesDestinationIdentityAndPrivateSettings()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), false, true);
        var store = new PresetStore(paths);
        var editor = new WebEventEditor(paths);
        var original = files.CreatePreset();
        original.Name = "Sunday";
        original.Network.AdminPassword = "private";
        var path = store.Save(original);
        var edit = new WebSave(null, host.Revision, false, WebRace.From(host.Preset.ForStaging()) with
            { Name = "  sunday  ", Laps = 17 });
        var conflict = Assert.Throws<PresetConflict>(() => editor.Save(host, edit, _ => []))!;
        Assert.That(store.Load(path).Name, Is.EqualTo("Sunday"));
        Assert.That(conflict.Target.Id, Is.EqualTo(original.Id));
        var confirm = edit with { Overwrite = conflict.Target.Version };
        Assert.That(editor.Save(host, confirm, _ => []), Is.EqualTo(original.Id));
        Assert.That(store.List().Single().Path, Is.EqualTo(path));
        var result = store.Load(path);
        Assert.That(result.Sessions.RaceLaps, Is.EqualTo(17));
        Assert.That(result.Network.AdminPassword, Is.EqualTo("private"));
        Assert.That(result.Name, Is.EqualTo("sunday"));
        Assert.That(host.Preset.Id, Is.Not.EqualTo(result.Id));
        Assert.That(JsonSerializer.Serialize(editor.Describe(host, null)), Does.Not.Contain("private").And.Not.Contain(path));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        Assert.Throws<PresetError>(() => editor.Save(host, confirm, _ => []));
        var copy = editor.Save(host, edit with { Copy = true }, _ => []);
        Assert.That(copy, Is.Not.EqualTo(original.Id));
        Assert.That(store.List().Single(p => p.Id == copy).Name, Is.EqualTo("sunday (copy)"));
    }

    [Test]
    public void ManagerRenamesDuplicatesAndDeletesWithoutChangingHostOrOtherModes()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var store = new PresetStore(paths);
        var editor = new WebEventEditor(paths);
        var host = new WebEventState(files.CreatePreset(), files.Scan(), false, true);
        var preset = host.Preset;
        preset.Grid[1].DriverName = "Original";
        var path = store.Save(preset);
        var item = store.List().Single();
        editor.Manage(new(item.Version, "duplicate"));
        editor.Manage(new(item.Version, "duplicate"));
        var copy = store.List().Single(p => p.Name == preset.Name + " (copy 2)");
        Assert.That(store.Load(copy.Path).Grid[1].DriverName, Is.EqualTo("Original"));
        Assert.Throws<PresetError>(() => editor.Manage(new(copy.Version, "rename", preset.Name.ToUpperInvariant())));
        Assert.Throws<PresetError>(() => editor.Manage(new(copy.Version, "rename", " ")));
        editor.Manage(new(copy.Version, "rename", "  Weekend "));
        var renamed = store.List().Single(p => p.Name == "Weekend");
        Assert.That(renamed.Id, Is.EqualTo(copy.Id));
        Assert.That(renamed.Path, Is.EqualTo(copy.Path));
        Assert.Throws<PresetError>(() => editor.Manage(new(renamed.Version with { Stamp = "stale" }, "delete")));
        editor.Manage(new(renamed.Version, "delete"));
        Assert.That(File.Exists(renamed.Path), Is.False);
        Assert.Throws<PresetError>(() => editor.Manage(new(renamed.Version, "delete")));
        Assert.That(File.Exists(path), Is.True);
        Assert.That(host.Preset.Grid[1].DriverName, Is.EqualTo("Original"));
        var fps = new RaceControlPreset { Mode = EventMode.Fps, Name = preset.Name };
        store.SaveDraft(fps, false, null);
        var fpsItem = store.List(EventMode.Fps).Single();
        Assert.Throws<PresetError>(() => editor.Manage(new(fpsItem.Version, "delete")));
        Assert.That(File.Exists(fpsItem.Path), Is.True);
    }

    [Test]
    public void AmbiguousOldNamesMustBeResolvedBeforeOverwriting()
    {
        using var files = new TestContentFactory();
        var store = new PresetStore(new RaceControlPaths(files.DataRoot));
        store.Save(new RaceControlPreset { Name = "Sunday" });
        store.Save(new RaceControlPreset { Name = "sunday" });
        var old = store.List();
        var draft = new RaceControlPreset { Name = "Sunday" };
        Assert.Throws<PresetError>(() => store.SaveDraft(draft, false, null));
        Assert.Throws<PresetError>(() => store.SaveDraft(draft, false, old[0].Version));
        Assert.That(store.List(), Is.EqualTo(old));
        store.Manage(EventMode.Racing, old[0].Version, "rename", "Saturday");
        store.SaveDraft(draft, false, old[1].Version);
        Assert.That(draft.Id, Is.EqualTo(old[1].Id));
        Assert.That(store.List(), Has.Count.EqualTo(2));
    }

    [Test]
    public void DesktopConflictCopyAndFailedValidationDoNotDestroyOriginal()
    {
        using var files = new TestContentFactory();
        var store = new PresetStore(new RaceControlPaths(files.DataRoot));
        var existing = new RaceControlPreset { Name = "Monza" };
        store.SaveDraft(existing, false, null);
        var draft = new RaceControlPreset { Name = " MONZA " };
        var originalId = draft.Id;
        var conflict = Assert.Throws<PresetConflict>(() => store.SaveDraft(draft, false, null))!;
        Assert.Throws<InvalidOperationException>(() => store.SaveDraft(draft, false, conflict.Target.Version, p =>
        {
            Assert.That(p.Id, Is.EqualTo(existing.Id));
            throw new InvalidOperationException();
        }));
        Assert.That(draft.Id, Is.EqualTo(originalId));
        Assert.That(store.List().Single().Name, Is.EqualTo("Monza"));
        store.SaveDraft(draft, true, null);
        Assert.That(draft.Id, Is.Not.EqualTo(existing.Id));
        Assert.That(draft.Name, Is.EqualTo("MONZA (copy)"));
        store.SaveDraft(draft, false, null);
        Assert.That(store.List(), Has.Count.EqualTo(2));
    }
}
