using System.Diagnostics;
using System.Runtime.InteropServices;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Validation;

if (args.Length != 4 || !OperatingSystem.IsLinux())
{
    Console.Error.WriteLine("Usage on Linux: RaceControl.Dedicated PRESET.json AC_ROOT SERVER_DIR STATE_DIR");
    return 2;
}

try
{
    var paths = new RaceControlPaths(args[3]);
    var preset = new PresetStore(paths).Load(args[0]);
    if (preset.Mode != EventMode.Racing || preset.Network.Hosting != HostingMode.Lan ||
        preset.Network.EnableUpnp || preset.Network.ReviewDownloads)
        throw new InvalidDataException("This preview supports LAN races without UPnP or event downloads.");

    preset.AssettoCorsaRoot = Path.GetFullPath(args[1]);
    preset.ServerPayloadPath = Path.GetFullPath(args[2]);
    // Never use an existing, unrelated directory as the disposable instance store.
    Directory.CreateDirectory(paths.DataRoot);
    string marker = Path.Combine(paths.DataRoot, ".dedicated");
    if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(paths.DataRoot).Any())
        throw new IOException("Use an empty state directory or a previous dedicated server directory.");
    using var lease = File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var catalog = new AcContentScanner().Scan(preset.AssettoCorsaRoot);
    var stager = new ServerInstanceStager(paths, new RaceControlValidator(), new ServerConfigurationRenderer());
    var instance = await stager.StageAsync(preset, catalog);
    Console.WriteLine($"Staged {instance.SlotCount} slots, {instance.BotSlotCount} bots. Physics cache hit: {instance.PhysicsCacheHit}");

    var start = new ProcessStartInfo(instance.ExecutablePath)
    {
        WorkingDirectory = instance.RootPath,
        UseShellExecute = false,
        ArgumentList = { "--preset", instance.PresetName, "--shutdown-file", instance.ShutdownFilePath,
                         "--race-control-directory", Path.Combine(instance.RootPath, "live") }
    };
    void Stop(PosixSignalContext signal)
    {
        signal.Cancel = true;
        File.WriteAllText(instance.ShutdownFilePath, "stop");
    }
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    using var server = Process.Start(start) ?? throw new IOException("Server could not start.");
    await server.WaitForExitAsync();
    return server.ExitCode;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
