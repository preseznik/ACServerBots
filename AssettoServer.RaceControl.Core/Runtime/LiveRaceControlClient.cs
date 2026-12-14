using System.Text;
using System.Text.Json;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Runtime;

public enum LiveRaceCommand
{
    Start,
    Stop,
    Restart,
}

public sealed class LiveRaceControlClient
{
    public const string DirectoryName = "race-control-live";
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public string ControlDirectory { get; }
    public string CommandsDirectory => Path.Combine(ControlDirectory, "commands");
    public string SnapshotPath => Path.Combine(ControlDirectory, "state.json");
    public string ActivityPath => Path.Combine(ControlDirectory, "activity.json");
    public string DownloadsPath => Path.Combine(ControlDirectory, "downloads.json");
    public string TrackPath => Path.Combine(ControlDirectory, "track.json");
    public string ManualInputPath => Path.Combine(ControlDirectory, "manual-input.json");
    public string ResultsDirectory => Path.Combine(ControlDirectory, "results");
    public string SimulationSummaryPath => Path.Combine(GetSimulationOutputDirectory(
        Path.GetDirectoryName(ControlDirectory)!), "summary.json");

    public LiveRaceControlClient(string instanceRoot)
    {
        ControlDirectory = GetControlDirectory(instanceRoot);
    }

    public static string GetControlDirectory(string instanceRoot) =>
        Path.Combine(Path.GetFullPath(instanceRoot), DirectoryName);

    public static string GetSimulationOutputDirectory(string instanceRoot) =>
        Path.Combine(Path.GetFullPath(instanceRoot), "simulation");

    public LiveRaceSnapshot? TryReadSnapshot() => TryRead<LiveRaceSnapshot>(SnapshotPath);
    public LiveRaceActivity? ReadActivity(LiveRaceSnapshot snapshot, LiveRaceActivity? previous)
    {
        if (snapshot.IsSimulation || snapshot.IsFps || snapshot.ActivityId is not { } id) return null;
        if (previous?.RunId != id) previous = null;
        if (previous != null && previous.Version >= snapshot.ActivityVersion) return previous;
        var activity = TryRead<LiveRaceActivity>(ActivityPath);
        return activity?.RunId == id && activity.Version >= snapshot.ActivityVersion ? activity : previous;
    }

    public LiveDownloads? ReadDownloads(LiveRaceSnapshot snapshot, LiveDownloads? previous)
    {
        if (!snapshot.ServerRunning || snapshot.IsSimulation || snapshot.IsFps
            || snapshot.ActivityId is not { } id || snapshot.DownloadsVersion is not { } version) return null;
        if (previous?.RunId != id) previous = null;
        if (previous != null && previous.Version >= version) return previous;
        var downloads = TryRead<LiveDownloads>(DownloadsPath);
        return downloads?.RunId == id && downloads.Version >= version ? downloads : previous;
    }

    public LiveTrackMap? TryReadTrack() => TryRead<LiveTrackMap>(TrackPath);
    public LiveTrackFileRevision? TryGetTrackRevision()
    {
        try
        {
            var file = new FileInfo(TrackPath);
            if (!file.Exists)
                return null;
            return new LiveTrackFileRevision(file.Length, file.LastWriteTimeUtc.Ticks);
        }
        catch (Exception exception) when (exception is IOException
                                         or UnauthorizedAccessException)
        {
            return null;
        }
    }
    public SimulationRaceSummary? TryReadSimulationSummary() =>
        TryRead<SimulationRaceSummary>(SimulationSummaryPath);

