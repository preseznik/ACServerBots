using System.Net;
using System.Net.Sockets;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Players;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Validation;

public sealed class RaceControlValidator
{
    public ValidationResult Validate(RaceControlPreset preset, AcContentCatalog? catalog,
        RaceStartRequirement? startRequirement = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var messages = new List<ValidationMessage>();
        ErrorIf(messages, string.IsNullOrWhiteSpace(preset.Name), "Name", "Give this event a name.");
        ErrorIf(messages, !Directory.Exists(preset.AssettoCorsaRoot), "AssettoCorsaRoot", "Assetto Corsa installation was not found.");
        ErrorIf(messages, !Directory.Exists(preset.ServerPayloadPath), "ServerPayloadPath", "Published AssettoServer payload was not found.");
        ErrorIf(messages, !File.Exists(Path.Combine(preset.ServerPayloadPath, ServerPayloadLocator.ExecutableName)), "ServerPayloadPath", $"The payload does not contain {ServerPayloadLocator.ExecutableName}.");

        if (AssettoServer.Release.ReleaseIdentity.IsReleaseBuild)
        {
            string? compatibilityError = AssettoServer.Release.ReleaseIdentity.ValidateServer(preset.ServerPayloadPath);
            ErrorIf(messages, compatibilityError is not null, "ServerPayloadPath", compatibilityError ?? string.Empty);
        }
        var isFps = preset.Mode == EventMode.Fps;
        ErrorIf(messages, isFps && !AssettoServer.Release.FpsAssetResources.IsAvailable(typeof(RaceControlValidator).Assembly),
            "Fps", "FPS assets are not installed. Use Local Installations to install the optional FPS client pack.");
        int racingSlotCount = preset.Grid.Count(slot => slot.Mode != SlotMode.Spectator);
        int spectatorSlotCount = preset.Grid.Count - racingSlotCount;
        if (!isFps && preset.Bots.Enabled)
        {
            ErrorIf(messages, !Enum.IsDefined(preset.Bots.DriverModel), "Bots", "Unknown opponent AI.");
            if (preset.Bots.DriverModel == RaceDriverModel.LearnedRacecraft
                && ServerConfigurationRenderer.DriverFallbackReason(preset) is { } reason)
                messages.Add(new(ValidationSeverity.Warning, "Bots", $"{reason} This event will use Classic."));
        }
        if (racingSlotCount < 2)
        {
            messages.Add(new(ValidationSeverity.Error, "Grid", "At least two racing grid slots are required."));
        }

        if (preset.Grid.Count > 254)
        {
            messages.Add(new(ValidationSeverity.Error, "Grid", "Assetto Corsa supports at most 254 server slots."));
        }
        if (isFps && racingSlotCount > 32)
        {
            messages.Add(new(ValidationSeverity.Error, "Grid", "FPS V1 supports at most 32 scored participants."));
        }

        var track = catalog?.Tracks.FirstOrDefault(candidate =>
            candidate.TrackId.Equals(preset.TrackId, StringComparison.OrdinalIgnoreCase)
            && candidate.LayoutId.Equals(preset.TrackLayoutId, StringComparison.OrdinalIgnoreCase));
        if (catalog is not null && track is null)
        {
            messages.Add(new(ValidationSeverity.Error, "Track", "The selected track layout is not installed."));
        }
        else if (track is not null)
        {
            ErrorIf(messages, !track.HasModels, "Track", "The selected layout has no models INI or standalone KN5.");
            if (!isFps && preset.Sessions.RaceEnabled && track.IsPointToPoint && preset.Sessions.RaceLaps != 1)
                messages.Add(new(ValidationSeverity.Warning, "Sessions", "This hillclimb stages one point-to-point run."));
            if (track.PitBoxes < 2)
            {
                messages.Add(new(ValidationSeverity.Error, "Track", "The selected layout exposes fewer than two pit boxes."));
            }
            else if (racingSlotCount > track.PitBoxes)
            {
                messages.Add(new(
                    ValidationSeverity.Warning,
                    "Grid",
                    $"Only the first {track.PitBoxes} of {racingSlotCount} racing entries will be staged for this layout; spectator entries do not consume pit boxes."));
            }

            if (!isFps && preset.Bots.Enabled)
            {
                ErrorIf(messages, !track.HasFastLane, "Track", "Race bots require this layout's fast_lane.ai.");
                if (track.RaceBotPreflight is { } preflight)
                {
                    bool usableSpline = track.IsPointToPoint
                        ? preflight.HasReadablePointToPointSpline
                        : preflight.HasReadableClosedSpline;
                    string expected = track.IsPointToPoint ? "point-to-point" : "closed";
                    ErrorIf(messages, !usableSpline, "Track",
                        $"Race bots require a readable {expected} fast_lane.ai: {preflight.Failure ?? "invalid spline"}.");
                    ErrorIf(messages, preflight.MissingModelFiles.Count > 0, "Track",
                        $"Track models are missing: {string.Join(", ", preflight.MissingModelFiles)}.");
                }
            }
        }

        if (catalog is not null)
        {
            if (catalog.Weather.Count == 0)
            {
                messages.Add(new(ValidationSeverity.Error, "Weather", "No installed weather presets were found."));
            }
            else if (string.IsNullOrWhiteSpace(preset.Conditions.WeatherId)
                || catalog.Weather.All(weather => !weather.Id.Equals(preset.Conditions.WeatherId, StringComparison.OrdinalIgnoreCase)))
            {
                messages.Add(new(ValidationSeverity.Warning, "Weather", "The selected weather is unavailable; an installed fallback weather will be staged instead."));
            }
        }

        if (isFps)
        {
            ValidateFps(messages, preset, catalog);
        }

        bool unpackedCars = false;
        for (var index = 0; index < preset.Grid.Count; index++)
        {
            var slot = preset.Grid[index];
            if (isFps)
            {
                ErrorIf(messages, slot.Difficulty is < 0 or > 1, $"Grid[{index}]", "FPS bot skill must be between 0 and 1, or blank for automatic variance.");
                ErrorIf(messages, slot.Aggression is < 0 or > 1, $"Grid[{index}]", "FPS bot aggression must be between 0 and 1, or blank for automatic variance.");
                continue;
            }

            var car = catalog?.Cars.FirstOrDefault(candidate => candidate.Id.Equals(slot.CarId, StringComparison.OrdinalIgnoreCase));
            if (catalog is not null && car is null)
            {
                messages.Add(new(ValidationSeverity.Error, $"Grid[{index}]", $"Car '{slot.CarId}' is not installed."));
                continue;
            }

            if (car is not null)
            {
                ErrorIf(messages, !car.HasPhysics, $"Grid[{index}]", $"{car.DisplayName} needs data.acd or data/car.ini.");
                unpackedCars |= !car.HasDataAcd && car.HasPhysics;
                ErrorIf(messages, preset.Bots.Enabled
                                  && (slot.Mode is SlotMode.Auto or SlotMode.Fixed)
                                  && slot.DriverSteamIds.Count == 0
                                  && !car.HasCollider,
                    $"Grid[{index}]", $"{car.DisplayName} has no collider.kn5 for rigid-body bots.");
                ErrorIf(messages,
                    !string.IsNullOrWhiteSpace(slot.SkinId) && car.Skins.All(skin => !skin.Id.Equals(slot.SkinId, StringComparison.OrdinalIgnoreCase)),
                    $"Grid[{index}]",
                    $"Skin '{slot.SkinId}' is not installed for {car.DisplayName}.");
            }

            ErrorIf(messages, string.IsNullOrWhiteSpace(slot.CarId), $"Grid[{index}]", "Select a car.");
            ErrorIf(messages, slot.BallastKg is < 0 or > 1000, $"Grid[{index}]", "Ballast must be between 0 and 1000 kg.");
            ErrorIf(messages, slot.RestrictorPercent is < 0 or > 100, $"Grid[{index}]", "Restrictor must be between 0 and 100 percent.");
            ErrorIf(messages, slot.Difficulty is < 0 or > 1, $"Grid[{index}]", "Bot skill must be between 0 and 1, or blank for automatic variance.");
            ErrorIf(messages, slot.Aggression is < 0 or > 1, $"Grid[{index}]", "Bot aggression must be between 0 and 1, or blank for automatic variance.");
            var invalidSteamIds = slot.DriverSteamIds.Where(id => !SteamIds.IsValid(id.Trim())).ToArray();
            ErrorIf(messages, invalidSteamIds.Length > 0, $"Grid[{index}]",
                $"'{string.Join("', '", invalidSteamIds)}' is not a Steam ID. Use each driver's 17-digit SteamID64 (7656119…).");
        }

        if (unpackedCars)
            messages.Add(new(ValidationSeverity.Information, "Grid",
                "Unpacked cars need matching data folders. Use the event ZIP or load the car offline once before joining so Assetto Corsa creates proview_nodes.ini."));

        if (!isFps)
        {
            ValidateDriverReservations(messages, preset);
            ValidateTeamCars(messages, preset);
            var requirement = startRequirement ?? RaceStartRequirement.Resolve(preset);
            var effectiveSlots = ServerConfigurationRenderer.EffectiveSlotOrder(preset.Grid, preset.Mode, track?.PitBoxes ?? 254)
                .Select(index => preset.Grid[index]);
            if (requirement.Validate(preset, effectiveSlots) is { } waitError)
                messages.Add(new(ValidationSeverity.Error, "Grid", waitError));
        }

        if (preset.SessionSelectionError() is { } selectionError)
            messages.Add(new(ValidationSeverity.Error, "Sessions", selectionError));
        ErrorIf(messages, !isFps && preset.Sessions.PracticeEnabled && preset.Sessions.PracticeMinutes is < 1 or > 1440, "Sessions", "Practice duration must be 1..1440 minutes.");
        ErrorIf(messages, !isFps && preset.Sessions.QualifyingEnabled && preset.Sessions.QualifyingMinutes is < 1 or > 1440, "Sessions", "Qualifying duration must be 1..1440 minutes.");
        ErrorIf(messages, !isFps && preset.Sessions.RaceEnabled && preset.Sessions.RaceLaps is < 1 or > 999, "Sessions", "Race laps must be 1..999.");
        ErrorIf(messages, !isFps && preset.Sessions.DriverSwapGraceMinutes is < 0 or > 60, "Sessions", "Driver change time must be 0..60 minutes.");
        ErrorIf(messages, preset.Conditions.TimeOfDayHour is < 0 or > 23,
            "Conditions", "Time of day must be between 00:00 and 23:00.");

        ErrorIf(messages, !isFps && preset.Bots.Difficulty is < 0 or > 1, "Bots", "Difficulty must be between 0 and 1.");
        ErrorIf(messages, !isFps && preset.Bots.DifficultyVariancePercent is < 0 or > 100, "Bots", "Skill variance must be between 0 and 100 percent.");
        ErrorIf(messages, !isFps && preset.Bots.Aggression is < 0 or > 1, "Bots", "Aggression must be between 0 and 1.");
        ErrorIf(messages, !isFps && preset.Bots.AggressionVariancePercent is < 0 or > 100, "Bots", "Aggression variance must be between 0 and 100 percent.");
        ErrorIf(messages, !isFps && preset.Bots.UpdateHz is < 10 or > 120, "Bots", "Bot update rate must be 10..120 Hz.");
        ErrorIf(messages, !isFps && preset.Bots.GridSpacingMeters <= 0, "Bots", "Grid spacing must be positive.");
        ErrorIf(messages, !isFps && preset.Bots.SurfaceFriction is < 0.1 or > 3, "Bots", "Surface friction must be 0.1..3.");
        ErrorIf(messages, !isFps && !Enum.IsDefined(preset.Bots.JoinSlotSelection), "Bots",
            "Choose First, Last, or Random for player slot selection.");

        ErrorIf(messages, !TryHostAddress(preset.Network.BindAddress, out var isLoopback, out var isVpnOverlay), "Network",
            "Use a loopback, private LAN, or VPN (100.64.0.0/10, e.g. Tailscale) IPv4 address.");
        var network = preset.Network;
        ErrorIf(messages, !Enum.IsDefined(network.Hosting) || (isFps && network.IsInternet), "Network",
            "Choose a supported hosting mode. FPS matches support LAN / VPN only.");
        if (network.IsInternet)
        {
            ErrorIf(messages, isLoopback || isVpnOverlay, "Network",
                "Choose the PC's private LAN address for internet hosting. Forward ports to that address.");
            ErrorIf(messages, network.TcpPort == 0 || network.UdpPort == 0 || network.HttpPort == 0, "Network",
                "Internet hosting requires nonzero TCP, UDP and HTTP ports.");
            ErrorIf(messages, string.IsNullOrWhiteSpace(preset.ServerName), "Network", "Enter a server name.");
            ErrorIf(messages, preset.Bots.Enabled && !preset.Grid.Any(slot => slot.Mode != SlotMode.Spectator
                && (slot.Mode != SlotMode.Fixed || slot.DriverSteamIds.Count > 0)), "Grid",
                "Internet races need at least one driver slot. Change a fixed bot to Auto or Human.");
        }
        else if (isLoopback)
        {
            messages.Add(new(ValidationSeverity.Warning, "Network", "Loopback only allows clients on this PC. Select the host's LAN address for other computers."));
        }
        else if (isVpnOverlay)
        {
            messages.Add(new(ValidationSeverity.Information, "Network",
                "VPN address: only devices on the same VPN (e.g. your Tailscale network) can join. They won't see the server under Online -> LAN; they join by this address and the HTTP port."));
        }
        if (preset.Network.HttpPort == preset.Network.TcpPort)
        {
            messages.Add(new(ValidationSeverity.Error, "Network", "HTTP and TCP ports cannot be the same."));
        }
        if (!isFps && !string.IsNullOrWhiteSpace(preset.Network.AdminPassword)
            && preset.Network.AdminPassword.Trim() == preset.Network.JoinPassword.Trim())
        {
            messages.Add(new(network.IsInternet ? ValidationSeverity.Error : ValidationSeverity.Warning, "Network",
                "The admin and join passwords match. Everyone joining with this password gets server admin and in-game Race Control access."));
        }

        if (!isFps && !preset.Bots.Enabled)
        {
            messages.Add(new(ValidationSeverity.Information, "Bots", "Bots are disabled; every staged racing slot will be human-only."));
        }

        if (spectatorSlotCount > 0)
        {
            messages.Add(new(ValidationSeverity.Information, "Grid",
                $"{spectatorSlotCount} spectator connection slot(s) will be staged after the racing grid and require CSP spectating support."));
        }

        return new ValidationResult(messages);
    }

