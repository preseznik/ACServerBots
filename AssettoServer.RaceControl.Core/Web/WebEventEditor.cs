using System.Security.Cryptography;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Validation;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Web;

public sealed record WebEventState(RaceControlPreset Preset, AcContentCatalog Catalog, bool Stopped, bool CanInstall, bool AutoStart = false, Network.ServerHosting? RunningHosting = null)
{
    public string Revision => WebEventEditor.Revision(Preset);
    public string? BindingStatus { get; init; }
}

public interface IWebEventHost
{
    WebEventState? ReadEvent();
    bool TryApplyEvent(string revision, RaceControlPreset? preset, AcContentCatalog catalog, bool? autoStart = null);
}

internal sealed class EditorError(string message) : Exception(message);

// Race drafts never carry host paths, network policy or secrets over HTTP.
internal sealed record WebRace(string Name, string ServerName, string Track, string Weather, int Hour,
    int Practice, int Qualifying, int Laps, bool Bots, double Difficulty, double Aggression,
    RaceDriverModel DriverModel, List<GridSlotPreset> Grid, bool RegistrationOpen, string RegistrationNote,
    bool? PracticeEnabled = null, bool? QualifyingEnabled = null, bool? RaceEnabled = null,
    int? RaceOverTimeSeconds = null, int? ResultScreenSeconds = null)
{
    internal static WebRace From(RaceControlPreset p) => new(p.Name, p.ServerName,
        string.IsNullOrEmpty(p.TrackLayoutId) ? p.TrackId : $"{p.TrackId}/{p.TrackLayoutId}",
        p.Conditions.WeatherId, p.Conditions.TimeOfDayHour,
        p.Sessions.PracticeMinutes, p.Sessions.QualifyingMinutes,
        p.Sessions.RaceLaps, p.Bots.Enabled, p.Bots.Difficulty, p.Bots.Aggression, p.Bots.DriverModel, p.Grid,
        p.Registration.IsOpen, p.Registration.Note,
        p.Sessions.PracticeEnabled, p.Sessions.QualifyingEnabled, p.Sessions.RaceEnabled,
        p.Sessions.RaceOverTimeSeconds, p.Sessions.ResultScreenSeconds);

    internal void Update(RaceControlPreset p, AcContentCatalog catalog)
    {
        static void Check(string? value, int max, bool required = false)
        {
            if (value is null || value.Length > max || value.Any(char.IsControl)
                || required && string.IsNullOrWhiteSpace(value))
                throw new EditorError("Check names and identifiers for empty, long or multiline values.");
        }

        Check(Name, 100, true);
        Check(ServerName, 128, true);
        if (RegistrationNote?.Length > 500) throw new EditorError("Use up to 500 characters for the registration note.");
        if (!double.IsFinite(Difficulty) || !double.IsFinite(Aggression))
            throw new EditorError("Use finite values for AI difficulty and aggression.");
        if (Grid is not { Count: >= 2 and <= 254 } || Practice is < 0 or > 1440 ||
            Qualifying is < 0 or > 1440 || Hour is < 0 or > 23)
            throw new EditorError("Check the session times and use between 2 and 254 slots.");
        var track = catalog.Tracks.FirstOrDefault(t => t.Key == Track)
            ?? throw new EditorError("Select an installed track and layout.");
        if (!catalog.Weather.Any(w => w.Id == Weather))
            throw new EditorError("Select an installed weather preset.");
        foreach (var slot in Grid)
        {
            if (slot == null || !Enum.IsDefined(slot.Mode) || !Enum.IsDefined(slot.FpsTeam)
                || !double.IsFinite(slot.Difficulty ?? 0) || !double.IsFinite(slot.Aggression ?? 0)
                || slot.DriverSteamIds == null
                || slot.DriverSteamIds.Any(id => !SteamIds.IsValid(id ?? "")))
                throw new EditorError("Invalid grid role or driver Steam ID.");
            Check(slot.DriverName, 100);
            Check(slot.TeamName, 100);
            Check(slot.NationCode, 12);
            Check(slot.CarId, 255, true);
            Check(slot.SkinId, 255);
            var car = catalog.Cars.FirstOrDefault(c => c.Id == slot.CarId);
            if (car != null && slot.SkinId.Length == 0 && car.Skins.Count > 0) slot.SkinId = car.Skins[0].Id;
            if (car is null || !car.HasPhysics || !car.Skins.Any(s => s.Id == slot.SkinId))
                throw new EditorError("Each row needs an installed car with physics and a matching skin.");
        }

        p.Name = Name.Trim();
        p.ServerName = ServerName.Trim();
        p.TrackId = track.TrackId;
        p.TrackLayoutId = track.LayoutId;
        p.Conditions.WeatherId = Weather;
        if (p.Conditions.TimeOfDayHour != Hour) p.Conditions.TimeOfDayHour = Hour;
        // Older clients use zero minutes to skip a timed session.
        p.Sessions.PracticeEnabled = PracticeEnabled ?? Practice > 0;
        if (PracticeEnabled.HasValue || Practice > 0) p.Sessions.PracticeMinutes = Practice;
        p.Sessions.QualifyingEnabled = QualifyingEnabled ?? Qualifying > 0;
        if (QualifyingEnabled.HasValue || Qualifying > 0) p.Sessions.QualifyingMinutes = Qualifying;
        p.Sessions.RaceEnabled = RaceEnabled ?? p.Sessions.RaceEnabled;
        p.Sessions.RaceLaps = Laps;
        p.Sessions.RaceOverTimeSeconds = RaceOverTimeSeconds ?? p.Sessions.RaceOverTimeSeconds;
        p.Sessions.ResultScreenSeconds = ResultScreenSeconds ?? p.Sessions.ResultScreenSeconds;
        p.Bots.Enabled = Bots;
        p.Bots.Difficulty = Difficulty;
        p.Bots.Aggression = Aggression;
        p.Bots.DriverModel = DriverModel;
        p.Registration.IsOpen = RegistrationOpen;
        p.Registration.Note = RegistrationNote ?? "";
        p.Grid = Grid;
    }
}