    /// <summary>
    /// The newest saved race classification written at or after <paramref name="notBeforeUtc"/>, so a
    /// restarted server doesn't show the previous run's results as new.
    /// </summary>
    public RaceResultsFile? TryReadLatestRaceResults(DateTime notBeforeUtc)
    {
        try
        {
            var directory = new DirectoryInfo(ResultsDirectory);
            if (!directory.Exists)
                return null;
            var newest = directory.EnumerateFiles("race-*.json")
                .Where(file => file.LastWriteTimeUtc >= notBeforeUtc)
                .MaxBy(file => file.LastWriteTimeUtc);
            if (newest is null)
                return null;
            var report = TryRead<RaceResultsReport>(newest.FullName);
            return report is null ? null : new RaceResultsFile(newest.FullName, newest.LastWriteTimeUtc, report.Classify());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<Guid> SendCommandAsync(LiveRaceCommand command,
        CancellationToken cancellationToken = default)
        => await SendCommandAsync(command.ToString().ToLowerInvariant(), null, null, cancellationToken);

    public Task<Guid> SendChatAsync(Guid runId, string message, CancellationToken cancellationToken = default)
    {
        if (runId == Guid.Empty || !LiveRaceActivity.CanSend(message))
            throw new ArgumentException("Enter a single public chat message for the current race.", nameof(message));
        return SendCommandAsync("chat", null, null, cancellationToken, runId: runId, message: message.Trim());
    }

    public async Task<Guid> SendSimulationTimeScaleAsync(double timeScale,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(timeScale) || timeScale is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(timeScale));
        return await SendCommandAsync("simulation_time_scale", timeScale, null, cancellationToken);
    }

    public async Task<Guid> SendFpsEnvironmentAsync(int weatherType, int timeOfDaySeconds,
        CancellationToken cancellationToken = default)
    {
        if (weatherType is < 0 or > 32)
            throw new ArgumentOutOfRangeException(nameof(weatherType));
        if (timeOfDaySeconds is < 0 or >= 24 * 60 * 60)
            throw new ArgumentOutOfRangeException(nameof(timeOfDaySeconds));
        return await SendCommandAsync("fps_environment", null, null, cancellationToken,
            weatherType, timeOfDaySeconds);
    }

    public Task<Guid> SendBotStopAsync(int sessionId, bool stop,
        CancellationToken cancellationToken = default) =>
        SendBotCommandAsync(stop ? "bot_stop" : "bot_go", sessionId, cancellationToken);

    public Task<Guid> SendBotTeleportToP1Async(int sessionId,
        CancellationToken cancellationToken = default) =>
        SendBotCommandAsync("bot_teleport_p1", sessionId, cancellationToken);

    public Task<Guid> SendBotTakeoverAsync(int sessionId, bool takeOver,
        CancellationToken cancellationToken = default) =>
        SendBotCommandAsync(takeOver ? "bot_takeover" : "bot_release", sessionId, cancellationToken);

    public async Task WriteManualInputAsync(int sessionId, float steering, float throttle, float brake,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(ControlDirectory);
        string temporary = ManualInputPath + $".{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var now = DateTimeOffset.UtcNow;
        string json = JsonSerializer.Serialize(new
        {
            sequence = now.UtcTicks,
            sessionId,
            steering = Math.Clamp(steering, -1, 1),
            throttle = Math.Clamp(throttle, 0, 1),
            brake = Math.Clamp(brake, 0, 1),
            requestedAt = now,
        }, _jsonOptions);
        await File.WriteAllTextAsync(temporary, json, new UTF8Encoding(false), cancellationToken);
        File.Move(temporary, ManualInputPath, true);
    }

    private Task<Guid> SendBotCommandAsync(string command, int sessionId,
        CancellationToken cancellationToken)
    {
        if (sessionId is < 0 or > 253)
            throw new ArgumentOutOfRangeException(nameof(sessionId));
        return SendCommandAsync(command, null, sessionId, cancellationToken);
    }

    private async Task<Guid> SendCommandAsync(string command, double? timeScale, int? sessionId,
        CancellationToken cancellationToken, int? weatherType = null, int? timeOfDaySeconds = null,
        Guid? runId = null, string? message = null)
    {
        Directory.CreateDirectory(CommandsDirectory);
        var id = Guid.NewGuid();
        string filename = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfffffff}-{id:N}.json";
        string destination = Path.Combine(CommandsDirectory, filename);
        string temporary = destination + ".tmp";
        string json = JsonSerializer.Serialize(new
        {
            id,
            command,
            requestedAt = DateTimeOffset.UtcNow,
            timeScale,
            sessionId,
            weatherType,
            timeOfDaySeconds,
            runId,
            message,
        }, _jsonOptions);
        await File.WriteAllTextAsync(temporary, json, new UTF8Encoding(false), cancellationToken);
        File.Move(temporary, destination);
        return id;
    }

    private T? TryRead<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(stream, _jsonOptions);
        }
        catch (Exception exception) when (exception is IOException
                                         or UnauthorizedAccessException
                                         or JsonException)
        {
            return null;
        }
    }
}

public readonly record struct LiveTrackFileRevision(long Length, long LastWriteTimeUtcTicks);