    /// <summary>With driver changes a team is the drivers sharing one car, so a team name may be on one car only.</summary>
    private static void ValidateTeamCars(List<ValidationMessage> messages, RaceControlPreset preset)
    {
        if (preset.Mode == EventMode.Fps || preset.Sessions.DriverSwapGraceMinutes <= 0)
            return;
        var rows = preset.Grid.Select((slot, index) => new TeamCarRow(index + 1, slot.TeamName, slot.Mode == SlotMode.Spectator));
        foreach (var (team, cars) in TeamCars.Conflicts(rows))
        {
            messages.Add(new(ValidationSeverity.Error, "Grid",
                $"Team \"{team}\" is on cars {string.Join(", ", cars)}. With driver changes a team shares one car: give each car its own team name."));
        }
    }

    private static void ValidateDriverReservations(List<ValidationMessage> messages, RaceControlPreset preset)
    {
        var reserved = preset.Grid.Select((slot, index) => (slot, index))
            .Where(entry => entry.slot.Mode != SlotMode.Spectator && entry.slot.DriverSteamIds.Count > 0)
            .ToArray();
        if (reserved.Length == 0)
            return;

        foreach (var duplicate in reserved
                     .SelectMany(entry => SteamIds.Normalize(entry.slot.DriverSteamIds).Select(id => (id, entry.index)))
                     .GroupBy(entry => entry.id)
                     .Where(group => group.Count() > 1))
        {
            messages.Add(new(ValidationSeverity.Warning, "Grid",
                $"Steam ID {duplicate.Key} is listed on entries {string.Join(", ", duplicate.Select(entry => entry.index + 1))}; that driver can take any of those cars."));
        }

        int teamCars = reserved.Count(entry => SteamIds.Normalize(entry.slot.DriverSteamIds).Count() > 1);
        messages.Add(new(ValidationSeverity.Information, "Grid",
            $"{reserved.Length} car(s) are reserved for listed drivers and are never driven by bots"
            + (teamCars > 0 && preset.Sessions.DriverSwapGraceMinutes > 0
                ? $"; {teamCars} team car(s) allow driver changes within {preset.Sessions.DriverSwapGraceMinutes} min."
                : ".")));
        if (teamCars > 0 && preset.Sessions.DriverSwapGraceMinutes == 0)
        {
            messages.Add(new(ValidationSeverity.Warning, "Sessions",
                "Team cars are listed but driver change time is 0, so a driver who leaves the race is classified DNF."));
        }
    }

