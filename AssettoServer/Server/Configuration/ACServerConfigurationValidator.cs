using FluentValidation;
using System.Linq;

namespace AssettoServer.Server.Configuration;

public class ACServerConfigurationValidator : AbstractValidator<ACServerConfiguration>
{
    public ACServerConfigurationValidator()
    {
        RuleFor(cfg => cfg.Extra).ChildRules(extra =>
        {
            extra.RuleFor(x => x.UseSteamAuth)
                .NotEqual(true)
                .When(x => x.EnableACProSupport)
                .WithMessage("Can't use SteamAuth with ACPro support enabled");
            extra.RuleFor(x => x.ValidateDlcOwnership).NotNull();
            extra.RuleFor(x => x.NetworkBindAddress)
                .Must(PrivateNetworkAddress.IsValid)
                .WithMessage("NetworkBindAddress must be an IPv4 address");
            extra.RuleFor(x => x.NetworkBindAddress)
                .Must(PrivateNetworkAddress.IsLanOrVpnIpv4)
                .When(x => x.AiParams.Behavior == AssettoServer.Server.Configuration.Extra.AiBehaviorMode.Race)
                .WithMessage("Race bot V1 is LAN-only; NetworkBindAddress must be a private or VPN (100.64.0.0/10) IPv4 address");
            extra.RuleFor(x => x.ServerDescription).NotNull();
            extra.RuleFor(x => x.RainTrackGripReductionPercent).InclusiveBetween(0, 0.5);
            extra.RuleFor(x => x.IgnoreConfigurationErrors).NotNull();
            extra.RuleFor(x => x.UserGroups).NotNull();
            extra.RuleFor(x => x.BlacklistUserGroup).NotEmpty();
            extra.RuleFor(x => x.WhitelistUserGroup).NotEmpty();
            extra.RuleFor(x => x.AdminUserGroup).NotEmpty();
            extra.RuleFor(x => x.VoteKickMinimumConnectedPlayers).GreaterThanOrEqualTo((ushort)3);
            extra.RuleFor(x => x.DriverSwapGraceSeconds).InclusiveBetween(0, 3600);
            extra.RuleFor(x => x.RequiredRacePlayers).InclusiveBetween(0, 254);
            extra.RuleFor(x => x.RegisteredRaceDrivers).NotNull()
                .Must((config, drivers) => drivers == null || drivers.Count == 0
                    || (drivers.Count == config.RequiredRacePlayers && drivers.Distinct().Count() == drivers.Count))
                .WithMessage("RegisteredRaceDrivers must list one distinct driver per required race player");
            extra.RuleFor(x => x.Fps).NotNull();
            extra.RuleFor(x => x.NetworkBindAddress)
                .Must(PrivateNetworkAddress.IsLanOrVpnIpv4)
                .When(x => x.Fps.Enabled)
                .WithMessage("FPS V1 is LAN-only; NetworkBindAddress must be a private or VPN (100.64.0.0/10) IPv4 address");
            extra.RuleFor(x => x.EnableAi).Equal(false).When(x => x.Fps.Enabled)
                .WithMessage("FPS mode cannot run vehicle AI");
            extra.RuleFor(x => x.EnableClientMessages).Equal(true).When(x => x.Fps.Enabled)
                .WithMessage("FPS mode requires CSP client messages");
            extra.RuleFor(x => x.EnableUdpClientMessages).Equal(true).When(x => x.Fps.Enabled)
                .WithMessage("FPS mode requires CSP UDP client messages");
            extra.RuleFor(x => x.MinimumCSPVersion).Must(version => version is >= 4053).When(x => x.Fps.Enabled)
                .WithMessage("FPS mode requires CSP 0.3.0-preview520 (build 4053) or newer");
            extra.RuleFor(x => x.Fps).ChildRules(fps =>
            {
                fps.RuleFor(x => x.TimeLimitMinutes).InclusiveBetween(1, 1440);
                fps.RuleFor(x => x.KillLimit).InclusiveBetween(1, 999);
                fps.RuleFor(x => x.RespawnSeconds).InclusiveBetween(0, 30);
                fps.RuleFor(x => x.SpawnProtectionSeconds).InclusiveBetween(0, 10);
                fps.RuleFor(x => x.Bots.Health).InclusiveBetween(50, 200);
                fps.RuleFor(x => x.Bots.Difficulty).InclusiveBetween(0, 1);
                fps.RuleFor(x => x.Bots.Aggression).InclusiveBetween(0, 1);
                fps.RuleFor(x => x.Arena.GeometryPath).NotEmpty().When(x => x.Enabled)
                    .WithMessage("FPS arena physical geometry path is required");
                fps.RuleFor(x => x.Arena.NavigationPath).NotEmpty().When(x => x.Enabled)
                    .WithMessage("FPS arena navigation path is required");
                fps.RuleFor(x => x.Arena.SpawnPoints).Must(points => points.Count >= 2)
                    .When(x => x.Enabled).WithMessage("FPS arena needs at least two spawn points");
                fps.RuleFor(x => x.Arena.BoundsMax.X).GreaterThan(x => x.Arena.BoundsMin.X).When(x => x.Enabled);
                fps.RuleFor(x => x.Arena.BoundsMax.Y).GreaterThan(x => x.Arena.BoundsMin.Y).When(x => x.Enabled);
                fps.RuleFor(x => x.Arena.BoundsMax.Z).GreaterThan(x => x.Arena.BoundsMin.Z).When(x => x.Enabled);
            });

            extra.RuleFor(x => x.AiParams).ChildRules(aiParams =>
            {
                aiParams.RuleFor(ai => ai.MinSpawnDistancePoints).LessThanOrEqualTo(ai => ai.MaxSpawnDistancePoints);
                aiParams.RuleFor(ai => ai.MinAiSafetyDistanceMeters).LessThanOrEqualTo(ai => ai.MaxAiSafetyDistanceMeters);
                aiParams.RuleFor(ai => ai.MinSpawnProtectionTimeSeconds).LessThanOrEqualTo(ai => ai.MaxSpawnProtectionTimeSeconds);
                aiParams.RuleFor(ai => ai.MinCollisionStopTimeSeconds).LessThanOrEqualTo(ai => ai.MaxCollisionStopTimeSeconds);
                aiParams.RuleFor(ai => ai.MaxSpeedVariationPercent).InclusiveBetween(0, 1);
                aiParams.RuleFor(ai => ai.DefaultAcceleration).GreaterThan(0);
                aiParams.RuleFor(ai => ai.DefaultDeceleration).GreaterThan(0);
                aiParams.RuleFor(ai => ai.NamePrefix).NotNull();
                aiParams.RuleFor(ai => ai.Race).NotNull();
                aiParams.RuleFor(ai => ai.Race.Difficulty).InclusiveBetween(0, 1);
                aiParams.RuleFor(ai => ai.Race.DifficultyVariancePercent).InclusiveBetween(0, 100);
                aiParams.RuleFor(ai => ai.Race.Aggression).InclusiveBetween(0, 1);
                aiParams.RuleFor(ai => ai.Race.AggressionVariancePercent).InclusiveBetween(0, 100);
                aiParams.RuleFor(ai => ai.Race.StartSplinePointId).GreaterThanOrEqualTo(0);
                aiParams.RuleFor(ai => ai.Race.GridSpacingMeters).GreaterThan(0);
                aiParams.RuleFor(ai => ai.Race.UpdateHz).InclusiveBetween(10, 120);
                aiParams.RuleFor(ai => ai.Race.Physics).NotNull();
                aiParams.RuleFor(ai => ai.Race.Physics.AssetFile).NotEmpty();
                aiParams.RuleFor(ai => ai.Race.Physics.Friction).InclusiveBetween(0.1f, 4);
                aiParams.RuleFor(ai => ai.Race.VehicleProfiles).NotNull();
                aiParams.RuleFor(ai => ai.Race.VehicleProfiles)
                    .Must(profiles => profiles.Select(profile => profile.Model).Distinct(System.StringComparer.OrdinalIgnoreCase).Count() == profiles.Count)
                    .WithMessage("Race vehicle profile models must be unique");
                aiParams.RuleForEach(ai => ai.Race.VehicleProfiles).ChildRules(profile =>
                {
                    profile.RuleFor(p => p.Model).NotEmpty();
                    profile.RuleFor(p => p.Source).NotEmpty();
                    profile.RuleFor(p => p.MassKg).InclusiveBetween(300, 5000);
                    profile.RuleFor(p => p.PowerKw).InclusiveBetween(5, 2000);
                    profile.RuleFor(p => p.TopSpeedKph).InclusiveBetween(40, 600);
                    profile.RuleFor(p => p.FullPaceTopSpeedKph).InclusiveBetween(40, 600);
                    profile.RuleFor(p => p.ZeroToHundredSeconds).InclusiveBetween(1.5f, 60);
                    profile.RuleFor(p => p.MaxBrakeDeceleration).InclusiveBetween(2, 20);
                    profile.RuleFor(p => p.LateralGripG).InclusiveBetween(0.4f, 3);
                    profile.RuleFor(p => p.TyreDiameterMeters).InclusiveBetween(0.3f, 1.5f);
                    profile.RuleFor(p => p.SplineHeightOffsetMeters).InclusiveBetween(0, 1.5f);
                    profile.RuleFor(p => p.EngineIdleRpm).GreaterThanOrEqualTo(100);
                    profile.RuleFor(p => p.EngineMaxRpm).InclusiveBetween(500, 25000)
                        .GreaterThan(p => p.EngineIdleRpm);
                    profile.RuleFor(p => p.GearCount).InclusiveBetween(1, 10);
                    profile.RuleFor(p => p.UpshiftRpm).Must((p, rpm) =>
                        rpm == null || rpm > p.EngineIdleRpm && rpm <= p.EngineMaxRpm)
                        .WithMessage("Upshift RPM must be above idle and at or below the limiter");
                    profile.RuleFor(p => p.GearRpmPerKph).Must((p, ratios) => ratios == null ||
                        ratios.Length == p.GearCount && ratios.All(r => r is >= 1 and <= 10000)
                        && ratios.Zip(ratios.Skip(1)).All(pair => pair.First > pair.Second))
                        .WithMessage("Provide one strictly decreasing RPM per km/h value per forward gear");
                });
                aiParams.RuleFor(ai => ai.HideAiCars)
                    .Equal(false)
                    .When(ai => ai.Behavior == AssettoServer.Server.Configuration.Extra.AiBehaviorMode.Race)
                    .WithMessage("Race bots must remain visible to clients; set HideAiCars to false");
                aiParams.RuleFor(ai => ai.HourlyTrafficDensity)
                    .Null()
                    .When(ai => ai.Behavior == AssettoServer.Server.Configuration.Extra.AiBehaviorMode.Race)
                    .WithMessage("HourlyTrafficDensity is a traffic-only setting and cannot be combined with race bots");
                aiParams.RuleFor(ai => ai.IgnoreObstaclesAfterSeconds).GreaterThanOrEqualTo(0);
                aiParams.RuleFor(ai => ai.HourlyTrafficDensity)
                    .Must(htd => htd?.Count == 24)
                    .When(ai => ai.HourlyTrafficDensity != null)
                    .WithMessage("HourlyTrafficDensity must have exactly 24 entries");
                aiParams.RuleFor(ai => ai.CarSpecificOverrides).NotNull();
                aiParams.RuleFor(ai => ai.AiBehaviorUpdateIntervalHz).GreaterThan(0);
                aiParams.RuleFor(ai => ai.LaneCountSpecificOverrides).NotNull();
                aiParams.RuleForEach(ai => ai.LaneCountSpecificOverrides).ChildRules(overrides =>
                {
                    overrides.RuleFor(o => o.Key).GreaterThan(0);
                    overrides.RuleFor(o => o.Value.MinAiSafetyDistanceMeters).LessThanOrEqualTo(o => o.Value.MaxAiSafetyDistanceMeters);
                });
            });
        });

        RuleFor(cfg => cfg.Server).ChildRules(server =>
        {
            server.RuleFor(s => s.Track).NotEmpty();
            server.RuleFor(s => s.TrackConfig).NotNull();
            server.RuleFor(s => s.FuelConsumptionRate).GreaterThanOrEqualTo(0);
            server.RuleFor(s => s.MechanicalDamageRate).GreaterThanOrEqualTo(0);
            server.RuleFor(s => s.TyreConsumptionRate).GreaterThanOrEqualTo(0);
            server.RuleFor(s => s.InvertedGridPositions).GreaterThanOrEqualTo((short)0);
            server.RuleFor(s => s.LegalTyres).NotNull();
            server.RuleFor(s => s.WelcomeMessagePath).NotNull();
            server.RuleFor(s => s.TimeOfDayMultiplier).GreaterThanOrEqualTo(0);
            server.RuleFor(s => s.KickQuorum).InclusiveBetween((ushort)0, (ushort)90);
            server.RuleFor(s => s.VotingQuorum).InclusiveBetween((ushort)0, (ushort)100);
            server.RuleFor(s => s.QualifyMaxWait).GreaterThanOrEqualTo((ushort)100);
            server.RuleFor(s => s.ResultScreenTime).GreaterThanOrEqualTo(1);

            server.RuleForEach(s => s.Weathers).ChildRules(weather =>
            {
                weather.RuleFor(w => w.BaseTemperatureAmbient).GreaterThanOrEqualTo(0);
                weather.RuleFor(w => w.WindBaseSpeedMin).LessThanOrEqualTo(w => w.WindBaseSpeedMax);
            });

            server.RuleFor(s => s.DynamicTrack).NotNull().ChildRules(dynTrack =>
            {
                dynTrack.RuleFor(d => d.StartGrip).InclusiveBetween(0, 1);
                dynTrack.RuleFor(d => d.SessionTransfer).InclusiveBetween(0, 1);
            });
        });

        RuleFor(cfg => cfg.EntryList).ChildRules(entryList =>
        {
            entryList.RuleForEach(el => el.Cars).ChildRules(car =>
            {
                car.RuleFor(c => c.Model).NotNull();
                car.RuleFor(c => c.Guid).NotNull();
                car.RuleFor(c => c.Restrictor).InclusiveBetween(0, 400);
                car.RuleFor(c => c.Ballast).GreaterThanOrEqualTo(0);
                car.RuleFor(c => c.AiDifficulty)
                    .Must(value => value == -1 || value is >= 0 and <= 1)
                    .WithMessage("AI_DIFFICULTY must be -1 (automatic) or between 0 and 1");
                car.RuleFor(c => c.AiAggression)
                    .Must(value => value == -1 || value is >= 0 and <= 1)
                    .WithMessage("AI_AGGRESSION must be -1 (automatic) or between 0 and 1");
            });
        });

        RuleFor(cfg => cfg.Server.Race)
            .Must(race => race?.IsOpen == Kunos.IsOpenMode.Open)
            .When(cfg => cfg.Extra.AiParams is
                { Behavior: AssettoServer.Server.Configuration.Extra.AiBehaviorMode.Race, Race.AllowMidRaceBotTakeover: true })
            .WithMessage("Mid-race bot takeover requires RACE IS_OPEN=1 so Content Manager clients can join");
        RuleFor(cfg => cfg.EntryList.Cars)
            .Must(cars => cars.Any(car => car.AiMode == AiMode.Auto))
            .When(cfg => cfg.Extra.AiParams is
                { Behavior: AssettoServer.Server.Configuration.Extra.AiBehaviorMode.Race, Race.AllowMidRaceBotTakeover: true })
            .WithMessage("Mid-race bot takeover requires at least one AI=auto entry-list slot");
        RuleFor(cfg => cfg.Extra.Fps.Theme)
            .IsInEnum()
            .When(cfg => cfg.Extra.Fps.Enabled)
            .WithMessage("FPS Theme must be Blocks or Modern");
        RuleFor(cfg => cfg.Extra.Fps.MatchType)
            .IsInEnum()
            .When(cfg => cfg.Extra.Fps.Enabled)
            .WithMessage("FPS MatchType must be Deathmatch, TeamDeathmatch, HardcoreDeathmatch, or HardcoreTeamDeathmatch");
        RuleForEach(cfg => cfg.EntryList.Cars)
            .ChildRules(car => car.RuleFor(entry => entry.FpsTeam).IsInEnum())
            .When(cfg => cfg.Extra.Fps.Enabled);
        RuleFor(cfg => cfg.EntryList.Cars)
            .Must(cars => cars.Any(car => car.FpsRole != Kunos.FpsSlotRole.Spectator
                                          && car.FpsTeam == Kunos.FpsTeamAssignment.Auto)
                          || (cars.Any(car => car.FpsRole != Kunos.FpsSlotRole.Spectator
                                             && car.FpsTeam == Kunos.FpsTeamAssignment.Team1)
                              && cars.Any(car => car.FpsRole != Kunos.FpsSlotRole.Spectator
                                                 && car.FpsTeam == Kunos.FpsTeamAssignment.Team2)))
            .When(cfg => cfg.Extra.Fps.Enabled
                         && Fps.FpsSimulation.IsTeamMatch(cfg.Extra.Fps.MatchType))
            .WithMessage("FPS team matches require both teams or at least one FPS_TEAM=Auto slot");
        RuleFor(cfg => cfg.EntryList.Cars)
            .Must(cars => cars.Count(car => car.FpsRole != Kunos.FpsSlotRole.Spectator) is >= 2 and <= 32)
            .When(cfg => cfg.Extra.Fps.Enabled)
            .WithMessage("FPS mode requires 2..32 scored participant slots");
        RuleFor(cfg => cfg.EntryList.Cars)
            .Must(cars => cars.All(car => car.AiMode == AiMode.None))
            .When(cfg => cfg.Extra.Fps.Enabled)
            .WithMessage("FPS carrier entries must use AI=none");
    }
}
