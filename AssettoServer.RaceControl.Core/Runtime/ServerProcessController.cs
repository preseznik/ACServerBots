using System.Diagnostics;
using System.ComponentModel;
using System.Globalization;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.Core.Runtime;

public sealed class ServerProcessController(string? downloadStatsDirectory = null, string? historyFile = null) : IDisposable
{
    private Process? _process;
    private readonly Queue<string> _errors = new();
    private (int Id, long Stamp, TimeSpan Cpu) _sample;
    private double? _cpuPercent;

    internal void RecordError(string message)
    {
        lock (_errors)
        {
            if (_errors.Count >= 8) _errors.Dequeue();
            _errors.Enqueue($"{DateTime.UtcNow:HH:mm:ss} UTC · {message}");
        }
    }

    public object Diagnostics()
    {
        lock (_errors)
        {
            var errors = _errors.Reverse().ToArray();
            try
            {
                if (_process is { HasExited: false } process)
                {
                    process.Refresh();
                    var now = Stopwatch.GetTimestamp();
                    var cpu = process.TotalProcessorTime;
                    var elapsed = Stopwatch.GetElapsedTime(_sample.Stamp, now).TotalSeconds;
                    if (_sample.Id != process.Id || elapsed >= 1)
                    {
                        _cpuPercent = _sample.Id != process.Id ? null : Math.Clamp(
                            100 * (cpu - _sample.Cpu).TotalSeconds / elapsed / Environment.ProcessorCount, 0, 100);
                        _sample = (process.Id, now, cpu);
                    }
                    return new { errors, cpuPercent = _cpuPercent, memory = process.WorkingSet64,
                        started = process.StartTime.ToUniversalTime() };
                }
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException)
            {
                // The game can exit during sampling.
            }
            return new { errors };
        }
    }

    public event EventHandler<string>? LogReceived;
    public event EventHandler<ServerProcessState>? StateChanged;

    public ServerProcessState State { get; private set; } = ServerProcessState.Stopped;
    public int? ProcessId => _process is { HasExited: false } ? _process.Id : null;
    public int? LastExitCode { get; private set; }
    public bool IsSimulation { get; private set; }

    public void Start(string executablePath, string workingDirectory, string presetName,
        string shutdownFilePath, string? raceControlDirectory = null,
        RaceSimulationLaunchOptions? simulation = null)
    {
        if (_process is { HasExited: false })
        {
            throw new InvalidOperationException("A server is already running.");
        }

        ReleaseExitedProcess();

        if (File.Exists(shutdownFilePath))
        {
            File.Delete(shutdownFilePath);
        }
        if (!string.IsNullOrWhiteSpace(raceControlDirectory))
            PrepareRaceControlDirectory(raceControlDirectory);
        if (simulation != null)
            PrepareSimulationOutputDirectory(simulation.OutputDirectory);

        var startInfo = CreateStartInfo(executablePath, workingDirectory, presetName,
            shutdownFilePath, raceControlDirectory, simulation);
        if (downloadStatsDirectory != null && raceControlDirectory != null && simulation == null)
            startInfo.Environment[DownloadReceipt.DirectoryVariable] = downloadStatsDirectory;
        if (historyFile != null && raceControlDirectory != null && simulation == null)
            startInfo.Environment[History.HistoryDatabase.Variable] = historyFile;

        LastExitCode = null;
        _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        _process.OutputDataReceived += OnOutput;
        _process.ErrorDataReceived += OnOutput;
        _process.Exited += OnExited;
        if (!_process.Start())
        {
            _process.Dispose();
            _process = null;
            throw new InvalidOperationException("Could not start AssettoServer.");
        }

        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        IsSimulation = simulation != null;
        ChangeState(ServerProcessState.Running);
        LogReceived?.Invoke(this, $"{(IsSimulation ? "Simulation" : "Server")} started (PID {_process.Id}).");
        // A fast startup failure may have raised Exited before we set the running state.
        if (_process.HasExited && State == ServerProcessState.Running)
        {
            LastExitCode = _process.ExitCode;
            IsSimulation = false;
            ChangeState(ServerProcessState.Stopped);
        }
    }

