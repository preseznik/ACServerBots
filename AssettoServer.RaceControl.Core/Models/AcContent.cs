using System.Text.Json.Serialization;

namespace AssettoServer.RaceControl.Core.Models;

public sealed record AcContentCatalog(
    IReadOnlyList<AcCar> Cars,
    IReadOnlyList<AcTrackLayout> Tracks,
    IReadOnlyList<AcWeather> Weather,
    DateTimeOffset ScannedAt);

public sealed record AcCar(
    string Id,
    string Name,
    string Brand,
    string ClassName,
    string Country,
    IReadOnlyList<string> Tags,
    string RootPath,
    string? BadgePath,
    IReadOnlyList<AcSkin> Skins,
    bool HasData,
    bool HasCollider,
    string? DataAcdPath,
    string? ColliderPath,
    double? MassKg,
    double? PowerHp,
    double? TorqueNm,
    double? TopSpeedKmh,
    int? Year = null)
{
    public string? Version { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(Brand) ? Name : $"{Brand} {Name}";
    public string PickerLabel => string.IsNullOrWhiteSpace(Version)
        ? $"{DisplayName} · {Id}"
        : $"{DisplayName} · {Version} · {Id}";
    [JsonIgnore]
    public bool HasDataAcd => File.Exists(DataAcdPath);
    [JsonIgnore]
    public bool HasPhysics => HasDataAcd || File.Exists(Path.Combine(RootPath, "data", "car.ini"));
    public double? PowerToWeightHpPerTonne =>
        PowerHp is > 0 && MassKg is > 0 ? PowerHp / (MassKg / 1000d) : null;
}

public sealed record AcSkin(string Id, string Name, string? PreviewPath, string? LiveryPath);

public sealed record AcTrackLayout(
    string TrackId,
    string LayoutId,
    string Name,
    string LayoutName,
    string Country,
    string City,
    int PitBoxes,
    string RootPath,
    string? UiPath,
    string? PreviewPath,
    string? OutlinePath,
    string ModelsIniPath,
    string FastLanePath,
    RaceBotTrackPreflight? RaceBotPreflight = null)
{
    public string Key => string.IsNullOrEmpty(LayoutId) ? TrackId : $"{TrackId}/{LayoutId}";
    public double? LengthMeters { get; init; }
    public string DisplayName => string.IsNullOrWhiteSpace(LayoutName) ? Name : $"{Name} — {LayoutName}";
    public bool IsPointToPoint => string.IsNullOrEmpty(LayoutId)
                                  && TrackId.Equals("trento-bondone", StringComparison.OrdinalIgnoreCase);
    public string? StandaloneModelPath => string.IsNullOrEmpty(LayoutId)
        ? Path.Combine(RootPath, $"{TrackId}.kn5")
        : null;
    public bool HasModels => File.Exists(ModelsIniPath) || File.Exists(StandaloneModelPath);
    public bool HasFastLane => File.Exists(FastLanePath);
}

public sealed record RaceBotTrackPreflight(
    bool HasReadableClosedSpline,
    int SplinePointCount,
    double? ClosureDistanceMeters,
    IReadOnlyList<string> MissingModelFiles,
    string? Failure,
    bool HasReadablePointToPointSpline = false)
{
    public bool CanPrepare => (HasReadableClosedSpline || HasReadablePointToPointSpline)
                              && MissingModelFiles.Count == 0
                              && string.IsNullOrWhiteSpace(Failure);
}

public sealed record AcWeather(string Id, string Name, string RootPath, string? PreviewPath, int? WeatherFxType = null);
