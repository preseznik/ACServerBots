using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Players;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Web;

// Swap the entire selection so concurrent dashboard reads see a consistent grid and catalog.
internal sealed class DedicatedControl(ServerManagementService management, RaceControlPreset initial,
    AcContentCatalog initialCatalog, PlayerRegistrationStore registrations, ActiveEventStore store, bool startOnBoot) : IRaceControlWebControl, IWebEventHost
{
    private volatile DedicatedEvent _current = new(management, initial, initialCatalog, registrations, startOnBoot);

    public WebEventState ReadEvent() => _current.ReadEvent();
    public object GetDiagnostics() => management.Process.Diagnostics();

    public bool TryApplyEvent(string revision, RaceControlPreset? preset, AcContentCatalog catalog, bool? autoStart = null)
    {
        var current = ReadEvent();
        if (!current.Stopped || revision != current.Revision) return false;
        bool boot = autoStart ?? current.AutoStart;
        var next = new DedicatedEvent(management, preset ?? current.Preset, catalog, registrations, boot);
        if (preset != null) store.Save(preset, boot);
        _current = next;
        return true;
    }

    public Task LaunchAsync(bool restart, CancellationToken token) => _current.LaunchAsync(restart, token);
    public RaceControlWebControlState GetState() => _current.GetState();
    public PlayerEventInfo GetPlayerEvent() => _current.GetPlayerEvent();
    public WebOverview GetOverview() => _current.GetOverview();
    public string? GetMediaPath(string key) => _current.GetMediaPath(key);
    public Task<RaceControlWebActionResult> ExecuteAsync(RaceControlWebAction action, CancellationToken token)
        => _current.ExecuteAsync(action, token);
    public Task<RaceControlWebActionResult> SetEnvironmentAsync(RaceControlWebEnvironmentRequest request,
        CancellationToken token) => _current.SetEnvironmentAsync(request, token);
}