    public async Task StopAsync(string shutdownFilePath, TimeSpan? timeout = null)
    {
        var process = _process;
        if (process is null || process.HasExited)
        {
            ReleaseExitedProcess();
            ChangeState(ServerProcessState.Stopped);
            return;
        }

        ChangeState(ServerProcessState.Stopping);
        await StopProcessAsync(process, shutdownFilePath, timeout ?? TimeSpan.FromSeconds(10),
            "Graceful shutdown timed out; terminating the server process.");
        if (ReferenceEquals(_process, process))
            ReleaseExitedProcess();
        if (State != ServerProcessState.Stopped)
            ChangeState(ServerProcessState.Stopped);
    }

    public async Task<int> StopOrphanedServersAsync(string instancesDirectory, TimeSpan? timeout = null)
    {
        int stopped = 0;
        int? trackedProcessId = ProcessId;
        foreach (var process in Process.GetProcessesByName("AssettoServer"))
        {
            using (process)
            {
                if (process.Id == trackedProcessId || process.HasExited)
                    continue;
                string? executablePath = TryGetExecutablePath(process);
                if (executablePath is null
                    || !IsOwnedServerExecutable(executablePath, instancesDirectory))
                    continue;

                string instanceDirectory = Path.GetDirectoryName(executablePath)
                                           ?? throw new InvalidOperationException(
                                               $"Cannot locate the instance folder for PID {process.Id}.");
                string shutdownFilePath = Path.Combine(instanceDirectory, "shutdown.signal");
                LogReceived?.Invoke(this,
                    $"Stopping orphaned Race Control server PID {process.Id} from {instanceDirectory}.");
                await StopProcessAsync(process, shutdownFilePath,
                    timeout ?? TimeSpan.FromSeconds(10),
                    $"Orphaned server PID {process.Id} did not stop gracefully; terminating its process tree.");
                stopped++;
            }
        }

        if (stopped > 0)
            LogReceived?.Invoke(this, $"Stopped {stopped} orphaned Race Control server process(es).");
        return stopped;
    }

    public async Task RestartAsync(string executablePath, string workingDirectory, string presetName,
        string shutdownFilePath, string? raceControlDirectory = null,
        RaceSimulationLaunchOptions? simulation = null)
    {
        await StopAsync(shutdownFilePath);
        Start(executablePath, workingDirectory, presetName, shutdownFilePath,
            raceControlDirectory, simulation);
    }

    internal static ProcessStartInfo CreateStartInfo(string executablePath, string workingDirectory,
        string presetName, string shutdownFilePath, string? raceControlDirectory,
        RaceSimulationLaunchOptions? simulation)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        Add("--preset", presetName);
        Add("--shutdown-file", shutdownFilePath);
        if (!string.IsNullOrWhiteSpace(raceControlDirectory))
            Add("--race-control-directory", raceControlDirectory);
        if (simulation != null)
        {
            startInfo.ArgumentList.Add("--simulate-race");
            Add("--simulation-output", simulation.OutputDirectory);
            Add("--simulation-seed", simulation.Seed.ToString());
            if (simulation.MaximumSimulatedLaps > 0)
                Add("--simulation-max-laps", simulation.MaximumSimulatedLaps.ToString());
            else
                Add("--simulation-max-minutes", simulation.MaximumSimulatedMinutes.ToString());
            Add("--simulation-max-wall-seconds", simulation.MaximumWallSeconds.ToString());
            Add("--simulation-sample-ms", simulation.SampleIntervalMilliseconds.ToString());
            Add("--simulation-time-scale", simulation.TimeScale.ToString(CultureInfo.InvariantCulture));
        }
        return startInfo;

