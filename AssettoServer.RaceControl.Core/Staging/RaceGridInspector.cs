using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Staging;

public sealed record RaceGridReport([property: JsonRequired] int Slots,
    [property: JsonRequired] string? Limit, [property: JsonRequired] int Corrected)
{
    internal const string Prefix = "ASRC_GRID ";

    internal static RaceGridReport? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var result = JsonSerializer.Deserialize<RaceGridReport>(json);
            if (result is null || result.Corrected < 0 || result.Corrected > result.Slots
                || result.Limit is not null && string.IsNullOrWhiteSpace(result.Limit)) return null;
            return result is { Slots: >= 2 and <= 254 } or { Slots: 0, Limit: not null } ? result : null;
        }
        catch (JsonException) { return null; }
    }

    // A genuine short grid can still use the launcher's existing physical capacity cap.
    // A gap or unsafe position inside a requested roster must never drop a driver silently.
    internal void RequireUsablePositions(int racingSlots)
    {
        if (Limit is null || racingSlots <= Slots) return;
        if (Slots == 0) throw new InvalidOperationException($"Bot grid unavailable. {Limit}");
        throw new InvalidOperationException($"Only the first {Slots} starting positions are usable. "
            + $"Reduce the grid from {racingSlots} to {Slots} cars or choose another layout. {Limit}");
    }
}

public sealed class RaceGridInspector(RaceControlPaths paths, string acRoot, string server)
{
    public RaceGridReport? ReadCached(AcTrackLayout track)
    {
        try
        {
            string file = PreparedPhysicsAssetCache.GetGridPath(paths, server, track);
            return File.Exists(file) ? RaceGridReport.Parse(File.ReadAllText(file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal void Store(AcTrackLayout track, RaceGridReport report)
    {
        string file = PreparedPhysicsAssetCache.GetGridPath(paths, server, track);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(report));
            File.Move(temporary, file, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public async Task<RaceGridReport> CheckAsync(AcTrackLayout track, CancellationToken cancellationToken)
    {
        string executable = Path.Combine(server, ServerPayloadLocator.ExecutableName);
        if (string.IsNullOrWhiteSpace(server) || !File.Exists(executable))
            throw new InvalidOperationException("Select the Race Control server in Settings to check this grid.");
        if (AssettoServer.Release.ReleaseIdentity.IsReleaseBuild)
            await ComponentInstaller.ValidateServerBinaryAsync(server, cancellationToken);

        var start = CreateProcess(server, "--check-race-grid", acRoot, track);
        using var process = new Process { StartInfo = start };
        cancellationToken.ThrowIfCancellationRequested();
        if (!process.Start()) throw new IOException("Unable to start the grid check.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            string? line = (await output).Split('\n').FirstOrDefault(s => s.StartsWith(RaceGridReport.Prefix, StringComparison.Ordinal));
            var result = RaceGridReport.Parse(line?[RaceGridReport.Prefix.Length..]);
            string error = (await errors).Trim();
            if (result is null || (process.ExitCode != 0 && result.Slots != 0))
                throw new InvalidOperationException(error.Length == 0 || error.Contains("check-race-grid")
                    ? "This server cannot check grids. Select the matching Race Control server in Settings."
                    : error.Split('\n')[0]);
            cancellationToken.ThrowIfCancellationRequested();
            Store(track, result);
            return result;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    internal static ProcessStartInfo CreateProcess(string directory, string command, string root, AcTrackLayout track)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, ServerPayloadLocator.ExecutableName))
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { command, "--ac-root", root, "--track", track.TrackId }
        };
        if (!string.IsNullOrEmpty(track.LayoutId))
        {
            start.ArgumentList.Add("--track-config");
            start.ArgumentList.Add(track.LayoutId);
        }
        return start;
    }
}
