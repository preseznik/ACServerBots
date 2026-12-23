using JetBrains.Annotations;
using YamlDotNet.Serialization;

namespace AssettoServer.Server.Configuration.Extra;

[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
public record RaceBotVehicleProfile
{
    [YamlMember(Description = "Car model this locally-derived profile applies to")]
    public string Model { get; init; } = "";
    [YamlMember(Description = "Profile provenance, for example ui_car.json or manual")]
    public string Source { get; init; } = "manual";
    public float MassKg { get; init; } = 1200;
    public float PowerKw { get; init; } = 110;
    public float TopSpeedKph { get; init; } = 200;
    [YamlMember(Description = "Legacy gearing ceiling when UI top speed is missing, used at all skill levels")]
    public float? FullPaceTopSpeedKph { get; init; }
    public float ZeroToHundredSeconds { get; init; } = 8;
    public float MaxBrakeDeceleration { get; init; } = 8.5f;
    public float LateralGripG { get; init; } = 1;
    public float TyreDiameterMeters { get; init; } = 0.65f;
    [YamlMember(Description = "Vertical offset from the AI spline surface to the car model origin")]
    public float SplineHeightOffsetMeters { get; init; } = 0.325f;
    public int EngineIdleRpm { get; init; } = 900;
    public int EngineMaxRpm { get; init; } = 7000;
    public int GearCount { get; init; } = 6;
    public int? UpshiftRpm { get; init; }
    [YamlMember(Description = "Engine RPM per km/h in each forward gear, including final drive and rolling radius")]
    public float[]? GearRpmPerKph { get; init; }

    [YamlIgnore] public float TopSpeedMs => TopSpeedKph / 3.6f;
}