public sealed class LiveTrackFileCache
{
    private LiveTrackFileRevision? _loadedRevision;

    public LiveTrackMap? TryReadChanged(LiveRaceControlClient client)
    {
        LiveTrackFileRevision? revision = client.TryGetTrackRevision();
        if (revision is null || revision == _loadedRevision)
            return null;

        LiveTrackMap? track = client.TryReadTrack();
        if (track is null || (track.Points.Count < 2 && !track.HasFpsArena))
            return null;

        _loadedRevision = revision;
        return track;
    }

    public void Invalidate() => _loadedRevision = null;
}

public sealed record LiveNetworkStatus(string PublicAddress, string Steam, string Lobby, string Mapping,
    bool ExternalTcp, bool ExternalUdp, bool ExternalHttp);

public sealed class LiveRaceSnapshot
{
    public Guid? ActivityId { get; set; }
    public long ActivityVersion { get; set; }
    public long? DownloadsVersion { get; set; }
    public LiveNetworkStatus? Network { get; set; }
    public int SchemaVersion { get; set; }
    public long Sequence { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public bool ServerRunning { get; set; }
    public bool IsSimulation { get; set; }
    public bool IsFps { get; set; }
    public long SimulatedMilliseconds { get; set; }
    public double RealTimeFactor { get; set; }
    public long MaximumSimulatedMilliseconds { get; set; }
    public int MaximumSimulatedLaps { get; set; }
    public double TargetRealTimeFactor { get; set; }
    public LiveRaceSession Session { get; set; } = new();
    public LiveEnvironment Environment { get; set; } = new();
    public LiveRaceCommandResult? LastCommand { get; set; }
    public List<LiveRaceCar> Cars { get; set; } = [];

    public double SimulationProgressPercent
    {
        get
        {
            if (!IsSimulation)
                return 0;
            double timeLimitProgress = MaximumSimulatedMilliseconds <= 0
                ? 0
                : SimulatedMilliseconds / (double)MaximumSimulatedMilliseconds;
            double lapLimitProgress = MaximumSimulatedLaps <= 0
                ? 0
                : LeadingLapProgress / MaximumSimulatedLaps;
            return Math.Clamp(Math.Max(Math.Max(timeLimitProgress, lapLimitProgress),
                GetRaceCompletionRatio()) * 100, 0, 100);
        }
    }

    public long EstimatedRemainingSimulatedMilliseconds
    {
        get
        {
            if (!IsSimulation)
                return 0;
            double remaining = MaximumSimulatedMilliseconds <= 0
                ? double.PositiveInfinity
                : Math.Max(0, MaximumSimulatedMilliseconds - SimulatedMilliseconds);
            double lapLimitProgress = MaximumSimulatedLaps <= 0
                ? 0
                : Math.Clamp(LeadingLapProgress / MaximumSimulatedLaps, 0, 1);
            double raceProgress = GetRaceCompletionRatio();
            long raceElapsed = Math.Max(0, SimulatedMilliseconds - Session.StartTimeMilliseconds);
            if (lapLimitProgress > 0 && raceElapsed > 0)
                remaining = Math.Min(remaining,
                    raceElapsed * (1 - lapLimitProgress) / lapLimitProgress);
            if (raceProgress > 0 && raceElapsed > 0)
                remaining = Math.Min(remaining, raceElapsed * (1 - raceProgress) / raceProgress);
            return double.IsFinite(remaining) ? (long)Math.Max(0, remaining) : 0;
        }
    }

    public double LeadingLapProgress => Cars
        .Where(car => car.IsActive && !car.IsDnf)
        .Select(car => car.Lap + Math.Clamp(car.NormalizedPosition, 0, 1))
        .DefaultIfEmpty(0)
        .Max();

    private double GetRaceCompletionRatio()
    {
        if (!Session.Type.Equals("Race", StringComparison.OrdinalIgnoreCase) || Session.Laps <= 0)
            return 0;
        var competitors = Cars.Where(car => car.IsActive && !car.IsDnf).ToArray();
        if (competitors.Length == 0)
            return Cars.Any(car => car.IsActive) ? 1 : 0;
        return competitors.Min(car => car.HasFinished
            ? 1
            : Math.Clamp(car.Lap / (double)Session.Laps, 0, 1));
    }
}

public sealed class LiveEnvironment
{
    public int WeatherType { get; set; } = 15;
    public string WeatherName { get; set; } = "Clear";
    public int TimeOfDaySeconds { get; set; } = 13 * 60 * 60;
}

public sealed class LiveRaceSession
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Phase { get; set; } = string.Empty;
    public long StartTimeMilliseconds { get; set; }
    public long CountdownMilliseconds { get; set; }
    public int TimeLeftMilliseconds { get; set; }
    public int Laps { get; set; }
    public bool WaitingForRacePlayers { get; set; }
    public int ReadyRacePlayers { get; set; }
    public int RequiredRacePlayers { get; set; }
    public int KillLimit { get; set; }
    public byte WinnerId { get; set; } = byte.MaxValue;
    public byte WinnerTeam { get; set; }
    public ushort Team1Kills { get; set; }
    public ushort Team2Kills { get; set; }
}

