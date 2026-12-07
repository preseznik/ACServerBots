using Microsoft.Win32;
using System.Runtime.Versioning;

namespace AssettoServer.RaceControl.Core.Content;

public static class InstallationLocator
{
    [SupportedOSPlatform("windows")]
    public static string? FindContentManagerExecutable(string? assettoCorsaRoot)
        => FindContentManagerExecutable(assettoCorsaRoot, null);

    [SupportedOSPlatform("windows")]
    public static string? FindContentManagerExecutable(string? assettoCorsaRoot, Action<string>? diagnostic)
    {
        using var registration = Registry.ClassesRoot.OpenSubKey(@"acmanager\shell\open\command");
        return FindContentManagerExecutable(registration?.GetValue(null) as string,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), assettoCorsaRoot, diagnostic);
    }

    internal static string? FindContentManagerExecutable(string? registeredCommand, string localAppData,
        string? assettoCorsaRoot, Action<string>? diagnostic = null)
    {
        string? command = registeredCommand?.Trim();
        string registrationStatus = "missing";
        if (!string.IsNullOrEmpty(command))
        {
            bool quoted = command[0] == '"';
            int end = quoted ? command.IndexOf('"', 1) : command.IndexOfAny([' ', '\t']);
            string path = quoted ? (end > 0 ? command[1..end] : string.Empty)
                : (end >= 0 ? command[..end] : command);
            registrationStatus = "invalid-command";
            if (Path.IsPathFullyQualified(path)
                && string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(path))
                {
                    diagnostic?.Invoke("registration=ready lookup=registered-executable");
                    return path;
                }
                registrationStatus = "executable-missing";
            }
        }

        const string executableName = "Content Manager.exe";
        string localDirectory = Path.Combine(localAppData, "AcTools Content Manager");
        var candidates = new List<string>
        {
            Path.Combine(localDirectory, executableName),
            Path.Combine(localDirectory, "Content Manager", executableName),
        };
        if (!string.IsNullOrWhiteSpace(assettoCorsaRoot))
        {
            candidates.Add(Path.Combine(assettoCorsaRoot, executableName));
            candidates.Add(Path.Combine(assettoCorsaRoot, "Content Manager", executableName));
        }

        string? found = candidates.FirstOrDefault(File.Exists);
        diagnostic?.Invoke($"registration={registrationStatus} lookup={(found is null ? "not-found" : "standard-location")}");
        return found;
    }

    [SupportedOSPlatform("windows")]
    public static string? FindAssettoCorsaRoot()
    {
        var candidates = new List<string>
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\assettocorsa",
            @"C:\Program Files\Steam\steamapps\common\assettocorsa",
        };

        AddSteamCandidate(candidates, Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"));
        AddSteamCandidate(candidates, Registry.LocalMachine.OpenSubKey(@"Software\WOW6432Node\Valve\Steam"));

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(IsAssettoCorsaRoot);
    }

    public static bool IsAssettoCorsaRoot(string? path) => !string.IsNullOrWhiteSpace(path)
        && Directory.Exists(Path.Combine(path, "content", "cars"))
        && Directory.Exists(Path.Combine(path, "content", "tracks"));

    [SupportedOSPlatform("windows")]
    private static void AddSteamCandidate(List<string> candidates, RegistryKey? key)
    {
        using (key)
        {
            var root = key?.GetValue("SteamPath") as string ?? key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(root))
            {
                candidates.Add(Path.Combine(root, "steamapps", "common", "assettocorsa"));
            }
        }
    }
}