        void Add(string name, string value)
        {
            startInfo.ArgumentList.Add(name);
            startInfo.ArgumentList.Add(value);
        }
    }

    private static void PrepareRaceControlDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        string commandsDirectory = Path.Combine(directory, "commands");
        Directory.CreateDirectory(commandsDirectory);
        foreach (string command in Directory.EnumerateFiles(commandsDirectory, "*.json"))
            File.Delete(command);
        foreach (string liveFile in new[] { "state.json", "track.json", "manual-input.json", "downloads.json" })
        {
            string path = Path.Combine(directory, liveFile);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static void PrepareSimulationOutputDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (string filename in new[] { "events.jsonl", "samples.jsonl", "summary.json" })
        {
            string path = Path.Combine(directory, filename);
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private void OnOutput(object sender, DataReceivedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.Data))
        {
            // Never forward raw server output to the browser. It can include credentials or chat.
            if (args.Data.Contains(" ERR]") || args.Data.Contains(" FTL]"))
                RecordError(args.Data.ToLowerInvariant() switch
                {
                    var line when line.Contains("socket") || line.Contains("bind") => "Network or port error",
                    var line when line.Contains("steam") => "Steam error",
                    var line when line.Contains("checksum") => "Content checksum error",
                    var line when line.Contains("history") => "History recording error",
                    _ => "Game server error · check the host log"
                });
            LogReceived?.Invoke(this, args.Data);
        }
    }

    private void OnExited(object? sender, EventArgs args)
    {
        if (sender is not Process exitedProcess)
            return;
        int? exitCode = TryGetExitCode(exitedProcess);
        LogReceived?.Invoke(this, $"Server exited{(exitCode is null ? string.Empty : $" with code {exitCode}")}.");
        if (ReferenceEquals(_process, exitedProcess))
        {
            LastExitCode = exitCode;
            if (exitCode is not (null or 0)) RecordError($"Server exited with code {exitCode}");
            IsSimulation = false;
            ChangeState(ServerProcessState.Stopped);
        }
    }

    internal static bool IsOwnedServerExecutable(string executablePath, string instancesDirectory)
    {
        if (!Path.GetFileName(executablePath).Equals(ServerPayloadLocator.ExecutableName,
                StringComparison.OrdinalIgnoreCase))
            return false;
        string root = Path.GetFullPath(instancesDirectory);
        string candidate = Path.GetFullPath(executablePath);
        string relative = Path.GetRelativePath(root, candidate);
        return !Path.IsPathRooted(relative)
               && !relative.Equals("..", StringComparison.Ordinal)
               && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
               && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private async Task StopProcessAsync(Process process, string shutdownFilePath,
        TimeSpan timeout, string timeoutMessage)
    {
        if (process.HasExited)
            return;
        await File.WriteAllTextAsync(shutdownFilePath, "stop");
        var wait = process.WaitForExitAsync();
        var completed = await Task.WhenAny(wait, Task.Delay(timeout));
        if (completed != wait && !process.HasExited)
        {
            LogReceived?.Invoke(this, timeoutMessage);
            process.Kill(true);
            await process.WaitForExitAsync();
        }
    }

    private static string? TryGetExecutablePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is Win32Exception
                                         or InvalidOperationException
                                         or NotSupportedException)
        {
            return null;
        }
    }

    private static int? TryGetExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void ReleaseExitedProcess()
    {
        if (_process is not { HasExited: true } process)
            return;
        process.OutputDataReceived -= OnOutput;
        process.ErrorDataReceived -= OnOutput;
        process.Exited -= OnExited;
        process.Dispose();
        _process = null;
        IsSimulation = false;
    }

    private void ChangeState(ServerProcessState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        if (_process is { } process)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(true);
                    process.WaitForExit(5_000);
                }
                catch (Exception exception) when (exception is Win32Exception
                                                 or InvalidOperationException
                                                 or NotSupportedException)
                {
                    // The application is already closing; the next launch will recover this owned process.
                }
            }
            if (process.HasExited)
                ReleaseExitedProcess();
        }
    }
}

public sealed record RaceSimulationLaunchOptions(
    string OutputDirectory,
    int Seed = 1,
    int MaximumSimulatedMinutes = 45,
    int MaximumWallSeconds = 300,
    int SampleIntervalMilliseconds = 500,
    double TimeScale = 0,
    int MaximumSimulatedLaps = 0);

public enum ServerProcessState
{
    Stopped,
    Running,
    Stopping,
}
