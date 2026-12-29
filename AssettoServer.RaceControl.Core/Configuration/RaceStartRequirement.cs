using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Configuration;

public sealed record RaceStartRequirement(ExpectedPlayersMode Mode, int Count, IReadOnlyList<string> RegisteredDrivers)
{
    public static RaceStartRequirement Off { get; } = new(ExpectedPlayersMode.Off, 0, []);

    public static RaceStartRequirement Resolve(RaceControlPreset preset, IEnumerable<string>? registeredDrivers = null)
    {
        if (preset.Mode == EventMode.Fps || !preset.Sessions.RaceEnabled || preset.Sessions.ExpectedPlayers == ExpectedPlayersMode.Off)
            return Off;
        if (preset.Sessions.ExpectedPlayers != ExpectedPlayersMode.Registered)
            return new(preset.Sessions.ExpectedPlayers, preset.Sessions.ManualPlayerCount, []);

        var roster = SteamIds.Normalize(registeredDrivers ?? []).Where(SteamIds.IsValid).ToArray();
        return new(ExpectedPlayersMode.Registered, roster.Length, roster);
    }

    internal string? Validate(RaceControlPreset preset, IEnumerable<GridSlotPreset> stagedGrid)
    {
        if (Mode == ExpectedPlayersMode.Off)
            return null;
        if (!Enum.IsDefined(Mode))
            return "Choose a valid expected-player setting.";
        if (Mode == ExpectedPlayersMode.Registered && Count == 0)
            return "No players registered for this event. Collect registrations or choose a manual player count.";
        if (Count is < 1 or > 254)
            return "Expected players must be between 1 and 254.";

        var seats = stagedGrid.Where(slot => slot.Mode != SlotMode.Spectator)
            .Select(slot => (slot.Mode, Drivers: SteamIds.Normalize(slot.DriverSteamIds).ToArray()))
            .Where(slot => !preset.Bots.Enabled || slot.Mode != SlotMode.Fixed || slot.Drivers.Length > 0)
            .Select(slot => slot.Drivers).ToArray();
        if (Count > seats.Length)
            return $"Waiting for {Count} players requires at least that many human-capable racing slots. This grid stages {seats.Length}.";
        if (Mode == ExpectedPlayersMode.Registered && !CanSeatRegisteredDrivers(seats))
            return "The staged grid cannot seat all registered drivers at once. Add open slots, change reservations, or use a manual count for shared team cars.";
        return null;
    }

    private bool CanSeatRegisteredDrivers(string[][] seats)
    {
        int openSeats = seats.Count(seat => seat.Length == 0);
        var assigned = new string?[seats.Length];
        return RegisteredDrivers.Count(driver => AssignReservedSeat(driver, new bool[seats.Length])) + openSeats >= Count;

        // Move a driver to another reserved seat when that makes room for a different driver.
        bool AssignReservedSeat(string driver, bool[] visited)
        {
            for (int i = 0; i < seats.Length; i++)
            {
                if (visited[i] || !seats[i].Contains(driver, StringComparer.Ordinal))
                    continue;
                visited[i] = true;
                if (assigned[i] is { } occupant && !AssignReservedSeat(occupant, visited))
                    continue;
                assigned[i] = driver;
                return true;
            }
            return false;
        }
    }
}
