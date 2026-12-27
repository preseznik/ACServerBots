using AssettoServer.Release;

namespace AssettoServer.RaceControl.Core.Infrastructure;

public static class ServerPayloadLocator
{
    public static string ExecutableName => OperatingSystem.IsWindows() ? "AssettoServer.exe" : "AssettoServer";

    public static string? Find(bool requireMatchingRelease, params string?[] candidates) =>
        candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path)
            && File.Exists(Path.Combine(path, ExecutableName))
            && (!requireMatchingRelease || ReleaseIdentity.ValidateServer(path) is null));
}
