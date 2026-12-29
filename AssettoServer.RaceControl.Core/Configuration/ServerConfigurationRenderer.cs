using System.Globalization;
using System.Text;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Configuration;

public sealed record RenderedServerConfiguration(
    IniDocument ServerConfiguration,
    IniDocument EntryList,
    string ExtraConfiguration,
    IReadOnlyList<GridSlotPreset> EffectiveGrid,
    AcTrackLayout Track,
    IReadOnlyList<AcCar> Cars,
    IReadOnlyList<AcCar> RacingCars,
    IReadOnlyList<int>? SourceSlotIndexes = null);

public sealed class ServerConfigurationRenderer
{
    internal static string? DriverFallbackReason(RaceControlPreset preset)
    {
        // A host can point a newer launcher at a pre-model server with the same version.
        return Release.ReleaseIdentity.IsReleaseBuild || File.Exists(Path.Combine(preset.ServerPayloadPath, "race-control-server.json"))
            ? Release.ReleaseIdentity.ValidateServer(preset.ServerPayloadPath, requireLearnedRacecraft: true)
            : null;
    }

    public RenderedServerConfiguration Render(RaceControlPreset preset, AcContentCatalog catalog,
        int? physicalGridSlotLimit = null, RaceStartRequirement? startRequirement = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(catalog);
        if (preset.SessionSelectionError() is { } error)
            throw new InvalidOperationException(error);
        var track = catalog.Tracks.Single(candidate =>
            candidate.TrackId.Equals(preset.TrackId, StringComparison.OrdinalIgnoreCase)
            && candidate.LayoutId.Equals(preset.TrackLayoutId, StringComparison.OrdinalIgnoreCase));
        var slotLimit = track.PitBoxes;
        if (physicalGridSlotLimit.HasValue)
            slotLimit = Math.Min(slotLimit, physicalGridSlotLimit.Value);
        var order = EffectiveSlotOrder(preset.Grid, preset.Mode, slotLimit);
        var grid = order.Select(index => Clone(preset.Grid[index])).ToArray();
        var requirement = startRequirement ?? RaceStartRequirement.Resolve(preset);
        if (requirement.Validate(preset, grid) is { } waitError)
            throw new InvalidOperationException(waitError);
        var racingGrid = grid.Where(slot => slot.Mode != SlotMode.Spectator).ToArray();
        if (racingGrid.Length < 2)
            throw new InvalidOperationException("The selected layout exposes fewer than two physical race-grid positions.");
        if (preset.Mode == EventMode.Fps)
        {
            foreach (var slot in grid)
                slot.CarId = preset.Fps.CarrierCarId;
        }
        var cars = grid.Select(slot => catalog.Cars.Single(car => car.Id.Equals(slot.CarId, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(car => car.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(car => car.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var racingCars = racingGrid
            .Select(slot => catalog.Cars.Single(car => car.Id.Equals(slot.CarId, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(car => car.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(car => car.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var weather = catalog.Weather.FirstOrDefault(candidate =>
                candidate.Id.Equals(preset.Conditions.WeatherId, StringComparison.OrdinalIgnoreCase))
            ?? catalog.Weather.FirstOrDefault(candidate => candidate.Id.Equals("3_clear", StringComparison.OrdinalIgnoreCase))
            ?? catalog.Weather.FirstOrDefault();
        var weatherGraphics = weather is null
            ? "3_clear"
            : weather.WeatherFxType.HasValue
                ? $"{weather.Id}_type={weather.WeatherFxType.Value}"
                : weather.Id;

        foreach (var slot in grid)
        {
            var car = cars.Single(candidate => candidate.Id.Equals(slot.CarId, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(slot.SkinId))
            {
                slot.SkinId = car.Skins.FirstOrDefault()?.Id ?? string.Empty;
            }
        }

        return new(
            RenderServerConfiguration(preset, track, grid, cars, weatherGraphics),
            RenderEntryList(preset, grid),
            RenderExtraConfiguration(preset, track, racingCars, requirement, racingGrid),
            grid,
            track,
            cars,
            racingCars,
            order);
    }

    /// <summary>
    /// The preset grid rows that make up the server's entry list, in session id order: racing rows
    /// (capped by pit boxes, and 32 for FPS) followed by spectator rows. Entry n is server session id n.
    /// </summary>
    public static IReadOnlyList<int> EffectiveSlotOrder(IReadOnlyList<GridSlotPreset> grid, EventMode mode, int slotLimit)
    {
        var racing = Enumerable.Range(0, grid.Count)
            .Where(index => grid[index].Mode != SlotMode.Spectator)
            .Take(mode == EventMode.Fps ? 32 : int.MaxValue)
            .Take(slotLimit)
            .ToArray();
        var spectators = Enumerable.Range(0, grid.Count)
            .Where(index => grid[index].Mode == SlotMode.Spectator)
            .Take(Math.Max(0, 254 - racing.Length));
        return racing.Concat(spectators).ToArray();
    }

    private static IniDocument RenderServerConfiguration(
        RaceControlPreset preset,
        AcTrackLayout track,
        IReadOnlyList<GridSlotPreset> grid,
        IReadOnlyList<AcCar> cars,
        string weatherGraphics)
    {
        var ini = new IniDocument();
        Set(ini, "SERVER", "NAME", preset.ServerName);
        Set(ini, "SERVER", "CARS", string.Join(';', cars.Select(car => car.Id)));
        Set(ini, "SERVER", "TRACK", track.TrackId);
        Set(ini, "SERVER", "CONFIG_TRACK", track.LayoutId);
        Set(ini, "SERVER", "SUN_ANGLE", preset.Conditions.SunAngleDegrees);
        Set(ini, "SERVER", "PASSWORD", preset.Network.JoinPassword);
        Set(ini, "SERVER", "ADMIN_PASSWORD", preset.Network.AdminPassword);
        Set(ini, "SERVER", "UDP_PORT", preset.Network.UdpPort);
        Set(ini, "SERVER", "TCP_PORT", preset.Network.TcpPort);
        Set(ini, "SERVER", "HTTP_PORT", preset.Network.HttpPort);
        Set(ini, "SERVER", "CLIENT_SEND_INTERVAL_HZ", preset.Mode == EventMode.Fps ? 60 : preset.Bots.UpdateHz);
        Set(ini, "SERVER", "LOOP_MODE", 1);
        Set(ini, "SERVER", "FUEL_RATE", preset.Rules.FuelRatePercent);
        Set(ini, "SERVER", "DAMAGE_MULTIPLIER", preset.Rules.DamageRatePercent);
        Set(ini, "SERVER", "TYRE_WEAR_RATE", preset.Rules.TyreWearRatePercent);
        Set(ini, "SERVER", "ALLOWED_TYRES_OUT", preset.Rules.AllowedTyresOut);
        Set(ini, "SERVER", "ABS_ALLOWED", preset.Rules.AbsAllowed);
        Set(ini, "SERVER", "TC_ALLOWED", preset.Rules.TractionControlAllowed);
        Set(ini, "SERVER", "STABILITY_ALLOWED", Bool(preset.Rules.StabilityControlAllowed));
        Set(ini, "SERVER", "AUTOCLUTCH_ALLOWED", Bool(preset.Rules.AutoClutchAllowed));
        Set(ini, "SERVER", "TYRE_BLANKETS_ALLOWED", Bool(preset.Rules.TyreBlanketsAllowed));
        Set(ini, "SERVER", "FORCE_VIRTUAL_MIRROR", Bool(preset.Rules.VirtualMirrorAllowed));
        var racingSlotCount = grid.Count(slot => slot.Mode != SlotMode.Spectator);
        Set(ini, "SERVER", "REVERSED_GRID_RACE_POSITIONS", preset.Sessions.RaceEnabled && preset.Sessions.ReverseGrid ? racingSlotCount : 0);
        Set(ini, "SERVER", "REGISTER_TO_LOBBY",
            preset.Mode == EventMode.Racing && preset.Network.Hosting == HostingMode.Public ? 1 : 0);
        Set(ini, "SERVER", "MAX_CLIENTS", grid.Count);
        Set(ini, "SERVER", "RACE_OVER_TIME", preset.Sessions.RaceOverTimeSeconds);
        Set(ini, "SERVER", "RESULT_SCREEN_TIME", preset.Sessions.ResultScreenSeconds);
        Set(ini, "SERVER", "TIME_OF_DAY_MULT", 1);
        Set(ini, "SERVER", "WELCOME_MESSAGE", "welcome.txt");

        if (preset.Mode == EventMode.Fps)
        {
            Set(ini, "PRACTICE", "NAME", "FPS match carrier session");
            Set(ini, "PRACTICE", "TIME", 1440);
            Set(ini, "PRACTICE", "IS_OPEN", 1);
            Set(ini, "PRACTICE", "INFINITE", 1);
        }
        else if (preset.Sessions.PracticeEnabled)
        {
            Set(ini, "PRACTICE", "NAME", "Practice");
            Set(ini, "PRACTICE", "TIME", preset.Sessions.PracticeMinutes);
            Set(ini, "PRACTICE", "IS_OPEN", 1);
            Set(ini, "PRACTICE", "INFINITE", 0);
        }

        if (preset.Mode != EventMode.Fps && preset.Sessions.QualifyingEnabled)
        {
            Set(ini, "QUALIFY", "NAME", "Qualifying");
            Set(ini, "QUALIFY", "TIME", preset.Sessions.QualifyingMinutes);
            Set(ini, "QUALIFY", "IS_OPEN", 1);
        }

        if (preset.Mode != EventMode.Fps && preset.Sessions.RaceEnabled)
        {
            Set(ini, "RACE", "NAME", track.IsPointToPoint ? "Hillclimb" : $"{preset.Sessions.RaceLaps}-lap race");
            Set(ini, "RACE", "TIME", 0);
            Set(ini, "RACE", "LAPS", track.IsPointToPoint ? 1 : preset.Sessions.RaceLaps);
            Set(ini, "RACE", "WAIT_TIME", 20);
            Set(ini, "RACE", "IS_OPEN", preset.Bots.AllowMidRaceTakeover ? 1 : 0);
        }

        Set(ini, "DYNAMIC_TRACK", "SESSION_START", preset.Conditions.StartingGripPercent);
        Set(ini, "DYNAMIC_TRACK", "RANDOMNESS", preset.Conditions.GripRandomnessPercent);
        Set(ini, "DYNAMIC_TRACK", "SESSION_TRANSFER", preset.Conditions.GripTransferPercent);
        Set(ini, "DYNAMIC_TRACK", "LAP_GAIN", preset.Conditions.LapsPerGripIncrease);

        Set(ini, "WEATHER_0", "GRAPHICS", weatherGraphics);
        Set(ini, "WEATHER_0", "BASE_TEMPERATURE_AMBIENT", preset.Conditions.AmbientTemperatureCelsius);
        Set(ini, "WEATHER_0", "BASE_TEMPERATURE_ROAD", preset.Conditions.RoadTemperatureCelsius - preset.Conditions.AmbientTemperatureCelsius);
        Set(ini, "WEATHER_0", "VARIATION_AMBIENT", 0);
        Set(ini, "WEATHER_0", "VARIATION_ROAD", 0);
        Set(ini, "WEATHER_0", "WIND_BASE_SPEED_MIN", preset.Conditions.WindMinKmh);
        Set(ini, "WEATHER_0", "WIND_BASE_SPEED_MAX", preset.Conditions.WindMaxKmh);
        Set(ini, "WEATHER_0", "WIND_BASE_DIRECTION", preset.Conditions.WindDirectionDegrees);
        Set(ini, "WEATHER_0", "WIND_VARIATION_DIRECTION", 0);
        return ini;
    }

    private static IniDocument RenderEntryList(RaceControlPreset preset, IReadOnlyList<GridSlotPreset> grid)
    {
        var ini = new IniDocument();
        for (var index = 0; index < grid.Count; index++)
        {
            var slot = grid[index];
            var section = $"CAR_{index}";
            Set(ini, section, "MODEL", slot.CarId);
            Set(ini, section, "SKIN", slot.SkinId);
            Set(ini, section, "SPECTATOR_MODE", slot.Mode == SlotMode.Spectator ? 1 : 0);
            Set(ini, section, "DRIVERNAME", slot.DriverName);
            Set(ini, section, "TEAM", slot.TeamName);
            Set(ini, section, "GUID", RenderGuids(preset, slot));
            Set(ini, section, "BALLAST", slot.BallastKg);
            Set(ini, section, "RESTRICTOR", slot.RestrictorPercent);
            Set(ini, section, "NATION", slot.NationCode);
            // A car reserved for named drivers is theirs alone: no bot drives it before or between stints.
            Set(ini, section, "AI", preset.Mode == EventMode.Fps || RenderGuids(preset, slot).Length > 0 ? "none"
                : preset.Bots.Enabled ? AiValue(slot.Mode) : "none");
            Set(ini, section, "AI_DIFFICULTY", OptionalRacecraftValue(slot.Difficulty));
            Set(ini, section, "AI_AGGRESSION", OptionalRacecraftValue(slot.Aggression));
            if (preset.Mode == EventMode.Fps)
            {
                Set(ini, section, "FPS_ROLE", FpsRole(slot.Mode));
                Set(ini, section, "FPS_TEAM", slot.FpsTeam);
            }
        }

        return ini;
    }

    private static string RenderExtraConfiguration(RaceControlPreset preset, AcTrackLayout track, IReadOnlyList<AcCar> cars,
        RaceStartRequirement startRequirement, IReadOnlyList<GridSlotPreset> racingGrid)
    {
        var invariant = CultureInfo.InvariantCulture;
        var builder = new StringBuilder();
        Line($"NetworkBindAddress: {Yaml(preset.Network.BindAddress)}");
        if (preset.Mode == EventMode.Racing && preset.Network.ReviewDownloads)
            Line("EnableServerDetails: true");
        bool internet = preset.Mode == EventMode.Racing && preset.Network.IsInternet;
        // Only a staged AI=auto entry can be taken over. Reserved cars render as AI=none.
        int auto = preset.Mode == EventMode.Racing && preset.Bots.Enabled
            ? racingGrid.Count(slot => slot.Mode == SlotMode.Auto && RenderGuids(preset, slot).Length == 0) : 0;
        bool midRaceTakeover = preset.Sessions.RaceEnabled && auto > 0 && preset.Bots.AllowMidRaceTakeover;
        Line($"UseSteamAuth: {Lower(internet)}");
        Line($"EnableUPnP: {Lower(internet && preset.Network.EnableUpnp)}");
        if (internet)
        {
            Line("RaceControlInternet: true");
            int fixedBots = preset.Bots.Enabled
                ? racingGrid.Count(slot => slot.Mode == SlotMode.Fixed && RenderGuids(preset, slot).Length == 0) : 0;
            if (fixedBots == racingGrid.Count)
                throw new InvalidOperationException("Internet races need at least one driver slot. Change a fixed bot to Auto or Human.");
            int drivers = racingGrid.Count - fixedBots;
            var details = new List<string> { $"{racingGrid.Count}-car grid", drivers == 1 ? "1 driver slot" : $"{drivers} driver slots" };
            if (fixedBots > 0) details.Add($"{fixedBots} fixed AI");
            if (auto > 0) details.Add(auto == 1 ? "1 Auto slot" : $"{auto} Auto slots");
            if (fixedBots + auto > 0) details.Add($"Starting AI skill {Math.Round(preset.Bots.Difficulty * 100)}%");
            if (midRaceTakeover) details.Add("Mid-race takeover");
            Line($"ServerDescription: {Yaml(string.Join(" · ", details))}");
        }
        Line("IgnoreConfigurationErrors:");
        Line("  MissingTrackParams: true");
        Line($"MinimumCSPVersion: {(preset.Mode == EventMode.Fps ? 4053 : 2651)}");
        Line($"EnableAi: {Lower(preset.Mode != EventMode.Fps && preset.Bots.Enabled)}");
        if (preset.Mode != EventMode.Fps)
            Line($"DriverSwapGraceSeconds: {Math.Clamp(preset.Sessions.DriverSwapGraceMinutes, 0, 60) * 60}");
        if (startRequirement.Count > 0)
        {
            Line($"RequiredRacePlayers: {startRequirement.Count}");
            if (startRequirement.RegisteredDrivers.Count > 0)
                Line($"RegisteredRaceDrivers: [{string.Join(", ", startRequirement.RegisteredDrivers)}]");
        }
        bool raceBots = preset.Mode != EventMode.Fps && preset.Bots.Enabled;
        var profiles = cars.Select(car => VehicleProfile.From(car, raceBots)).ToArray();
        Line("AiParams:");
        Line($"  Behavior: {(raceBots ? "Race" : "Traffic")}");
        Line("  AutoAssignTrafficCars: false");
        Line("  HideAiCars: false");
        Line($"  UseParodyNames: {Lower(preset.Bots.UseParodyNames)}");
        Line($"  NamePrefix: {Yaml(preset.Bots.NamePrefix)}");
        Line($"  MaxSpeedKph: {profiles.Max(profile => profile.TopSpeedKph).ToString("0.###", invariant)}");
        if (raceBots)
            Line("  MaxSpeedVariationPercent: 0");
        Line("  Race:");
        if (raceBots && preset.Bots.DriverModel == RaceDriverModel.LearnedRacecraft
            && DriverFallbackReason(preset) == null)
            Line($"    DriverModel: {preset.Bots.DriverModel}");
        if (raceBots && preset.Bots.FullSpeedOnStraights)
            Line("    FullSpeedOnStraights: true");
        Line($"    Difficulty: {preset.Bots.Difficulty.ToString("0.00", invariant)}");
        Line($"    DifficultyVariancePercent: {preset.Bots.DifficultyVariancePercent.ToString("0.##", invariant)}");
        Line($"    Aggression: {preset.Bots.Aggression.ToString("0.00", invariant)}");
        Line($"    AggressionVariancePercent: {preset.Bots.AggressionVariancePercent.ToString("0.##", invariant)}");
        Line($"    StartSplinePointId: {(track.IsPointToPoint ? 0 : preset.Bots.StartSplinePointId)}");
        Line($"    GridSpacingMeters: {preset.Bots.GridSpacingMeters.ToString("0.###", invariant)}");
        Line($"    UpdateHz: {preset.Bots.UpdateHz}");
        Line("    Physics:");
        Line($"      Fidelity: {preset.Bots.PhysicsFidelity}");
        Line("      AssetFile: race-physics.bin");
        Line($"      Friction: {preset.Bots.SurfaceFriction.ToString("0.###", invariant)}");
        Line($"    AllowMidRaceBotTakeover: {Lower(midRaceTakeover)}");
        Line($"    JoinSlotSelection: {preset.Bots.JoinSlotSelection}");
        Line($"    RestartSessionOnFirstHumanConnect: {Lower(startRequirement.Count == 0 && preset.Mode != EventMode.Fps && preset.Bots.Enabled && preset.Bots.RestartWhenFirstHumanConnects)}");
        if (raceBots)
        {
            Line("    VehicleProfiles:");
            foreach (var profile in profiles)
            {
                var performance = profile.Performance;
                Line($"      - Model: {Yaml(profile.Model)}");
                Line(performance == default ? "        Source: ui_car.json" : "        Source: ui_car.json + car physics");
                Line($"        MassKg: {profile.MassKg.ToString("0.###", invariant)}");
                Line($"        PowerKw: {profile.PowerKw.ToString("0.###", invariant)}");
                Line($"        TopSpeedKph: {profile.TopSpeedKph.ToString("0.###", invariant)}");
                Line($"        ZeroToHundredSeconds: {profile.ZeroToHundredSeconds.ToString("0.###", invariant)}");
                Line($"        MaxBrakeDeceleration: {(performance.BrakeDeceleration ?? 8.5f).ToString("0.###", invariant)}");
                Line($"        LateralGripG: {(performance.LateralGripG ?? 1f).ToString("0.0##", invariant)}");
                Line("        TyreDiameterMeters: 0.65");
                var gearing = performance.Gearing;
                Line($"        EngineIdleRpm: {gearing.IdleRpm ?? 900}");
                Line($"        EngineMaxRpm: {gearing.Limiter ?? 7000}");
                Line($"        GearCount: {gearing.GearCount ?? 6}");
                if (gearing.RpmPerKph is { } ratios)
                {
                    Line($"        UpshiftRpm: {gearing.UpshiftRpm}");
                    Line($"        GearRpmPerKph: [{string.Join(", ", ratios.Select(r => r.ToString("R", invariant)))}]");
                }
            }
        }

        if (preset.Mode == EventMode.Fps)
        {
            var fps = preset.Fps;
            var arena = fps.Arena ?? throw new InvalidOperationException("Prepare the selected layout as an FPS arena before staging it.");
            Line("Fps:");
            Line("  Enabled: true");
            Line($"  Theme: {fps.Theme}");
            Line($"  MatchType: {fps.MatchType}");
            Line($"  TimeLimitMinutes: {fps.TimeLimitMinutes}");
            Line($"  KillLimit: {fps.KillLimit}");
            Line($"  RespawnSeconds: {fps.RespawnSeconds.ToString("0.###", invariant)}");
            Line($"  SpawnProtectionSeconds: {fps.SpawnProtectionSeconds.ToString("0.###", invariant)}");
            Line($"  HeadshotsOnly: {Lower(fps.HeadshotsOnly)}");
            Line($"  InfiniteSprint: {Lower(fps.InfiniteSprint)}");
            Line($"  DisableHealthRegeneration: {Lower(fps.DisableHealthRegeneration)}");
            Line($"  StartWithBotsOnly: {Lower(fps.StartWithBotsOnly)}");
            Line("  Bots:");
            Line($"    Difficulty: {fps.Bots.Difficulty.ToString("0.###", invariant)}");
            Line($"    DifficultyVariancePercent: {fps.Bots.DifficultyVariancePercent.ToString("0.###", invariant)}");
            Line($"    Aggression: {fps.Bots.Aggression.ToString("0.###", invariant)}");
            Line($"    AggressionVariancePercent: {fps.Bots.AggressionVariancePercent.ToString("0.###", invariant)}");
            Line($"    Health: {fps.Bots.Health}");
            Line("  Loadouts:");
            Values("AllowedMainWeapons", fps.Loadouts.AllowedMainWeapons, 4);
            Values("AllowedLethals", fps.Loadouts.AllowedLethals, 4);
            Values("AllowedSecondaryWeapons", fps.Loadouts.AllowedSecondaryWeapons, 4);
            Values("AllowedFieldUpgrades", fps.Loadouts.AllowedFieldUpgrades, 4);
            Values("AllowedPerks", fps.Loadouts.AllowedPerks, 4);
            Loadout("HumanDefault", fps.Loadouts.HumanDefault, 4);
            Loadout("BotDefault", fps.Loadouts.BotDefault, 4);
            Line("  Arena:");
            Line("    GeometryPath: fps-arena-geometry.bin");
            Line("    NavigationPath: fps-arena-navigation.bin");
            Point("BoundsMin", arena.BoundsMin, 4);
            Point("BoundsMax", arena.BoundsMax, 4);
            Line($"    OutOfBoundsSeconds: {arena.OutOfBoundsSeconds.ToString("0.###", invariant)}");
            if (arena.PlayableBoundary.Count > 0)
            {
                Line("    PlayableBoundary:");
                foreach (var point in arena.PlayableBoundary)
                {
                    Line($"      - X: {point.X.ToString("0.######", invariant)}");
                    Line($"        Y: {point.Y.ToString("0.######", invariant)}");
                    Line($"        Z: {point.Z.ToString("0.######", invariant)}");
                }
            }
            Line("    SpawnPoints:");
            foreach (var spawn in arena.SpawnPoints)
            {
                Line("      - Position:");
                Line($"          X: {spawn.Position.X.ToString("0.######", invariant)}");
                Line($"          Y: {spawn.Position.Y.ToString("0.######", invariant)}");
                Line($"          Z: {spawn.Position.Z.ToString("0.######", invariant)}");
                Line($"        YawRadians: {spawn.YawRadians.ToString("0.######", invariant)}");
            }

            void Point(string name, FpsPoint point, int spaces)
            {
                var prefix = new string(' ', spaces);
                Line($"{prefix}{name}:");
                Line($"{prefix}  X: {point.X.ToString("0.######", invariant)}");
                Line($"{prefix}  Y: {point.Y.ToString("0.######", invariant)}");
                Line($"{prefix}  Z: {point.Z.ToString("0.######", invariant)}");
            }

            void Values<T>(string name, IEnumerable<T> values, int spaces) where T : struct, Enum
            {
                var prefix = new string(' ', spaces);
                Line($"{prefix}{name}: [{string.Join(", ", values)}]");
            }

            void Loadout(string name, FpsLoadoutPreset loadout, int spaces)
            {
                var prefix = new string(' ', spaces);
                Line($"{prefix}{name}:");
                Line($"{prefix}  MainWeapon: {loadout.MainWeapon}");
                Line($"{prefix}  Lethal: {loadout.Lethal}");
                Line($"{prefix}  SecondaryWeapon: {loadout.SecondaryWeapon}");
                Line($"{prefix}  FieldUpgrade: {loadout.FieldUpgrade}");
                Values("Perks", loadout.Perks, spaces + 2);
            }
        }

        return builder.ToString();

        void Line(string line) => builder.AppendLine(line);
    }

    /// <summary>
    /// Driver reservations for racing entries only; FPS and spectator slots stay open to anyone.
    /// </summary>
    internal static string RenderGuids(RaceControlPreset preset, GridSlotPreset slot)
        => preset.Mode == EventMode.Fps || slot.Mode == SlotMode.Spectator
            ? string.Empty
            : string.Join(';', SteamIds.Normalize(slot.DriverSteamIds));

    private static GridSlotPreset Clone(GridSlotPreset source) => new()
    {
        DriverSteamIds = [.. source.DriverSteamIds],
        CarId = source.CarId,
        SkinId = source.SkinId,
        DriverName = source.DriverName,
        TeamName = source.TeamName,
        NationCode = source.NationCode,
        BallastKg = source.BallastKg,
        RestrictorPercent = source.RestrictorPercent,
        Difficulty = source.Difficulty,
        Aggression = source.Aggression,
        Mode = source.Mode,
        FpsTeam = source.FpsTeam,
    };

    private static string AiValue(SlotMode mode) => mode switch
    {
        SlotMode.Auto => "auto",
        SlotMode.Fixed => "fixed",
        _ => "none",
    };

    private static string FpsRole(SlotMode mode) => mode switch
    {
        SlotMode.Auto => "Auto",
        SlotMode.Fixed => "Bot",
        SlotMode.None => "Human",
        SlotMode.Spectator => "Spectator",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    private static void Set(IniDocument document, string section, string key, object value) => document.Set(section, key, value);
    private static int Bool(bool value) => value ? 1 : 0;
    private static string Lower(bool value) => value ? "true" : "false";
    private static string OptionalRacecraftValue(double? value) => value.HasValue
        ? value.Value.ToString("0.###", CultureInfo.InvariantCulture)
        : "-1";
    private static string Yaml(string value) => $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";

    private sealed record VehicleProfile(string Model, double MassKg, double PowerKw, double TopSpeedKph,
        double ZeroToHundredSeconds, AcCarPhysicsReader.Performance Performance)
    {
        public static VehicleProfile From(AcCar car, bool raceBots)
        {
            var performance = raceBots
                ? AcCarPhysicsReader.ReadPerformance(car.RootPath, car.Id, car.MassKg is null)
                : default;
            var mass = Math.Clamp(car.MassKg ?? performance.MassKg ?? 1200, 300, 5000);
            var powerKw = Math.Clamp((car.PowerHp ?? 147.5) * 0.745699872, 5, 2000);
            var topSpeed = Math.Clamp(car.TopSpeedKmh ?? performance.Gearing.TopGearKph ?? 200, 40, 600);
            var acceleration = Math.Clamp(8 * (mass / 1200) * Math.Sqrt(110 / powerKw), 1.5, 60);
            return new(car.Id, mass, powerKw, topSpeed, acceleration, performance);
        }
    }
}