public sealed class LiveRaceCommandResult
{
    public Guid Id { get; set; }
    public string Command { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public sealed class LiveRaceCar
{
    public int SessionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Skin { get; set; } = string.Empty;
    public bool IsBot { get; set; }
    public bool IsConnected { get; set; }
    public bool IsActive { get; set; }
    public int Team { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float VelocityX { get; set; }
    public float VelocityY { get; set; }
    public float VelocityZ { get; set; }
    public float HeadingRadians { get; set; }
    public float OrientationX { get; set; }
    public float OrientationY { get; set; }
    public float OrientationZ { get; set; }
    public float OrientationW { get; set; } = 1;
    public float ForwardX { get; set; }
    public float ForwardY { get; set; }
    public float ForwardZ { get; set; } = 1;
    public double SpeedKmh { get; set; }
    public byte ProtocolGear { get; set; }
    public int EngineRpm { get; set; }
    public float NormalizedPosition { get; set; }
    public int? GridPosition { get; set; }
    public uint Lap { get; set; }
    public long CurrentLapMilliseconds { get; set; }
    public uint LastLapMilliseconds { get; set; }
    public uint BestLapMilliseconds { get; set; }
    public int StoppedObstaclePassCommits { get; set; }
    public int StoppedObstaclePassesCompleted { get; set; }
    public int? RacePosition { get; set; }
    public bool IsDnf { get; set; }
    public bool HasFinished { get; set; }
    public string ControlMode { get; set; } = "automatic";
    public float ManualSteering { get; set; }
    public float ManualThrottle { get; set; }
    public float ManualBrake { get; set; }
    public int Health { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public uint Score { get; set; }

    public List<string> Drivers { get; set; } = [];
    public bool AwaitingDriverChange { get; set; }
    public int DriverChangeSecondsLeft { get; set; }

    /// <summary>Everyone who drove this car in a shared (driver-change) result, otherwise the current name.</summary>
    public string DriverNames => Drivers.Count > 1 ? string.Join(" / ", Drivers) : Name;

    public string DisplayName => AwaitingDriverChange
        ? $"{SessionId + 1}. {DriverNames} — {Model} — awaiting driver change ({DriverChangeSecondsLeft / 60}:{DriverChangeSecondsLeft % 60:00})"
        : $"{SessionId + 1}. {DriverNames} — {Model}";
    public string GearDisplay => ProtocolGear switch
    {
        0 => "R",
        1 => "N",
        _ => $"{ProtocolGear - 1}",
    };
    public string Kind => IsBot ? "BOT" : IsConnected ? "HUMAN" : "EMPTY";
    public bool IsStoppedByRaceControl => ControlMode.Equals("stopped", StringComparison.OrdinalIgnoreCase);
    public bool IsManuallyControlled => ControlMode.Equals("manual", StringComparison.OrdinalIgnoreCase);
}

public sealed class LiveTrackMap
{
    public int SchemaVersion { get; set; }
    public string Track { get; set; } = string.Empty;
    public string Layout { get; set; } = string.Empty;
    public List<LiveTrackPoint> Points { get; set; } = [];
    public bool IsFpsArena { get; set; }
    public float MinimumX { get; set; }
    public float MaximumX { get; set; }
    public float MinimumZ { get; set; }
    public float MaximumZ { get; set; }
    public float ArenaCellSize { get; set; }
    public List<LiveArenaCell> ArenaCells { get; set; } = [];

    public bool HasFpsArena => IsFpsArena && MaximumX > MinimumX && MaximumZ > MinimumZ
                               && ArenaCellSize > 0 && ArenaCells.Count > 0;
}

public sealed class LiveArenaCell
{
    public float X { get; set; }
    public float Z { get; set; }
}

public sealed class LiveTrackPoint
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float LeftWidth { get; set; }
    public float RightWidth { get; set; }
}

public sealed class SimulationRaceSummary
{
    public int SchemaVersion { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Track { get; set; } = string.Empty;
    public string Layout { get; set; } = string.Empty;
    public int Seed { get; set; }
    public long SimulatedMilliseconds { get; set; }
    public double WallMilliseconds { get; set; }
    public double RealTimeFactor { get; set; }
    public double TargetRealTimeFactor { get; set; }
    public int AnomalyCount { get; set; }
    public int StoppedObstaclePassCommits { get; set; }
    public int StoppedObstaclePassesCompleted { get; set; }
    public SimulationPhysicsSummary Physics { get; set; } = new();
    public List<SimulationStoppedObstacleEpisode> StoppedObstacleEpisodes { get; set; } = [];
    public List<SimulationRaceResult> Results { get; set; } = [];

    public string Outcome => Status switch
    {
        "completed" => "RACE COMPLETE",
        "maximum_simulated_time" => "SIMULATION TIME LIMIT REACHED",
        "maximum_simulated_laps" => "SIMULATION LAP LIMIT REACHED",
        "maximum_wall_time" => "WALL-CLOCK LIMIT REACHED",
        _ => "SIMULATION STOPPED",
    };

    public string Overview =>
        $"{Results.Count} cars  •  {FormatDuration(SimulatedMilliseconds)} virtual  •  "
        + $"{RealTimeFactor:F1}× achieved  •  {Physics.VehicleManifolds} contact frames  •  "
        + $"{AnomalyCount} anomalies"
        + (StoppedObstacleEpisodes.Count == 0 ? string.Empty
            : $"  •  stopped-car tests {StoppedObstacleEpisodes.Count}: "
              + $"{StoppedObstaclePassesCompleted}/{StoppedObstaclePassCommits} passes completed");

    internal static string FormatDuration(long milliseconds)
    {
        if (milliseconds <= 0)
            return "—";
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss\.fff")
            : duration.ToString(@"m\:ss\.fff");
    }
}

public sealed class SimulationPhysicsSummary
{
    public long VehicleManifolds { get; set; }
}

public sealed class SimulationStoppedObstacleEpisode
{
    public int SessionId { get; set; }
    public long StartedAt { get; set; }
    public long EndedAt { get; set; }
    public long DurationMilliseconds { get; set; }
    public int SessionGeneration { get; set; }
    public string EndReason { get; set; } = string.Empty;
    public int PassCommits { get; set; }
    public int PassesCompleted { get; set; }
    public long ContactManifolds { get; set; }
}

public sealed class SimulationRaceResult
{
    public int SessionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public uint RacePos { get; set; }
    public uint NumLaps { get; set; }
    public uint LastLap { get; set; }
    public uint BestLap { get; set; }
    public uint TotalTime { get; set; }
    public bool HasCompletedLastLap { get; set; }
    public bool IsDnf { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public double AverageSpeedKmh { get; set; }
    public double TopSpeedKmh { get; set; }
    public int CrashCount { get; set; }
    public long ContactManifolds { get; set; }
    public int RecoveryCount { get; set; }
    public int FullStopCount { get; set; }
    public long FullyStoppedMilliseconds { get; set; }

    public int Position => (int)RacePos + 1;
    public string Driver => string.IsNullOrWhiteSpace(Model) ? Name : $"{Name}  •  {Model}";
    public string Time => SimulationRaceSummary.FormatDuration(
        HasCompletedLastLap && TotalTime > 0 ? TotalTime : ElapsedMilliseconds);
    public string BestLapTime => BestLap >= 999_999_999
        ? "—"
        : SimulationRaceSummary.FormatDuration(BestLap);
    public string AverageSpeed => $"{AverageSpeedKmh:F1}";
    public string TopSpeed => $"{TopSpeedKmh:F1}";
    public string FullyStoppedTime => SimulationRaceSummary.FormatDuration(FullyStoppedMilliseconds);
    public string Outcome => IsDnf ? "DNF" : HasCompletedLastLap ? "FINISHED" : "INCOMPLETE";
}