    private static void ValidateFps(List<ValidationMessage> messages, RaceControlPreset preset, AcContentCatalog? catalog)
    {
        var fps = preset.Fps;
        ErrorIf(messages, !Enum.IsDefined(typeof(FpsVisualTheme), fps.Theme), "Fps.Theme",
            "FPS visual theme must be Blocks or Modern.");
        ErrorIf(messages, !Enum.IsDefined(fps.MatchType), "Fps.MatchType",
            "FPS match type must be FFA, TDM, Hardcore FFA, or Hardcore TDM.");
        ErrorIf(messages, fps.TimeLimitMinutes is < 1 or > 1440, "Fps", "Match duration must be 1..1440 minutes.");
        ErrorIf(messages, fps.KillLimit is < 1 or > 999, "Fps", "Match kill limit must be 1..999.");
        ErrorIf(messages, preset.Grid.Any(slot => !Enum.IsDefined(slot.FpsTeam)), "Grid.FpsTeam",
            "FPS team must be Auto, Team 1, or Team 2.");
        bool teamMatch = fps.MatchType is FpsMatchType.TeamDeathmatch
            or FpsMatchType.HardcoreTeamDeathmatch;
        var participants = preset.Grid.Where(slot => slot.Mode != SlotMode.Spectator).ToArray();
        ErrorIf(messages, teamMatch
                          && participants.All(slot => slot.FpsTeam != FpsTeamAssignment.Auto)
                          && (!participants.Any(slot => slot.FpsTeam == FpsTeamAssignment.Team1)
                              || !participants.Any(slot => slot.FpsTeam == FpsTeamAssignment.Team2)),
            "Grid.FpsTeam", "TDM requires both teams, or at least one Auto-balance slot.");
        ErrorIf(messages, fps.RespawnSeconds is < 0 or > 30, "Fps", "Respawn delay must be 0..30 seconds.");
        ErrorIf(messages, fps.SpawnProtectionSeconds is < 0 or > 10, "Fps", "Spawn protection must be 0..10 seconds.");
        ErrorIf(messages, fps.ArenaBoundsPaddingMeters is < 5 or > 100
                          || !double.IsFinite(fps.ArenaBoundsPaddingMeters),
            "Fps.ArenaBoundsPaddingMeters", "FPS arena bounds padding must be 5..100 metres.");
        ErrorIf(messages, fps.Bots.Health is < 50 or > 200, "Fps", "FPS participant health must be 50..200 HP.");
        ErrorIf(messages, fps.Bots.Difficulty is < 0 or > 1, "Fps", "FPS bot difficulty must be between 0 and 1.");
        ErrorIf(messages, fps.Bots.DifficultyVariancePercent is < 0 or > 100, "Fps", "FPS skill variance must be 0..100 percent.");
        ErrorIf(messages, fps.Bots.Aggression is < 0 or > 1, "Fps", "FPS bot aggression must be between 0 and 1.");
        ErrorIf(messages, fps.Bots.AggressionVariancePercent is < 0 or > 100, "Fps", "FPS aggression variance must be 0..100 percent.");
        ValidateLoadouts(messages, fps.Loadouts);

        var carrier = catalog?.Cars.FirstOrDefault(car => car.Id.Equals(fps.CarrierCarId, StringComparison.OrdinalIgnoreCase));
        ErrorIf(messages, catalog is not null && carrier is null, "Fps.CarrierCarId", $"FPS carrier car '{fps.CarrierCarId}' is not installed.");
        ErrorIf(messages, catalog is not null && carrier?.HasPhysics != true, "Fps.CarrierCarId", "The FPS carrier car needs data.acd or data/car.ini.");

        var arena = fps.Arena;
        ErrorIf(messages, arena is null, "Fps.Arena", "Prepare this layout as an FPS arena before launching it.");
        if (arena is null) return;

        ErrorIf(messages, arena.PreparationVersion != FpsArenaDefinition.CurrentPreparationVersion,
            "Fps.Arena", "The FPS arena was prepared by an incompatible version; prepare it again.");
        ErrorIf(messages, Math.Abs(arena.BoundsPaddingMeters
                                   - fps.ArenaBoundsPaddingMeters) > 0.001,
            "Fps.Arena", "FPS arena bounds padding changed; prepare the arena again.");
        ErrorIf(messages, !arena.TrackId.Equals(preset.TrackId, StringComparison.OrdinalIgnoreCase)
                          || !arena.LayoutId.Equals(preset.TrackLayoutId, StringComparison.OrdinalIgnoreCase),
            "Fps.Arena", "The prepared FPS arena does not match the selected layout.");
        ErrorIf(messages, arena.SpawnPoints.Count < 2, "Fps.Arena", "The FPS arena needs at least two safe spawn points.");
        ErrorIf(messages, arena.Navigation.Version != 1 || arena.Navigation.NodeCount <= 0
                          || arena.Navigation.ComponentCount <= 0
                          || arena.Navigation.ConnectedSpawnCount < 2,
            "Fps.Arena", "The FPS arena navigation is missing or has fewer than two connected spawns; prepare it again.");
        if (arena.Navigation.ConnectedSpawnCount >= 2
            && arena.Navigation.ConnectedSpawnCount < arena.SpawnPoints.Count)
            messages.Add(new(ValidationSeverity.Warning, "Fps.Arena",
                $"{arena.SpawnPoints.Count - arena.Navigation.ConnectedSpawnCount} FPS spawn(s) are isolated from the primary navigation component."));
        if (arena.Collision is not null)
            ErrorIf(messages, arena.Collision.Version != 1
                              || arena.Collision.TriangleCount <= 0
                              || arena.Collision.BvhNodeCount <= 0
                              || arena.Collision.BvhLeafCount <= 0
                              || arena.Collision.MaximumLeafTriangles is < 1 or > 8,
                "Fps.Arena",
                "The FPS arena collision BVH summary is invalid; prepare the arena again.");
        ErrorIf(messages, !Finite(arena.BoundsMin) || !Finite(arena.BoundsMax)
                          || arena.BoundsMin.X >= arena.BoundsMax.X
                          || arena.BoundsMin.Y >= arena.BoundsMax.Y
                          || arena.BoundsMin.Z >= arena.BoundsMax.Z,
            "Fps.Arena", "The FPS arena bounds are invalid.");
        ErrorIf(messages, arena.SpawnPoints.Any(spawn => !Finite(spawn.Position) || !double.IsFinite(spawn.YawRadians)),
            "Fps.Arena", "The FPS arena contains an invalid spawn point.");
        ErrorIf(messages, arena.OutOfBoundsSeconds is < 0.1 or > 30
                          || !double.IsFinite(arena.OutOfBoundsSeconds),
            "Fps.Arena", "The out-of-bounds return timer must be 0.1..30 seconds.");
        bool boundaryValid = arena.PlayableBoundary.Count == 0
                             || arena.PlayableBoundary.Count >= 3
                             && arena.PlayableBoundary.All(Finite)
                             && Math.Abs(BoundaryTwiceArea(arena.PlayableBoundary)) >= 0.02;
        ErrorIf(messages, !boundaryValid, "Fps.Arena",
            "The FPS playable boundary must be empty or a finite, non-degenerate polygon with at least three points.");
        if (boundaryValid && arena.PlayableBoundary.Count >= 3)
            ErrorIf(messages, arena.SpawnPoints.Any(spawn =>
                    !BoundaryContains(arena.PlayableBoundary, spawn.Position)),
                "Fps.Arena", "The FPS playable boundary excludes one or more spawn points.");
    }

