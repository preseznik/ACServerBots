using System.Text.Json;
using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Storage;

// Store the applied snapshot, not a pointer to a mutable draft. A new bootstrap event
// or a different content root must never inherit an old Internet hosting decision.
public sealed class ActiveEventStore(string stateDirectory, string source, string contentRoot)
{
    private readonly string _file = Path.Combine(stateDirectory, "active-event.json");
    private sealed record Selection(string Source, RaceControlPreset Preset, bool AutoStart);

    public (RaceControlPreset Preset, bool AutoStart) Restore(RaceControlPreset initial)
    {
        if (!File.Exists(_file)) return (initial, false);
        var saved = JsonSerializer.Deserialize<Selection>(File.ReadAllBytes(_file))
            ?? throw new InvalidDataException("Invalid active event.");
        if (saved.Source != source || saved.Preset.AssettoCorsaRoot != contentRoot)
            return (initial, false);
        saved.Preset.ServerPayloadPath = initial.ServerPayloadPath;
        return (saved.Preset, saved.AutoStart);
    }

    public void Save(RaceControlPreset preset, bool autoStart)
    {
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                JsonSerializer.Serialize(stream, new Selection(source, preset, autoStart && preset.Network.IsInternet));
                stream.Flush(true);
            }
            File.Move(temporary, _file, true);
        }
        finally { File.Delete(temporary); }
    }
}
