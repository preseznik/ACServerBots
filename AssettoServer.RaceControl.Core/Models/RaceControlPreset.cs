using System.Text.Json;
using System.Text.Json.Serialization;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Models;

public sealed class RaceControlPreset
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Guid Id { get; set; } = Guid.NewGuid();
    public EventMode Mode { get; set; } = EventMode.Racing;
    public string Name { get; set; } = "New LAN race";
    public string ServerName { get; set; } = "AssettoServer LAN Race";
    public string AssettoCorsaRoot { get; set; } = @"C:\Program Files (x86)\Steam\steamapps\common\assettocorsa";
    public string ServerPayloadPath { get; set; } = string.Empty;
    public string TrackId { get; set; } = "magione";
    public string TrackLayoutId { get; set; } = string.Empty;
    public List<GridSlotPreset> Grid { get; set; } = [];
    public SessionOptions Sessions { get; set; } = new();
    public RuleOptions Rules { get; set; } = new();
    public ConditionOptions Conditions { get; set; } = new();
    public BotOptions Bots { get; set; } = new();
    public FpsOptions Fps { get; set; } = new();
    public NetworkOptions Network { get; set; } = new();
    public RegistrationOptions Registration { get; set; } = new();

    public string? SessionSettingsError()
    {
        if (Mode != EventMode.Racing) return null;
        if (!Sessions.PracticeEnabled && !Sessions.QualifyingEnabled && !Sessions.RaceEnabled)
            return "Select at least one session: Practice, Qualifying or Race.";
        if (Sessions.RaceOverTimeSeconds < 0)
            return "The race finish window must be zero seconds or longer.";
        if (Sessions.ResultScreenSeconds < 1)
            return "The results screen must last at least one second.";
        return null;
    }

    // Keep an independent snapshot of the event that actually launched. The editor stays mutable.
    public RaceControlPreset ForStaging(bool forceLan = false)
    {
        var copy = JsonSerializer.SerializeToElement(this).Deserialize<RaceControlPreset>()!;
        if (forceLan || Mode != EventMode.Racing)
            copy.Network = Network with { Hosting = HostingMode.Lan, EnableUpnp = false, ReviewDownloads = false };
        return copy;
    }

    // Only the active event's Grid page participates in Restart. Keep the staged track,
    // hosting permissions and other settings, even if a different event is being edited.
    public RaceControlPreset? ForGridRestart(RaceControlPreset editor)
    {
        if (Id != editor.Id || Mode != editor.Mode)
            return null;

        var rows = JsonSerializer.SerializeToElement(editor.Grid);
        if (JsonElement.DeepEquals(JsonSerializer.SerializeToElement(Grid), rows)
            && Sessions.ExpectedPlayers == editor.Sessions.ExpectedPlayers
            && Sessions.ManualPlayerCount == editor.Sessions.ManualPlayerCount)
            return null;

        var copy = ForStaging();
        copy.Grid = rows.Deserialize<List<GridSlotPreset>>()!;
        copy.Sessions.ExpectedPlayers = editor.Sessions.ExpectedPlayers;
        copy.Sessions.ManualPlayerCount = editor.Sessions.ManualPlayerCount;
        return copy;
    }

    public static RaceControlPreset CreateDefault(string acRoot, string serverPayloadPath)
    {
        return new RaceControlPreset
        {
            AssettoCorsaRoot = acRoot,
            ServerPayloadPath = serverPayloadPath,
            Grid =
            [
                new() { DriverName = "Bot 01", Mode = SlotMode.Auto },
                new() { DriverName = "Bot 02", Mode = SlotMode.Auto },
            ],
        };
    }
}

/// <summary>Player pre-registration for this event through the Web GUI (Steam sign-in).</summary>
public sealed class RegistrationOptions
{
    public bool IsOpen { get; set; }
    public DateTimeOffset? ScheduledStart { get; set; }
    public string Note { get; set; } = string.Empty;
}

public enum EventMode
{
    Racing,
    Fps,
}

