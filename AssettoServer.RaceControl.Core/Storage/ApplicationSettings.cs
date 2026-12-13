using System.Text.Json;
using System.Text.Json.Serialization;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Updates;

namespace AssettoServer.RaceControl.Core.Storage;

public enum AppThemeMode
{
    System,
    Light,
    Dark,
}

public enum LauncherTheme { Legacy, PitWall, Works, NightStint }
public enum CircuitView { ThemeDefault, List, Table, Tiles }

public sealed class ApplicationSettings
{
    public int SchemaVersion { get; set; } = 1;
    public AppThemeMode Theme { get; set; } = AppThemeMode.Dark;
    // Existing settings predate InterfaceTheme. Only fresh installs use the release default.
    public LauncherTheme InterfaceTheme { get; set; } = LauncherTheme.Legacy;
    public CircuitView CircuitLayout { get; set; }
    public string LastInterfaceVersion { get; set; } = string.Empty;
    public List<string> FavoriteCircuits { get; set; } = [];
    public List<string> RecentCircuits { get; set; } = [];
    public bool LoadMostRecentPresetOnStartup { get; set; }
    public bool RememberLastPage { get; set; } = true;
    public int LastPageIndex { get; set; }
    public bool ConfirmBeforeStoppingServerOnExit { get; set; } = true;
    public bool CompactGridRows { get; set; }
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public bool IncludePreviewUpdates { get; set; }
    public bool AdvancedDiagnosticLogging { get; set; }
    public string AssettoCorsaRoot { get; set; } = string.Empty;
    public string ServerPayloadPath { get; set; } = string.Empty;
    public string LastFpsTrackId { get; set; } = string.Empty;
    public string LastFpsTrackLayoutId { get; set; } = string.Empty;
    public bool WebUiEnabled { get; set; } = true;
    public string WebUiBindAddress { get; set; } = "127.0.0.1";
    public int WebUiPort { get; set; } = 8772;
    /// <summary>SteamID64s that get Web GUI admin controls when signed in from another device.</summary>
    public List<string> WebAdminSteamIds { get; set; } = [];

    public bool RecordInterfaceLaunch(string version)
    {
        var current = ReleaseVersion.Parse(version);
        var previous = ReleaseVersion.Parse(LastInterfaceVersion ?? string.Empty);
        if (current is null || (previous is not null && current.CompareTo(previous) <= 0))
            return false;

        LastInterfaceVersion = version;
        return InterfaceTheme == LauncherTheme.Legacy;
    }

    public void RememberCircuit(string key)
    {
        RecentCircuits.RemoveAll(item => string.Equals(item, key, StringComparison.OrdinalIgnoreCase));
        RecentCircuits.Insert(0, key);
        if (RecentCircuits.Count > 10) RecentCircuits.RemoveRange(10, RecentCircuits.Count - 10);
    }

    public ApplicationSettings Copy() => new()
    {
        SchemaVersion = SchemaVersion,
        Theme = Theme,
        InterfaceTheme = InterfaceTheme,
        CircuitLayout = CircuitLayout,
        LastInterfaceVersion = LastInterfaceVersion,
        FavoriteCircuits = [.. FavoriteCircuits],
        RecentCircuits = [.. RecentCircuits],
        LoadMostRecentPresetOnStartup = LoadMostRecentPresetOnStartup,
        RememberLastPage = RememberLastPage,
        LastPageIndex = LastPageIndex,
        ConfirmBeforeStoppingServerOnExit = ConfirmBeforeStoppingServerOnExit,
        CompactGridRows = CompactGridRows,
        CheckForUpdatesOnStartup = CheckForUpdatesOnStartup,
        IncludePreviewUpdates = IncludePreviewUpdates,
        AdvancedDiagnosticLogging = AdvancedDiagnosticLogging,
        AssettoCorsaRoot = AssettoCorsaRoot,
        ServerPayloadPath = ServerPayloadPath,
        LastFpsTrackId = LastFpsTrackId,
        LastFpsTrackLayoutId = LastFpsTrackLayoutId,
        WebUiEnabled = WebUiEnabled,
        WebUiBindAddress = WebUiBindAddress,
        WebUiPort = WebUiPort,
        WebAdminSteamIds = [.. WebAdminSteamIds],
    };
}

public sealed class ApplicationSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly RaceControlPaths _paths;

    public ApplicationSettingsStore(RaceControlPaths paths) => _paths = paths;

    public string SettingsPath => Path.Combine(_paths.DataRoot, "settings.json");

    public ApplicationSettings Load()
    {
        _paths.EnsureCreated();
        if (!File.Exists(SettingsPath))
        {
            return new ReleaseDefaults(_paths).LoadSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<ApplicationSettings>(File.ReadAllText(SettingsPath), JsonOptions)
                ?? new ApplicationSettings();
            settings.ServerPayloadPath = _paths.ResolveComponentPath(settings.ServerPayloadPath);
            settings.FavoriteCircuits ??= [];
            settings.RecentCircuits ??= [];
            return settings;
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return new ReleaseDefaults(_paths).LoadSettings();
        }
    }

    public void Save(ApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _paths.EnsureCreated();
        var temporary = SettingsPath + ".tmp";
        var stored = settings.Copy();
        stored.ServerPayloadPath = _paths.StoreComponentPath(stored.ServerPayloadPath);
        File.WriteAllText(temporary, JsonSerializer.Serialize(stored, JsonOptions));
        File.Move(temporary, SettingsPath, true);
    }
}