    private static void ValidateLoadouts(List<ValidationMessage> messages, FpsLoadoutOptions loadouts)
    {
        ErrorIf(messages, loadouts.AllowedMainWeapons.Count == 0, "Fps.Loadouts", "Allow at least one main weapon.");
        ErrorIf(messages, loadouts.AllowedLethals.Count == 0, "Fps.Loadouts", "Allow at least one lethal.");
        ErrorIf(messages, loadouts.AllowedSecondaryWeapons.Count == 0, "Fps.Loadouts", "Allow at least one secondary weapon.");
        ErrorIf(messages, loadouts.AllowedMainWeapons.Any(value => !Enum.IsDefined(value)), "Fps.Loadouts", "The main-weapon allow-list contains an unknown item.");
        ErrorIf(messages, loadouts.AllowedLethals.Any(value => !Enum.IsDefined(value)), "Fps.Loadouts", "The lethal allow-list contains an unknown item.");
        ErrorIf(messages, loadouts.AllowedSecondaryWeapons.Any(value => !Enum.IsDefined(value)), "Fps.Loadouts", "The secondary-weapon allow-list contains an unknown item.");
        ValidateDefault("HumanDefault", loadouts.HumanDefault);
        ValidateDefault("BotDefault", loadouts.BotDefault);
        ErrorIf(messages, loadouts.AllowedFieldUpgrades.Count == 0 || loadouts.AllowedFieldUpgrades.Any(value => !Enum.IsDefined(value)),
            "Fps.Loadouts", "Allow at least one valid field upgrade.");
        ErrorIf(messages, loadouts.AllowedPerks.Any(value => value == FpsPerk.None || !Enum.IsDefined(value)),
            "Fps.Loadouts", "The perk allow-list contains an unknown or empty perk.");

        void ValidateDefault(string name, FpsLoadoutPreset loadout)
        {
            ErrorIf(messages, !loadouts.AllowedMainWeapons.Contains(loadout.MainWeapon), $"Fps.Loadouts.{name}", "The default main weapon must be allowed.");
            ErrorIf(messages, !loadouts.AllowedLethals.Contains(loadout.Lethal), $"Fps.Loadouts.{name}", "The default lethal must be allowed.");
            ErrorIf(messages, !loadouts.AllowedSecondaryWeapons.Contains(loadout.SecondaryWeapon), $"Fps.Loadouts.{name}", "The default secondary weapon must be allowed.");
            ErrorIf(messages, !loadouts.AllowedFieldUpgrades.Contains(loadout.FieldUpgrade), $"Fps.Loadouts.{name}", "The default field upgrade must be allowed.");
            var perks = loadout.Perks.Where(perk => perk != FpsPerk.None).ToArray();
            ErrorIf(messages, loadout.Perks.Count > 3 || perks.Distinct().Count() != perks.Length
                || perks.Any(perk => !loadouts.AllowedPerks.Contains(perk)), $"Fps.Loadouts.{name}", "Select up to three distinct allowed perks.");
        }
    }