public sealed class GridSlotPreset
{
    public string CarId { get; set; } = "bmw_m3_e30";
    public string SkinId { get; set; } = string.Empty;
    public string DriverName { get; set; } = "Bot";
    public string TeamName { get; set; } = "Race Control";
    public string NationCode { get; set; } = string.Empty;
    public int BallastKg { get; set; }
    public int RestrictorPercent { get; set; }
    public double? Difficulty { get; set; }
    public double? Aggression { get; set; }
    public SlotMode Mode { get; set; } = SlotMode.Auto;
    public FpsTeamAssignment FpsTeam { get; set; } = FpsTeamAssignment.Auto;
    /// <summary>
    /// SteamID64s of the drivers this car is reserved for (entry_list GUID). Two or more make a team
    /// car whose drivers can swap during a race. A reserved car is never driven by a bot.
    /// </summary>
    public List<string> DriverSteamIds { get; set; } = [];
}

public enum SlotMode
{
    Auto,
    Fixed,
    None,
    Spectator,
}

public sealed class SessionOptions
{
    public bool PracticeEnabled { get; set; } = true;
    public int PracticeMinutes { get; set; } = 10;
    public bool QualifyingEnabled { get; set; }
    public int QualifyingMinutes { get; set; } = 10;
    public bool RaceEnabled { get; set; } = true;
    public int RaceLaps { get; set; } = 3;
    public int RaceOverTimeSeconds { get; set; } = 60;
    public int ResultScreenSeconds { get; set; } = 30;
    public bool ReverseGrid { get; set; }
    public ExpectedPlayersMode ExpectedPlayers { get; set; }
    public int ManualPlayerCount { get; set; } = 2;
    /// <summary>
    /// How long a reserved car keeps its race result after its driver leaves, so a listed teammate can
    /// take over. 0 disables driver changes.
    /// </summary>
    public int DriverSwapGraceMinutes { get; set; } = 5;
}

public enum ExpectedPlayersMode
{
    Off,
    Manual,
    Registered,
}

public sealed class RuleOptions
{
    public int FuelRatePercent { get; set; }
    public int DamageRatePercent { get; set; }
    public int TyreWearRatePercent { get; set; }
    public int AllowedTyresOut { get; set; } = 2;
    public int AbsAllowed { get; set; } = 1;
    public int TractionControlAllowed { get; set; } = 1;
    public bool StabilityControlAllowed { get; set; }
    public bool AutoClutchAllowed { get; set; } = true;
    public bool TyreBlanketsAllowed { get; set; } = true;
    public bool VirtualMirrorAllowed { get; set; } = true;
}

public sealed class ConditionOptions
{
    public string WeatherId { get; set; } = "3_clear";
    public int SunAngleDegrees { get; set; } = 16;
    [JsonIgnore]
    public int TimeOfDayHour
    {
        // Assetto Corsa's clock conversion uses SUN_ANGLE=0 for 13:00 and
        // advances one hour per 16 degrees. Keep the protocol value serialized
        // so existing presets remain compatible while exposing a clock in the UI.
        get => (int)Math.Round(13d + SunAngleDegrees / 16d,
            MidpointRounding.AwayFromZero);
        set => SunAngleDegrees = (value - 13) * 16;
    }
    public int AmbientTemperatureCelsius { get; set; } = 22;
    public int RoadTemperatureCelsius { get; set; } = 28;
    public int WindMinKmh { get; set; }
    public int WindMaxKmh { get; set; }
    public int WindDirectionDegrees { get; set; }
    public int StartingGripPercent { get; set; } = 98;
    public int GripRandomnessPercent { get; set; } = 2;
    public int GripTransferPercent { get; set; } = 80;
    public int LapsPerGripIncrease { get; set; } = 10;
}