internal sealed class DedicatedEvent(ServerManagementService management, RaceControlPreset preset,
    AcContentCatalog catalog, PlayerRegistrationStore registrations, bool autoStart)
{
    public WebEventState ReadEvent() => new(preset, catalog,
        !_staging && management.Process.State == ServerProcessState.Stopped, true, autoStart,
        management.Process.State == ServerProcessState.Running ? management.Instance?.Hosting : null);

    private volatile bool _staging;
    private readonly Dictionary<string, AcCar> _cars =
        catalog.Cars.ToDictionary(car => car.Id, StringComparer.OrdinalIgnoreCase);
    private readonly AcTrackLayout? _track = catalog.Tracks.FirstOrDefault(track =>
        track.TrackId == preset.TrackId && track.LayoutId == preset.TrackLayoutId);

    public async Task LaunchAsync(bool restart, CancellationToken token)
    {
        _staging = true;
        try
        {
            if (preset.Network.IsInternet && !NetworkAddressService.GetPrivateIpv4Addresses().Contains(preset.Network.BindAddress))
                throw new InvalidDataException("Choose this host's LAN address for Internet hosting.");
            var requirement = RaceStartRequirement.Resolve(preset, registrations.List(preset.Id).Select(x => x.SteamId));
            var instance = await management.StageAsync(preset.ForStaging(), catalog,
                cancellationToken: token, startRequirement: requirement, restart: restart);
            Console.WriteLine($"Staged {instance.SlotCount} slots, {instance.BotSlotCount} bots. Physics cache hit: {instance.PhysicsCacheHit}");
            management.Start();
        }
        finally { _staging = false; }
    }

    public RaceControlWebControlState GetState()
    {
        var state = management.Process.State;
        bool running = state == ServerProcessState.Running;
        bool busy = _staging || state == ServerProcessState.Stopping;
        var join = running ? management.Instance?.Join : null;
        return new(preset.Name, preset.ServerName, "RACING", "RACE", preset.TrackId, preset.TrackLayoutId, "",
            state.ToString().ToUpperInvariant(), _staging ? "Preparing event…" : $"Dedicated server {state.ToString().ToLowerInvariant()}.",
            busy, !busy && state == ServerProcessState.Stopped, !busy && running, !busy && running,
            !busy && running, !busy && running, !busy && running,
            JoinSummary: join?.Summary ?? "", JoinAddress: join?.Endpoint ?? "", JoinLink: join?.ContentManagerLink ?? "");
    }

    public async Task<RaceControlWebActionResult> ExecuteAsync(RaceControlWebAction action, CancellationToken token)
    {
        var state = GetState();
        try
        {
            switch (action)
            {
                case RaceControlWebAction.LaunchServer when state.CanLaunchServer:
                case RaceControlWebAction.RestartServer when state.CanRestartServer:
                    await LaunchAsync(action == RaceControlWebAction.RestartServer, token);
                    return RaceControlWebActionResult.Success("Server process started.");
                case RaceControlWebAction.StopServer when state.CanStopServer:
                    await management.StopAsync();
                    return RaceControlWebActionResult.Success("Server stopped.");
                case RaceControlWebAction.StartSession when state.CanStartSession:
                case RaceControlWebAction.StopSession when state.CanStopSession:
                case RaceControlWebAction.RestartSession when state.CanRestartSession:
                    await management.SendAsync(action switch
                    {
                        RaceControlWebAction.StartSession => LiveRaceCommand.Start,
                        RaceControlWebAction.StopSession => LiveRaceCommand.Stop,
                        _ => LiveRaceCommand.Restart,
                    }, token);
                    return RaceControlWebActionResult.Success("Session command sent.");
                default:
                    return RaceControlWebActionResult.Rejected("This action is unavailable in the current state.");
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.Error.WriteLine(error.Message);
            return RaceControlWebActionResult.Rejected("Command failed. Check the host log.");
        }
    }

    public Task<RaceControlWebActionResult> SetEnvironmentAsync(RaceControlWebEnvironmentRequest request,
        CancellationToken token) => Task.FromResult(RaceControlWebActionResult.Rejected("FPS mode is unavailable."));

    public PlayerEventInfo GetPlayerEvent() => new(preset.Id, preset.Name, _track?.Name ?? preset.TrackId,
        _track?.LayoutName ?? preset.TrackLayoutId, preset.Registration.IsOpen, preset.Registration.ScheduledStart,
        preset.Registration.Note, preset.Grid.Where(s => s.Mode != SlotMode.Spectator).DistinctBy(s => s.CarId)
            .Select(s => new PlayerEventCar(s.CarId, _cars.GetValueOrDefault(s.CarId)?.DisplayName ?? s.CarId)).ToArray(),
        preset.Sessions.DriverSwapGraceMinutes > 0);

    public WebOverview GetOverview()
    {
        var grid = preset.Grid.Where(slot => slot.Mode != SlotMode.Spectator).ToArray();
        var entries = grid.Select((s, i) => new WebOverviewEntry(i + 1, s.DriverName, s.TeamName,
            _cars.GetValueOrDefault(s.CarId)?.DisplayName ?? s.CarId, $"car-{i}", false, s.Mode switch
            {
                SlotMode.Auto => "Bot until a player joins",
                SlotMode.Fixed => "Bot",
                _ => "Player",
            })).ToArray();
        var cars = entries.GroupBy(e => e.CarName)
            .Select(g => new WebOverviewCar(g.Key, g.First().CarImageKey, g.Count())).ToArray();
        var teams = entries.Where(e => !string.IsNullOrWhiteSpace(e.TeamName)).GroupBy(e => e.TeamName)
            .Select(g => new WebOverviewTeam(g.Key, g.Select(e => e.DriverName).Distinct().ToArray(), g.Count())).ToArray();
        return new(preset.Name, "RACING", _track?.Name ?? preset.TrackId, _track?.LayoutName ?? preset.TrackLayoutId,
            _track?.Country ?? "", _track?.PreviewPath == null ? null : "track",
            _track?.OutlinePath == null ? null : "outline", cars, teams, entries);
    }

    public string? GetMediaPath(string key)
    {
        if (key == "track") return _track?.PreviewPath;
        if (key == "outline") return _track?.OutlinePath;
        if (!key.StartsWith("car-", StringComparison.Ordinal) || !int.TryParse(key.AsSpan(4), out int index))
            return null;
        var slot = preset.Grid.Where(s => s.Mode != SlotMode.Spectator).ElementAtOrDefault(index);
        if (slot == null) return null;
        if (!_cars.TryGetValue(slot.CarId, out var car)) return null;
        return car.Skins.FirstOrDefault(s => s.Id == slot.SkinId)?.PreviewPath ?? car.BadgePath;
    }
}
