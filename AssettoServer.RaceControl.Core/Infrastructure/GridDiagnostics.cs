using System.Text;
using System.Text.RegularExpressions;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Staging;

namespace AssettoServer.RaceControl.Core.Infrastructure;

/// <summary>Allowlisted fields only. Presets, entry lists and telemetry also contain private player data.</summary>
public static class GridDiagnostics
{
    // IDs can come from imported presets as well as local content folders.
    public static string ContentId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "<none>";
        if (value.Length > 128 || value is "." or ".."
            || Regex.IsMatch(value, @"[^\p{L}\p{M}\p{Nd} _()+.-]|\d{15,}|(?:\d{1,3}\.){3}\d{1,3}"))
            return "<redacted>";
        return value.Contains(' ') ? $"\"{value}\"" : value;
    }

    public static string Row(int number, GridSlotPreset slot) =>
        $"row={number} car={ContentId(slot.CarId)} skin={ContentId(slot.SkinId)} mode={slot.Mode}"
        + $" reserved={slot.DriverSteamIds.Count > 0} fpsTeam={slot.FpsTeam}";

    public static string Grid(IEnumerable<GridSlotPreset> slots) =>
        string.Join(" ", slots.Select((slot, index) => $"[{Row(index + 1, slot)}]"));

    // Read the file that survived staging, including any pit/physics limits and spectator reordering.
    public static string EntryList(StagedInstance instance)
    {
        try
        {
            var path = Path.Combine(instance.RootPath, "presets", instance.PresetName, "entry_list.ini");
            var entries = IniDocument.Load(path);
            var order = instance.SourceSlotIndexes;
            var result = new StringBuilder($"slots={entries.Sections.Count}");
            for (int i = 0; i < entries.Sections.Count; i++)
            {
                var entry = entries.FindSection($"CAR_{i}");
                if (entry is null)
                {
                    result.Append($" [CAR_{i} missing]");
                    continue;
                }

                result.Append($" [CAR_{i}");
                if (order is not null && i < order.Count)
                    result.Append($" row={order[i] + 1}");
                var ai = entry.Get("AI");
                if (ai is not ("auto" or "fixed" or "none")) ai = "unknown";
                result.Append($" model={ContentId(entry.Get("MODEL"))} skin={ContentId(entry.Get("SKIN"))}");
                result.Append($" ai={ai} spectator={entry.Get("SPECTATOR_MODE") == "1"} reserved={!string.IsNullOrWhiteSpace(entry.Get("GUID"))}]");
            }
            return result.ToString();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"result=unavailable error={error.GetType().Name}";
        }
    }

    // Ignore positions, timing and driver names on the fast telemetry path.
    public static bool LiveGridChanged(LiveRaceSnapshot? previous, LiveRaceSnapshot current)
    {
        if (!current.ServerRunning || current.Cars.Count == 0) return false;
        if (previous is not { ServerRunning: true } || previous.ActivityId != current.ActivityId
            || previous.Cars.Count != current.Cars.Count) return true;
        for (int i = 0; i < current.Cars.Count; i++)
        {
            var a = previous.Cars[i];
            var b = current.Cars[i];
            if (a.SessionId != b.SessionId || a.Model != b.Model || a.Skin != b.Skin
                || a.IsBot != b.IsBot || a.IsConnected != b.IsConnected) return true;
        }
        return false;
    }

    public static string LiveGrid(LiveRaceSnapshot snapshot) =>
        string.Join(" ", snapshot.Cars.Select(car =>
            $"[CAR_{car.SessionId} model={ContentId(car.Model)} skin={ContentId(car.Skin)} bot={car.IsBot} connected={car.IsConnected}]"));
}
