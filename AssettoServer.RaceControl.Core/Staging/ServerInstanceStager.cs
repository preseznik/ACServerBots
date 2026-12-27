using System.Diagnostics;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Validation;

namespace AssettoServer.RaceControl.Core.Staging;

public sealed record StagingProgress(string Stage, string Message, double? Fraction = null);

public sealed record StagedInstance(
    string RootPath,
    string ExecutablePath,
    string PresetName,
    string ShutdownFilePath,
    int SlotCount,
    int BotSlotCount,
    bool PhysicsCacheHit,
    FpsVisualTheme FpsVisualTheme,
    ServerJoinInfo? Join = null,
    IReadOnlyList<int>? SourceSlotIndexes = null,
    ServerHosting? Hosting = null,
    string? DownloadSummary = null);

public sealed class ServerInstanceStager
{
    public const string PresetName = "race-control";

    private readonly RaceControlPaths _paths;
    private readonly RaceControlValidator _validator;
    private readonly ServerConfigurationRenderer _renderer;

    public ServerInstanceStager(RaceControlPaths paths, RaceControlValidator validator, ServerConfigurationRenderer renderer)
    {
        _paths = paths;
        _validator = validator;
        _renderer = renderer;
    }

    public async Task<StagedInstance> StageAsync(
        RaceControlPreset preset,
        AcContentCatalog catalog,
        IProgress<StagingProgress>? progress = null,
        CancellationToken cancellationToken = default,
        RaceStartRequirement? startRequirement = null,
        Func<IReadOnlyList<EventDownload>, DownloadSelection?>? reviewDownloads = null,
        Func<Task>? stopBeforeReplace = null)
    {
        // Build beside Current so failed physics preparation or cancelled download review
        // leaves both the running server and its files intact.
        string? pending = stopBeforeReplace is null ? null
            : Path.Combine(_paths.InstancesDirectory, $".restart-{Guid.NewGuid():N}");
        try
        {
            var ready = await StageCoreAsync(pending, preset, catalog, progress, cancellationToken,
                startRequirement, reviewDownloads);
            if (pending is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await stopBeforeReplace!();
                await new InstanceStorageManager(_paths).PrepareWorkingDirectoryAsync(progress);
                await MovePreparedServerAsync(pending, ready.RootPath);
            }
            progress?.Report(new("Ready", $"Staged {ready.SlotCount} slots at {ready.RootPath}", 1));
            return ready;
        }
        finally
        {
            if (Directory.Exists(pending)) Directory.Delete(pending, true);
        }
    }