internal sealed record WebSave(Guid? Id, string Revision, bool Copy, WebRace Race, PresetVersion? Overwrite = null);
internal sealed record WebPresetAction(PresetVersion Target, string Action, string? Name = null);
internal sealed record WebApply(Guid Id, string Revision, string HostRevision);

internal sealed class WebEventEditor(RaceControlPaths paths)
{
    private readonly PresetStore _store = new(paths);

    public static bool Supported(RaceControlPreset p) => p.Mode == EventMode.Racing &&
        Enum.IsDefined(p.Network.Hosting) && (p.Network.IsInternet || !p.Network.EnableUpnp) && !p.Network.ReviewDownloads;

    // Include the grid and the event identity so stale tabs cannot overwrite another operator's work.
    public static string Revision(RaceControlPreset p) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { p.Id, Race = WebRace.From(p) })));

    private static void Verify(string revision, RaceControlPreset p)
    {
        if (revision != Revision(p)) throw new EditorError("The event changed. Reload it before continuing.");
    }

    private RaceControlPreset Read(WebEventState host, Guid? id)
    {
        if (id == null) return host.Preset.ForStaging();
        var summary = _store.List(EventMode.Racing, Supported).FirstOrDefault(p => p.Id == id)
            ?? throw new EditorError("This preset is no longer available.");
        var p = _store.Load(summary.Path);
        if (!Supported(p)) throw new EditorError("Open this preset in the desktop launcher.");
        return p;
    }

    private static void UseHostSettings(WebEventState host, RaceControlPreset p)
    {
        p.AssettoCorsaRoot = host.Preset.AssettoCorsaRoot;
        p.ServerPayloadPath = host.Preset.ServerPayloadPath;
        p.Network = host.Preset.Network with { };
    }

    public object Describe(WebEventState host, Guid? id)
    {
        var p = Read(host, id);
        return new
        {
            id, revision = Revision(p), hostRevision = Revision(host.Preset), host.AutoStart,
            hostId = host.Preset.Id, hostName = host.Preset.Name,
            race = WebRace.From(p),
            saved = Saved(),
        };
    }

    private object Saved() => _store.List(EventMode.Racing, Supported).DistinctBy(x => x.Id)
        .Select(x => new { x.Id, x.Name, x.Track, x.ModifiedAt, x.Version });

    public object Manage(WebPresetAction edit)
    {
        var id = _store.Manage(EventMode.Racing, edit.Target, edit.Action, edit.Name, Supported);
        return new { id, saved = Saved() };
    }

    public static object Content(WebEventState host) => new
    {
        host.CanInstall,
        extensions = WebContentInstaller.Extensions,
        cars = host.Catalog.Cars.Select(car => new
        {
            car.Id, name = car.Name.StartsWith(car.Brand + " ", StringComparison.OrdinalIgnoreCase)
                ? car.Name : car.DisplayName, car.Brand, car.ClassName, car.HasCollider,
            physics = car.HasDataAcd ? "Packed" : car.HasPhysics ? "Unpacked" : "Missing",
            skins = car.Skins.Select(s => new { s.Id, s.Name }),
        }),
        tracks = host.Catalog.Tracks.Select(t => new
        {
            t.Key, t.TrackId, name = t.DisplayName, t.PitBoxes, t.HasModels, t.HasFastLane,
        }),
        weather = host.Catalog.Weather.Select(w => new { w.Id, w.Name }),
    };

    public Guid Save(WebEventState host, WebSave edit, Func<Guid, IEnumerable<string>> registered)
    {
        if (edit.Race == null) throw new EditorError("Missing racing preset.");
        lock (PresetStore.WriteLock)
        {
            var p = Read(host, edit.Id);
            Verify(edit.Revision, p);
            if (edit.Overwrite != null)
            {
                if (edit.Copy) throw new EditorError("Choose either overwrite or copy.");
                // Only replace the fields exposed by the editor. Keep the destination's private settings.
                p = Read(host, edit.Overwrite.Id);
            }
            else if (edit.Copy || edit.Id == null)
            {
                p.Id = Guid.NewGuid();
                UseHostSettings(host, p);
                if (host.CanInstall) p.Network = new();
            }
            edit.Race.Update(p, host.Catalog);
            try
            {
                _store.SaveDraft(p, edit.Copy, edit.Overwrite, draft =>
                {
                    var candidate = draft.ForStaging();
                    UseHostSettings(host, candidate);
                    Validate(candidate, host.Catalog, registered);
                });
            }
            catch (PresetConflict conflict) when (!Supported(_store.Load(conflict.Target.Path)))
            {
                throw new EditorError("This name is reserved by a desktop preset. Choose a different name.");
            }
            return p.Id;
        }
    }

    public RaceControlPreset ForActivation(WebEventState host, WebApply selection, Func<Guid, IEnumerable<string>> registered)
    {
        if (!host.Stopped) throw new EditorError("Stop the server before switching events.");
        Verify(selection.HostRevision, host.Preset);
        var p = Read(host, selection.Id);
        Verify(selection.Revision, p);
        UseHostSettings(host, p);
        WebRace.From(p).Update(p, host.Catalog);
        Validate(p, host.Catalog, registered);
        return p;
    }

    internal static void Validate(RaceControlPreset p, AcContentCatalog catalog, Func<Guid, IEnumerable<string>> registered)
    {
        var result = new RaceControlValidator().Validate(p, catalog, RaceStartRequirement.Resolve(p, registered(p.Id)));
        if (result.IsValid) return;
        var errors = result.Messages.Where(m => m.Severity == ValidationSeverity.Error).Take(4);
        throw new EditorError(string.Join(" ", errors.Select(e => e.Field is "ServerPayloadPath" or "AssettoCorsaRoot"
            ? "Check the host installation." : e.Message)));
    }
}