    private static bool Finite(FpsPoint point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

    private static double BoundaryTwiceArea(IReadOnlyList<FpsPoint> boundary)
    {
        double result = 0;
        for (int index = 0; index < boundary.Count; index++)
        {
            var current = boundary[index];
            var next = boundary[(index + 1) % boundary.Count];
            result += current.X * next.Z - next.X * current.Z;
        }
        return result;
    }

    private static bool BoundaryContains(IReadOnlyList<FpsPoint> boundary, FpsPoint point)
    {
        bool inside = false;
        int previous = boundary.Count - 1;
        for (int current = 0; current < boundary.Count; current++)
        {
            var a = boundary[previous];
            var b = boundary[current];
            bool crosses = (a.Z > point.Z) != (b.Z > point.Z)
                           && point.X < (b.X - a.X) * (point.Z - a.Z)
                           / (b.Z - a.Z) + a.X;
            if (crosses) inside = !inside;
            previous = current;
        }
        return inside;
    }

    public static bool TryPrivateAddress(string text, out bool isLoopback)
    {
        isLoopback = false;
        if (!IPAddress.TryParse(text, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        isLoopback = bytes[0] == 127;
        return isLoopback || bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    /// <summary>
    /// Shared address space 100.64.0.0/10 (RFC 6598). VPN overlays such as Tailscale use it, so
    /// friends can race over the internet without port forwarding. It is never publicly routed.
    /// </summary>
    public static bool IsVpnOverlayAddress(string text)
        => IPAddress.TryParse(text, out var address)
           && address.AddressFamily == AddressFamily.InterNetwork
           && address.GetAddressBytes() is [100, >= 64 and <= 127, _, _];

    /// <summary>
    /// Addresses the game server may listen on: loopback, RFC 1918 LAN, or a VPN overlay address.
    /// Never the 0.0.0.0 wildcard or a public address.
    /// </summary>
    public static bool TryHostAddress(string text, out bool isLoopback, out bool isVpnOverlay)
    {
        isVpnOverlay = false;
        if (TryPrivateAddress(text, out isLoopback))
            return true;
        isVpnOverlay = IsVpnOverlayAddress(text);
        return isVpnOverlay;
    }

    private static void ErrorIf(List<ValidationMessage> messages, bool condition, string field, string message)
    {
        if (condition)
        {
            messages.Add(new(ValidationSeverity.Error, field, message));
        }
    }
}
