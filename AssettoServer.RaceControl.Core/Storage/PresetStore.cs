using System.Text.Json;
using System.Text.Json.Serialization;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Storage;

public sealed class PresetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly RaceControlPaths _paths;
    // The WPF launcher and its web editor use different stores in the same process.
    internal static readonly object WriteLock = new();

    public PresetStore(RaceControlPaths paths) => _paths = paths;

    public IReadOnlyList<PresetSummary> List(EventMode? mode = null, Func<RaceControlPreset, bool>? include = null)
    {
        _paths.EnsureCreated();
        return Directory.EnumerateFiles(_paths.PresetsDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .Select(path =>
            {
                try
                {
                    var preset = Load(path);
                    if (include != null && !include(preset)) return null;
                    return new PresetSummary(preset.Id, preset.Name, path, File.GetLastWriteTime(path))
                    {
                        Mode = preset.Mode,
                        Track = preset.TrackId,
                    };
                }
                catch (Exception exception) when (exception is IOException or JsonException)
                {
                    return null;
                }
            })
            .OfType<PresetSummary>()
            .Where(summary => mode is null || summary.Mode == mode)
            .OrderByDescending(summary => summary.ModifiedAt)
            .ToArray();
    }

    public RaceControlPreset Load(string path)
    {
        var json = File.ReadAllText(path);
        var preset = JsonSerializer.Deserialize<RaceControlPreset>(json, JsonOptions)
            ?? throw new InvalidDataException($"Preset is empty: {path}");
        if (preset.SchemaVersion > RaceControlPreset.CurrentSchemaVersion)
            throw new InvalidDataException(
                $"Unsupported preset schema {preset.SchemaVersion}: {path}");
        preset.Fps.Loadouts ??= new FpsLoadoutOptions();
        preset.Fps.Loadouts.AllowedMainWeapons ??=
            [FpsMainWeapon.AssaultRifle, FpsMainWeapon.CompactSmg];
        preset.Fps.Loadouts.AllowedLethals ??=
            [FpsLethalEquipment.FragGrenade, FpsLethalEquipment.StickyGrenade];
        preset.Fps.Loadouts.AllowedSecondaryWeapons ??=
            [FpsSecondaryWeapon.DesertEagle, FpsSecondaryWeapon.Colt1911];
        preset.Fps.Loadouts.HumanDefault ??= new FpsLoadoutPreset();
        preset.Fps.Loadouts.BotDefault ??= new FpsLoadoutPreset();
        preset.Fps.Loadouts.AllowedFieldUpgrades ??= new FpsLoadoutOptions().AllowedFieldUpgrades;
        preset.Fps.Loadouts.AllowedPerks ??= new FpsLoadoutOptions().AllowedPerks;
        preset.Fps.Loadouts.HumanDefault.Perks ??= [];
        preset.Fps.Loadouts.BotDefault.Perks ??= [];
        preset.SchemaVersion = RaceControlPreset.CurrentSchemaVersion;
        preset.ServerPayloadPath = _paths.ResolveComponentPath(preset.ServerPayloadPath);
        return preset;
    }

    private static string CheckedName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 || name.Any(char.IsControl))
            throw new PresetError("Enter a preset name of 1–100 characters on one line.");
        return name.Trim();
    }

    private static bool SameName(PresetSummary item, string name) =>
        string.Equals(item.Name.Trim(), name, StringComparison.OrdinalIgnoreCase);

    private static string CopyName(string name, IReadOnlyList<PresetSummary> saved)
    {
        for (int i = 1; ; i++)
        {
            string suffix = i == 1 ? " (copy)" : $" (copy {i})";
            int length = Math.Min(name.Length, 100 - suffix.Length);
            if (char.IsHighSurrogate(name[length - 1])) length--;
            string candidate = name[..length].TrimEnd() + suffix;
            if (!saved.Any(p => SameName(p, candidate))) return candidate;
        }
    }

    // Resolve the identity before validation, since player registrations belong to that ID.
    public void SaveDraft(RaceControlPreset draft, bool copy, PresetVersion? overwrite,
        Action<RaceControlPreset>? validate = null)
    {
        lock (WriteLock)
        {
            var saved = List(draft.Mode);
            string name = CheckedName(draft.Name);
            var original = (draft.Id, draft.Name);
            var matches = saved.Where(p => SameName(p, name)).ToArray();
            if (copy)
            {
                draft.Id = Guid.NewGuid();
                if (matches.Length > 0) name = CopyName(name, saved);
            }
            else if (overwrite != null)
            {
                if (matches.Length != 1 || matches[0].Version != overwrite)
                    throw new PresetError("The destination changed. Review the saved presets and try again.");
                draft.Id = overwrite.Id;
            }
            else if (matches.All(p => p.Id != draft.Id) && matches.Length > 0)
            {
                if (matches.Length > 1)
                    throw new PresetError("Several presets share this name. Rename one in Manage presets or save a copy.");
                throw new PresetConflict(matches[0]);
            }
            draft.Name = name;
            try
            {
                validate?.Invoke(draft);
                Save(draft);
            }
            catch
            {
                (draft.Id, draft.Name) = original;
                throw;
            }
        }
    }

    public Guid? Manage(EventMode mode, PresetVersion target, string action, string? name = null,
        Func<RaceControlPreset, bool>? include = null)
    {
        lock (WriteLock)
        {
            var saved = List(mode);
            var item = saved.FirstOrDefault(p => p.Version == target)
                ?? throw new PresetError("The saved preset changed. Refresh the list and try again.");
            var preset = Load(item.Path);
            if (include != null && !include(preset)) throw new PresetError("Manage this preset in the desktop launcher.");
            switch (action)
            {
                case "delete":
                    File.Delete(item.Path);
                    return null;
                case "duplicate":
                    preset.Id = Guid.NewGuid();
                    preset.Name = CopyName(CheckedName(preset.Name), saved);
                    break;
                case "rename":
                    preset.Name = CheckedName(name);
                    if (saved.Any(p => p.Id != preset.Id && SameName(p, preset.Name)))
                        throw new PresetError("That name is already in use. Choose another name.");
                    break;
                default: throw new PresetError("Unknown preset action.");
            }
            Save(preset);
            return preset.Id;
        }
    }

    public string Save(RaceControlPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        _paths.EnsureCreated();
        var path = Path.Combine(_paths.PresetsDirectory, $"{FileNameSanitizer.Slug(preset.Name)}-{preset.Id:N}.json");
        // Editing the display name must not create another file for the same event.
        if (!File.Exists(path))
            path = Directory.EnumerateFiles(_paths.PresetsDirectory, $"*-{preset.Id:N}.json")
                .FirstOrDefault() ?? path;
        var temporary = path + ".tmp";
        var stored = JsonSerializer.SerializeToNode(preset, JsonOptions)!;
        stored[nameof(preset.ServerPayloadPath)] = _paths.StoreComponentPath(preset.ServerPayloadPath);
        File.WriteAllText(temporary, stored.ToJsonString(JsonOptions));
        File.Move(temporary, path, true);
        return path;
    }
}

public sealed record PresetSummary(Guid Id, string Name, string Path, DateTime ModifiedAt)
{
    public EventMode Mode { get; init; }
    public string Track { get; init; } = "";
    public PresetVersion Version => new(Id, ModifiedAt.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

public sealed record PresetVersion(Guid Id, string Stamp);
public sealed class PresetError(string message) : Exception(message);
public sealed class PresetConflict(PresetSummary target) : Exception("A preset with this name already exists.")
{
    public PresetSummary Target { get; } = target;
}
