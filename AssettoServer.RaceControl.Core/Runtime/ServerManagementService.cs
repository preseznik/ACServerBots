using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using AssettoServer.RaceControl.Core.Validation;

namespace AssettoServer.RaceControl.Core.Runtime;

/// <summary>One staged instance and its owned child process, independent of the desktop dispatcher.</summary>
public sealed class ServerManagementService(RaceControlPaths paths, RaceControlValidator validator,
    ServerConfigurationRenderer renderer) : IDisposable
{
    private readonly ServerInstanceStager _stager = new(paths, validator, renderer);
    public ServerProcessController Process { get; } = new(paths.DownloadStatsDirectory, paths.LeaderboardsFile);
    public StagedInstance? Instance { get; private set; }

    public async Task<StagedInstance> StageAsync(RaceControlPreset preset, AcContentCatalog catalog,
        IProgress<StagingProgress>? progress = null, CancellationToken cancellationToken = default,
        RaceStartRequirement? startRequirement = null,
        Func<IReadOnlyList<EventDownload>, DownloadSelection?>? reviewDownloads = null, bool restart = false,
        Func<bool>? canRestart = null)
    {
        if (!restart && Process.State != ServerProcessState.Stopped)
            throw new InvalidOperationException("Stop the server before staging another event.");
        async Task StopForRestartAsync()
        {
            // A manual stop during preparation must stay stopped.
            if (Process.State != ServerProcessState.Running || Instance is null)
                throw new OperationCanceledException();
            if (canRestart != null && !canRestart())
                throw new InvalidOperationException("Network restart deferred. Waiting for an idle grid and a stable address.");
            await StopAsync();
        }

        return Instance = await _stager.StageAsync(preset, catalog, progress, cancellationToken,
            startRequirement, reviewDownloads, restart ? StopForRestartAsync : null);
    }

    public void Start(RaceSimulationLaunchOptions? simulation = null)
    {
        var instance = Instance ?? throw new InvalidOperationException("Stage an event first.");
        Process.Start(instance.ExecutablePath, instance.RootPath, instance.PresetName, instance.ShutdownFilePath,
            LiveRaceControlClient.GetControlDirectory(instance.RootPath), simulation);
    }

    public Task StopAsync() => Instance is null ? Task.CompletedTask : Process.StopAsync(Instance.ShutdownFilePath);

    public Task<Guid> SendAsync(LiveRaceCommand command, CancellationToken cancellationToken = default)
    {
        if (Instance is null || Process.State != ServerProcessState.Running)
            throw new InvalidOperationException("Start the server before controlling its session.");
        return new LiveRaceControlClient(Instance.RootPath).SendCommandAsync(command, cancellationToken);
    }

    public void Dispose() => Process.Dispose();
}