    private static async Task MovePreparedServerAsync(string pending, string current)
    {
        // Windows can briefly deny a directory rename after the physics process exits.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(pending, current);
                return;
            }
            catch (IOException error) when (OperatingSystem.IsWindows() && attempt < 6
                && (error.HResult & 0xffff) is 5 or 32 or 33 && !Directory.Exists(current))
            {
                await Task.Delay(100 * (attempt + 1));
            }
        }
    }

    private async Task<StagedInstance> StageCoreAsync(string? pending, RaceControlPreset preset,
        AcContentCatalog catalog, IProgress<StagingProgress>? progress, CancellationToken cancellationToken,
        RaceStartRequirement? startRequirement, Func<IReadOnlyList<EventDownload>, DownloadSelection?>? reviewDownloads)
    {
        var validation = _validator.Validate(preset, catalog, startRequirement);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine,
                validation.Messages.Where(message => message.Severity == ValidationSeverity.Error).Select(message => message.Message)));
        }

        var rendered = _renderer.Render(preset, catalog, startRequirement: startRequirement);
        int racingSlots = rendered.EffectiveGrid.Count(slot => slot.Mode != SlotMode.Spectator);
        var inspector = preset.Mode == EventMode.Racing && preset.Bots.Enabled
            ? new RaceGridInspector(_paths, preset.AssettoCorsaRoot, preset.ServerPayloadPath) : null;
        var report = inspector?.ReadCached(rendered.Track);
        // A known bad position must not replace the previous working instance.
        report?.RequireUsablePositions(racingSlots);

        if (AssettoServer.Release.ReleaseIdentity.IsReleaseBuild)
            await ComponentInstaller.ValidateServerBinaryAsync(preset.ServerPayloadPath, cancellationToken);
        _paths.EnsureCreated();
        if (pending is null)
            await new InstanceStorageManager(_paths).PrepareWorkingDirectoryAsync(progress, cancellationToken);
        var root = pending ?? _paths.WorkingInstanceDirectory;
        Directory.CreateDirectory(root);
        progress?.Report(new("Copy", "Copying the standalone server payload…", 0));
        await CopyDirectoryAsync(preset.ServerPayloadPath, root, progress, cancellationToken);
        // A server-only archive has its own marker. The staged instance inherits
        // the outer host package's portable root instead.
        string copiedMarker = Path.Combine(root, "portable.json");
        if (File.Exists(copiedMarker)) File.Delete(copiedMarker);
        if (preset.Mode == EventMode.Fps)
        {
            string? pack = AssettoServer.Release.FpsAssetResources.FindRoot(_paths.PackageRoot);
            if (File.Exists(Path.Combine(_paths.FpsAssetsDirectory, "asrc-fps-client.json")))
                pack = _paths.FpsAssetsDirectory;
            if (pack is not null)
            {
                AssettoServer.Release.FpsAssetResources.ValidateRoot(pack);
                string stagedPack = Path.Combine(root, "Packs", "Fps");
                if (!Directory.Exists(stagedPack))
                    await CopyDirectoryAsync(pack, stagedPack, null, cancellationToken);
            }
        }
        Directory.CreateDirectory(Path.Combine(root, "plugins"));

        var presetRoot = Path.Combine(root, "presets", PresetName);
        Directory.CreateDirectory(presetRoot);
        await WriteRenderedConfigurationAsync(presetRoot, rendered, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(presetRoot, "welcome.txt"), "AssettoServer Race Control LAN event", cancellationToken);
        Directory.CreateDirectory(Path.Combine(root, "cfg"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "cfg", "data_track_params.ini"),
            "; LAN Race Control uses the configured UTC fallback." + Environment.NewLine,
            cancellationToken);

        progress?.Report(new("Content", "Copying checksums and AI line…", 0.7));
        var generatedIndexes = await Task.Run(() => CopyServerContent(root, preset, rendered, cancellationToken), cancellationToken);

        var cacheHit = false;
        if (inspector is not null)
        {
            var physicsOutput = Path.Combine(presetRoot, "race-physics.bin");
            var cachePath = PreparedPhysicsAssetCache.GetRacePath(_paths, preset, rendered);
            // If a smaller cached asset has lost its diagnostic, recheck whether the
            // track simply has fewer starts or an unsafe slot interrupts this roster.
            int cachedSlots = File.Exists(cachePath) ? RacePhysicsAssetMetadataReader.ReadGridSlotCount(cachePath) : 0;
            if (cachedSlots > 0 && (report is null ? cachedSlots >= racingSlots : report.Slots == cachedSlots))
            {
                File.Copy(cachePath, physicsOutput, true);
                cacheHit = true;
                progress?.Report(new("Physics", "Reused prepared rigid-body geometry from the local cache.", 0.9));
            }
            else
            {
                progress?.Report(new("Physics", "Preparing exact track, grid, and car collision geometry…", 0.8));
                report = await PreparePhysicsAsync(root, preset, rendered, physicsOutput, progress, cancellationToken);
                if (report is not null) inspector.Store(rendered.Track, report);
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                File.Copy(physicsOutput, cachePath, true);
                report?.RequireUsablePositions(racingSlots);
            }

            int physicalGridSlots = RacePhysicsAssetMetadataReader.ReadGridSlotCount(physicsOutput);
            if (report?.Limit is not null)
                progress?.Report(new("Physics", $"Using {racingSlots} of {physicalGridSlots} safe positions. {report.Limit}", 0.9));
            if (physicalGridSlots < racingSlots)
            {
                if (physicalGridSlots < 2)
                    throw new InvalidOperationException("The selected layout exposes fewer than two physical AC_START grid positions.");
                int requestedSlots = racingSlots;
                rendered = _renderer.Render(preset, catalog, physicalGridSlots, startRequirement);
                await WriteRenderedConfigurationAsync(presetRoot, rendered, cancellationToken);
                progress?.Report(new("Physics",
                    $"Layout contains {physicalGridSlots} physical grid positions; reduced the racing grid from {requestedSlots} to {rendered.EffectiveGrid.Count(slot => slot.Mode != SlotMode.Spectator)} slots.",
                    0.92));
            }
        }
        else if (preset.Mode == EventMode.Fps)
        {
            var geometryOutput = Path.Combine(presetRoot, "fps-arena-geometry.bin");
            var navigationOutput = Path.Combine(presetRoot, "fps-arena-navigation.bin");
            var cachePaths = PreparedPhysicsAssetCache.GetFpsPaths(_paths, preset, rendered.Track);
            if (cachePaths.IsComplete)
            {
                cachePaths.CopyTo(geometryOutput, navigationOutput);
                cacheHit = true;
                progress?.Report(new("Physics", "Reused prepared FPS arena geometry and navigation from the local cache.", 0.9));
            }
            else
            {
                progress?.Report(new("Physics", "Preparing physical FPS arena geometry and navigation…", 0.8));
                await PrepareFpsGeometryAsync(root, preset, rendered, geometryOutput,
                    navigationOutput, progress, cancellationToken);
                cachePaths.StoreFrom(geometryOutput, navigationOutput);
            }
        }

        // The physical grid limit can remove cars. Only offer the final roster.
        string? downloadSummary = null;
        if (preset.Mode == EventMode.Racing && preset.Network.ReviewDownloads && reviewDownloads != null)
        {
            progress?.Report(new("Downloads", "Checking event files and sizes…", 0.93));
            var items = await Task.Run(() => EventDownload.Inspect(preset.AssettoCorsaRoot, rendered, cancellationToken, generatedIndexes),
                cancellationToken);
            if (reviewDownloads(items) is { } selection)
                downloadSummary = await Task.Run(() => EventDownload.PackageAsync(root, presetRoot,
                    items, selection, progress, cancellationToken), cancellationToken);
        }

        var botSlots = preset.Mode == EventMode.Fps
            ? rendered.EffectiveGrid.Count(slot => slot.Mode is SlotMode.Auto or SlotMode.Fixed)
            : preset.Bots.Enabled
            ? rendered.EffectiveGrid.Count(slot => slot.Mode is SlotMode.Auto or SlotMode.Fixed)
            : 0;
        var spectatorSlots = rendered.EffectiveGrid.Count(slot => slot.Mode == SlotMode.Spectator);
        var manifest = new
        {
            schemaVersion = 2,
            mode = preset.Mode.ToString(),
            fpsVisualTheme = preset.Mode == EventMode.Fps ? preset.Fps.Theme.ToString() : null,
            presetId = preset.Id,
            presetName = preset.Name,
            createdAt = DateTimeOffset.Now,
            track = rendered.Track.Key,
            cars = rendered.Cars.Select(car => car.Id).ToArray(),
            slots = rendered.EffectiveGrid.Count,
            botSlots,
            spectatorSlots,
            physicsFidelity = preset.Mode == EventMode.Racing ? preset.Bots.PhysicsFidelity.ToString() : null,
            physicsCacheHit = cacheHit,
            bindAddress = preset.Network.BindAddress,
            hosting = preset.Network.Hosting.ToString(),
            ports = new { preset.Network.TcpPort, preset.Network.UdpPort, preset.Network.HttpPort },
        };
        await File.WriteAllTextAsync(
            Path.Combine(root, "race-control-instance.json"),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        string current = _paths.WorkingInstanceDirectory;
        return new StagedInstance(
            current,
            Path.Combine(current, ServerPayloadLocator.ExecutableName),
            PresetName,
            Path.Combine(current, "shutdown.signal"),
            rendered.EffectiveGrid.Count,
            botSlots,
            cacheHit,
            preset.Fps.Theme,
            ServerJoinInfo.Create(preset.Network.BindAddress, preset.Network.HttpPort),
            rendered.SourceSlotIndexes, ServerHosting.From(preset.Network), downloadSummary);
    }

    private static async Task WriteRenderedConfigurationAsync(string presetRoot,
        RenderedServerConfiguration rendered, CancellationToken cancellationToken)
    {
        rendered.ServerConfiguration.Save(Path.Combine(presetRoot, "server_cfg.ini"));
        rendered.EntryList.Save(Path.Combine(presetRoot, "entry_list.ini"));
        await File.WriteAllTextAsync(Path.Combine(presetRoot, "extra_cfg.yml"),
            rendered.ExtraConfiguration, cancellationToken);
    }

    private static async Task CopyDirectoryAsync(
        string source,
        string destination,
        IProgress<StagingProgress>? progress,
        CancellationToken cancellationToken)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToArray();
        for (var index = 0; index < files.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourcePath = files[index];
            var relative = Path.GetRelativePath(source, sourcePath);
            // A custom payload may include a previous server's download configuration.
            if (relative.StartsWith(Path.Combine("presets", PresetName, "cm_content") + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase)
                || relative.Equals(Path.Combine("presets", PresetName, "cm_wrapper_params.json"), StringComparison.OrdinalIgnoreCase))
                continue;
            var destinationPath = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
            await using var output = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true);
            await input.CopyToAsync(output, cancellationToken);
            if (!OperatingSystem.IsWindows() && relative == ServerPayloadLocator.ExecutableName)
                File.SetUnixFileMode(destinationPath, File.GetUnixFileMode(destinationPath) | UnixFileMode.UserExecute);
            if (index % 20 == 0 || index + 1 == files.Length)
            {
                progress?.Report(new("Copy", $"Copied {index + 1} of {files.Length} server files…", files.Length == 0 ? 0.6 : 0.6 * (index + 1) / files.Length));
            }
        }
    }

    private static void CopyTrackChecksums(string root, string acRoot, AcTrackLayout track)
    {
        // Keep the client's exact bytes and relative paths. Layouts have their own surface data.
        static void CopyIfPresent(string source, string destination)
        {
            if (!File.Exists(source)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
        }

        string system = Path.Combine("system", "data", "surfaces.ini");
        CopyIfPresent(Path.Combine(acRoot, system), Path.Combine(root, system));

        string target = Path.Combine(root, "content", "tracks", track.TrackId);
        string surfaces = Path.Combine(track.LayoutId, "data", "surfaces.ini");
        CopyIfPresent(Path.Combine(track.RootPath, surfaces), Path.Combine(target, surfaces));
        CopyIfPresent(Path.Combine(track.RootPath, "surfaces.ini"), Path.Combine(target, "surfaces.ini"));

        if (File.Exists(track.ModelsIniPath))
        {
            string models = Path.GetFileName(track.ModelsIniPath);
            if (models == "models.ini") models = Path.Combine(track.LayoutId, models);
            CopyIfPresent(track.ModelsIniPath, Path.Combine(target, models));
        }
        else if (track.StandaloneModelPath is { } model)
        {
            // Single-model tracks can have no models.ini at all.
            CopyIfPresent(model, Path.Combine(target, Path.GetFileName(model)));
        }
    }

    private static Dictionary<string, byte[]> CopyServerContent(string root, RaceControlPreset preset,
        RenderedServerConfiguration rendered,
        CancellationToken cancellationToken)
    {
        var indexes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var car in rendered.Cars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var carDestination = Path.Combine(root, "content", "cars", car.Id);
            Directory.CreateDirectory(carDestination);
            if (car.HasDataAcd)
            {
                File.Copy(car.DataAcdPath!, Path.Combine(carDestination, "data.acd"), true);
                continue;
            }

            var source = new DirectoryInfo(Path.Combine(car.RootPath, "data"));
            if (!car.HasPhysics || source.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException($"Missing or linked physics data for {car.Id}.");

            // Never mix a custom server payload's old checksum files with the selected car.
            string data = Path.Combine(carDestination, "data");
            if (File.Exists(Path.Combine(carDestination, "data.acd")) || Directory.Exists(data))
                throw new InvalidDataException($"The server payload already contains physics for {car.Id}. Use a clean server payload.");
            Directory.CreateDirectory(data);
            foreach (var file in source.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Linked physics file for {car.Id}: {file.Name}");
                file.CopyTo(Path.Combine(data, file.Name));
            }
            if (!File.Exists(Path.Combine(data, "proview_nodes.ini")))
            {
                var slot = rendered.EffectiveGrid.First(s => s.CarId.Equals(car.Id, StringComparison.OrdinalIgnoreCase));
                if (ProviewNodes.Generate(car, data, slot.SkinId) is { } nodes)
                {
                    File.WriteAllBytes(Path.Combine(data, "proview_nodes.ini"), nodes);
                    indexes.Add(car.Id, nodes);
                }
            }
        }

        if (preset.Mode == EventMode.Racing)
            CopyTrackChecksums(root, preset.AssettoCorsaRoot, rendered.Track);

        if (!File.Exists(rendered.Track.FastLanePath))
            return indexes;

        var aiDestination = string.IsNullOrEmpty(rendered.Track.LayoutId)
            ? Path.Combine(root, "content", "tracks", rendered.Track.TrackId, "ai")
            : Path.Combine(root, "content", "tracks", rendered.Track.TrackId, rendered.Track.LayoutId, "ai");
        Directory.CreateDirectory(aiDestination);
        File.Copy(rendered.Track.FastLanePath, Path.Combine(aiDestination, "fast_lane.ai"), true);
        return indexes;
    }

    private static async Task<RaceGridReport?> PreparePhysicsAsync(
        string root,
        RaceControlPreset preset,
        RenderedServerConfiguration rendered,
        string output,
        IProgress<StagingProgress>? progress,
        CancellationToken cancellationToken)
    {
        var startInfo = RaceGridInspector.CreateProcess(root, "--prepare-race-physics",
            preset.AssettoCorsaRoot, rendered.Track);
        startInfo.ArgumentList.Add("--cars");
        startInfo.ArgumentList.Add(string.Join(';', rendered.RacingCars.Select(car => car.Id)));
        startInfo.ArgumentList.Add("--physics-output");
        startInfo.ArgumentList.Add(output);

        using var process = new Process { StartInfo = startInfo };
        var errorOutput = new System.Text.StringBuilder();
        RaceGridReport? report = null;
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data?.StartsWith(RaceGridReport.Prefix, StringComparison.Ordinal) == true)
                report = RaceGridReport.Parse(args.Data[RaceGridReport.Prefix.Length..]);
            else if (!string.IsNullOrWhiteSpace(args.Data))
            {
                progress?.Report(new("Physics", args.Data, 0.85));
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
                errorOutput.AppendLine(args.Data);
            if (!string.IsNullOrWhiteSpace(args.Data))
            {
                progress?.Report(new("Physics", args.Data, 0.85));
            }
        };
        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start AssettoServer physics preparation.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0 || !File.Exists(output))
        {
            throw new InvalidOperationException($"Rigid-body physics preparation failed with exit code {process.ExitCode}."
                                                + (errorOutput.Length == 0 ? string.Empty
                                                    : Environment.NewLine + errorOutput));
        }
        return report;
    }

    private static async Task PrepareFpsGeometryAsync(
        string root,
        RaceControlPreset preset,
        RenderedServerConfiguration rendered,
        string output,
        string navigationOutput,
        IProgress<StagingProgress>? progress,
        CancellationToken cancellationToken)
    {
        var metadataOutput = Path.Combine(Path.GetDirectoryName(output)!, "fps-arena-generated.json");
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(root, ServerPayloadLocator.ExecutableName),
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--prepare-fps-arena");
        startInfo.ArgumentList.Add("--ac-root");
        startInfo.ArgumentList.Add(FpsArenaPreparationService.GetTrackContentRoot(rendered.Track));
        startInfo.ArgumentList.Add("--track");
        startInfo.ArgumentList.Add(rendered.Track.TrackId);
        if (!string.IsNullOrEmpty(rendered.Track.LayoutId))
        {
            startInfo.ArgumentList.Add("--track-config");
            startInfo.ArgumentList.Add(rendered.Track.LayoutId);
        }
        startInfo.ArgumentList.Add("--fps-arena-output");
        startInfo.ArgumentList.Add(metadataOutput);
        startInfo.ArgumentList.Add("--fps-geometry-output");
        startInfo.ArgumentList.Add(output);
        startInfo.ArgumentList.Add("--fps-navigation-output");
        startInfo.ArgumentList.Add(navigationOutput);
        startInfo.ArgumentList.Add("--fps-bounds-padding");
        startInfo.ArgumentList.Add(preset.Fps.ArenaBoundsPaddingMeters.ToString(
            System.Globalization.CultureInfo.InvariantCulture));
        FpsArenaPreparationService.AddCollisionOverrides(startInfo, preset.Fps.Arena);

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
                progress?.Report(new("Physics", args.Data, 0.85));
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (!string.IsNullOrWhiteSpace(args.Data))
                progress?.Report(new("Physics", args.Data, 0.85));
        };
        if (!process.Start())
            throw new InvalidOperationException("Could not start AssettoServer FPS geometry preparation.");

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0 || !File.Exists(output) || !File.Exists(navigationOutput))
            throw new InvalidOperationException($"FPS arena geometry/navigation preparation failed with exit code {process.ExitCode}.");
    }
}