public sealed class BotOptions
{
    public RaceDriverModel DriverModel { get; set; } = RaceDriverModel.Classic;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FullSpeedOnStraights { get; set; }
    public bool Enabled { get; set; } = true;
    public double Difficulty { get; set; } = 0.75;
    public double DifficultyVariancePercent { get; set; } = 10;
    public double Aggression { get; set; } = 0.50;
    public double AggressionVariancePercent { get; set; } = 15;
    public bool UseParodyNames { get; set; }
    public string NamePrefix { get; set; } = "Bot";
    public int UpdateHz { get; set; } = 60;
    public PhysicsFidelity PhysicsFidelity { get; set; } = PhysicsFidelity.Balanced;
    public double SurfaceFriction { get; set; } = 1.0;
    public bool AllowMidRaceTakeover { get; set; } = true;
    public PlayerJoinSlotSelection JoinSlotSelection { get; set; } = PlayerJoinSlotSelection.First;
    public bool RestartWhenFirstHumanConnects { get; set; } = true;
    public int StartSplinePointId { get; set; }
    public double GridSpacingMeters { get; set; } = 9;
}

public enum PlayerJoinSlotSelection
{
    First,
    Last,
    Random,
}

public enum PhysicsFidelity
{
    Efficient,
    Balanced,
    High,
}

public sealed class FpsOptions
{
    public FpsVisualTheme Theme { get; set; } = FpsVisualTheme.Blocks;
    public FpsMatchType MatchType { get; set; } = FpsMatchType.Deathmatch;
    public int TimeLimitMinutes { get; set; } = 10;
    public int KillLimit { get; set; } = 20;
    public double RespawnSeconds { get; set; } = 3;
    public double SpawnProtectionSeconds { get; set; } = 1;
    public bool HeadshotsOnly { get; set; }
    public bool InfiniteSprint { get; set; }
    public bool DisableHealthRegeneration { get; set; }
    public bool StartWithBotsOnly { get; set; }
    public string CarrierCarId { get; set; } = "bmw_m3_e30";
    public double ArenaBoundsPaddingMeters { get; set; } = 45;
    public FpsBotOptions Bots { get; set; } = new();
    public FpsLoadoutOptions Loadouts { get; set; } = new();
    public FpsArenaDefinition? Arena { get; set; }
}

public enum FpsMainWeapon : byte
{
    AssaultRifle = 1,
    CompactSmg = 2,
}

public enum FpsLethalEquipment : byte
{
    FragGrenade = 16,
    StickyGrenade = 17,
}

public enum FpsSecondaryWeapon : byte
{
    DesertEagle = 3,
    Colt1911 = 4,
}

public sealed class FpsLoadoutPreset
{
    public FpsMainWeapon MainWeapon { get; set; } = FpsMainWeapon.AssaultRifle;
    public FpsLethalEquipment Lethal { get; set; } = FpsLethalEquipment.FragGrenade;
    public FpsSecondaryWeapon SecondaryWeapon { get; set; } = FpsSecondaryWeapon.Colt1911;
    public FpsFieldUpgrade FieldUpgrade { get; set; } = FpsFieldUpgrade.MunitionsBox;
    public List<FpsPerk> Perks { get; set; } = [];
}

public enum FpsFieldUpgrade : byte { MunitionsBox = 1, DeadSilence = 2, TrophySystem = 3 }
public enum FpsPerk : byte
{
    None = 0, Slipstream = 1, Ninja = 2, Vision = 3, Engineer = 4,
    FlackJacket = 5, FastHands = 6, GearHead = 7,
}

public sealed class FpsLoadoutOptions
{
    public List<FpsMainWeapon> AllowedMainWeapons { get; set; } =
        [FpsMainWeapon.AssaultRifle, FpsMainWeapon.CompactSmg];
    public List<FpsLethalEquipment> AllowedLethals { get; set; } =
        [FpsLethalEquipment.FragGrenade, FpsLethalEquipment.StickyGrenade];
    public List<FpsSecondaryWeapon> AllowedSecondaryWeapons { get; set; } =
        [FpsSecondaryWeapon.DesertEagle, FpsSecondaryWeapon.Colt1911];
    public FpsLoadoutPreset HumanDefault { get; set; } = new();
    public FpsLoadoutPreset BotDefault { get; set; } = new();
    public List<FpsFieldUpgrade> AllowedFieldUpgrades { get; set; } = [FpsFieldUpgrade.MunitionsBox, FpsFieldUpgrade.DeadSilence, FpsFieldUpgrade.TrophySystem];
    public List<FpsPerk> AllowedPerks { get; set; } = [FpsPerk.Slipstream, FpsPerk.Ninja, FpsPerk.Vision, FpsPerk.Engineer, FpsPerk.FlackJacket, FpsPerk.FastHands, FpsPerk.GearHead];
}

