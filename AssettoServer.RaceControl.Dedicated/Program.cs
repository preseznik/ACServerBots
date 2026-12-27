using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Players;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;

int port = 0;
bool web = args.Length == 6 && args[4] == "--web" && int.TryParse(args[5], out port) && port is > 0 and <= 65535;
if (args.Length != 4 && !web)
{
    Console.Error.WriteLine("Usage: RaceControl.Dedicated PRESET.json AC_ROOT SERVER_DIR STATE_DIR [--web PORT]");
    return 2;
}

try
{
    var adminKey = Environment.GetEnvironmentVariable("ASRC_WEB_ADMIN_KEY");
    Environment.SetEnvironmentVariable("ASRC_WEB_ADMIN_KEY", null); // Never inherit it in server processes.
    if (web && OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } directory)
    {
        var keyFile = Path.Combine(directory, "admin-key");
        if (File.Exists(keyFile)) adminKey = File.ReadAllText(keyFile).TrimEnd('\r', '\n');
    }
    if (web && (adminKey is not { Length: 64 } || !adminKey.All(Uri.IsHexDigit)))
        throw new InvalidDataException("Set ASRC_WEB_ADMIN_KEY to a randomly generated 32-byte key encoded as 64 hex digits.");
    var admins = SteamIds.Parse(Environment.GetEnvironmentVariable("ASRC_WEB_ADMIN_STEAM_IDS"));
    if (web && admins.Any(id => !SteamIds.IsValid(id)))
        throw new InvalidDataException("ASRC_WEB_ADMIN_STEAM_IDS contains an invalid SteamID64.");
    var paths = new RaceControlPaths(args[3]);
    var preset = new PresetStore(paths).Load(args[0]);
    if (preset.Mode != EventMode.Racing || preset.Network.Hosting != HostingMode.Lan ||
        preset.Network.EnableUpnp || preset.Network.ReviewDownloads)
        throw new InvalidDataException("This preview supports LAN races without UPnP or event downloads.");
    if (web && (port == preset.Network.HttpPort || port == preset.Network.TcpPort))
        throw new InvalidDataException("Choose a Web GUI port separate from the game server ports.");

    var bind = Environment.GetEnvironmentVariable("ASRC_WEB_BIND_ADDRESS") ?? "127.0.0.1";
    var certificatePath = Environment.GetEnvironmentVariable("ASRC_WEB_CERTIFICATE");
    using var certificate = web && certificatePath != null
        ? X509CertificateLoader.LoadPkcs12FromFile(certificatePath, "") : null;
    var webOptions = new RaceControlWebServerOptions(web, bind, port, admins) { Certificate = certificate };

    preset.AssettoCorsaRoot = Path.GetFullPath(args[1]);
    preset.ServerPayloadPath = Path.GetFullPath(args[2]);
    Directory.CreateDirectory(paths.DataRoot);
    string marker = Path.Combine(paths.DataRoot, ".dedicated");
    if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(paths.DataRoot).Any())
        throw new IOException("Use an empty state directory or a previous dedicated server directory.");
    using var lease = File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    using var shutdown = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
    using var terminate = OperatingSystem.IsWindows() ? null :
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; shutdown.Cancel(); });

    var catalog = new AcContentScanner().Scan(preset.AssettoCorsaRoot, shutdown.Token);
    var registrations = new PlayerRegistrationStore(paths);
    using var management = new ServerManagementService(paths, new(), new());
    var control = new DedicatedControl(management, preset, catalog, registrations);
    management.Process.LogReceived += (_, line) => Console.WriteLine(line);
    if (!web)
        management.Process.StateChanged += (_, state) =>
        {
            if (state == ServerProcessState.Stopped) shutdown.Cancel();
        };

    await using var dashboard = web ? new RaceControlWebServer(webOptions,
        paths, control, Console.WriteLine, registrations, adminKey: adminKey) : null;
    try
    {
        await control.LaunchAsync(false, shutdown.Token);
        if (dashboard != null)
            await dashboard.StartAsync(shutdown.Token);
        await Task.Delay(Timeout.Infinite, shutdown.Token);
    }
    catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    finally
    {
        if (dashboard != null) await dashboard.StopAsync();
        if (management.Process.State != ServerProcessState.Stopped) await management.StopAsync();
    }
    return web ? 0 : management.Process.LastExitCode ?? 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