public enum FpsVisualTheme
{
    Blocks,
    Modern,
}

public enum FpsMatchType
{
    Deathmatch,
    TeamDeathmatch,
    HardcoreDeathmatch,
    HardcoreTeamDeathmatch,
}

public enum FpsTeamAssignment
{
    Auto,
    Team1,
    Team2,
}

public sealed class FpsBotOptions
{
    public double Difficulty { get; set; } = 0.75;
    public double DifficultyVariancePercent { get; set; } = 10;
    public double Aggression { get; set; } = 0.50;
    public double AggressionVariancePercent { get; set; } = 15;
    public int Health { get; set; } = 100;
}

public sealed class FpsArenaDefinition
{
    public const int CurrentPreparationVersion = 5;

    public int PreparationVersion { get; set; } = CurrentPreparationVersion;
    public string TrackId { get; set; } = string.Empty;
    public string LayoutId { get; set; } = string.Empty;
    public FpsPoint BoundsMin { get; set; } = new();
    public FpsPoint BoundsMax { get; set; } = new();
    public List<FpsPoint> PlayableBoundary { get; set; } = [];
    public double OutOfBoundsSeconds { get; set; } = 3;
    public List<FpsSpawnPoint> SpawnPoints { get; set; } = [];
    public FpsNavigationSummary Navigation { get; set; } = new();
    public FpsCollisionSummary? Collision { get; set; }
    public double BoundsPaddingMeters { get; set; } = 45;
    public List<string> CollisionIncludeMeshes { get; set; } = [];
    public List<string> CollisionExcludeMeshes { get; set; } = [];
}

public sealed class FpsCollisionSummary
{
    public int Version { get; set; } = 1;
    public int TriangleCount { get; set; }
    public int BvhNodeCount { get; set; }
    public int BvhLeafCount { get; set; }
    public int MaximumLeafTriangles { get; set; }
}

public sealed class FpsNavigationSummary
{
    public int Version { get; set; } = 1;
    public double CellSize { get; set; } = 0.6;
    public int NodeCount { get; set; }
    public int ComponentCount { get; set; }
    public int ConnectedSpawnCount { get; set; }
    public int WalkLinkCount { get; set; }
    public int TraversalLinkCount { get; set; }
}

public sealed class FpsSpawnPoint
{
    public FpsPoint Position { get; set; } = new();
    public double YawRadians { get; set; }
}

public sealed class FpsPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
}

public enum HostingMode { Lan, Unlisted, Public }

public sealed record NetworkOptions
{
    public Network.LanBinding? AutomaticBinding { get; set; }
    public string BindAddress { get; set; } = "127.0.0.1";
    public ushort TcpPort { get; set; } = 9600;
    public ushort UdpPort { get; set; } = 9600;
    public ushort HttpPort { get; set; } = 8081;
    public string JoinPassword { get; set; } = string.Empty;
    public string AdminPassword { get; set; } = string.Empty;
    // Older files only had a disabled LanOnly checkbox. Never infer consent from its value.
    public HostingMode Hosting { get; set; } = HostingMode.Lan;
    public bool EnableUpnp { get; set; }
    // The preference can be saved. Actual file approvals belong to one staged event.
    public bool ReviewDownloads { get; set; }
    [JsonIgnore] public bool IsInternet => Hosting is HostingMode.Unlisted or HostingMode.Public;
}
