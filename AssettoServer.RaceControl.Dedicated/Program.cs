using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Players;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;

try
{
    if (args is ["--setup-service", var config, var servicePreset] && OperatingSystem.IsLinux())
    {
        DedicatedSetup.Configure(config, servicePreset);
        return 0;
    }

    DedicatedSetup? saved = null;
    if (args.Length <= 2)
    {
        string state = args.Length == 2 ? Path.GetFullPath(args[1]) : DedicatedAdminKey.DefaultDirectory;
        var file = Path.Combine(state, "dedicated.json");
        string command = args.Length == 0 ? "--run" : args[0];
        switch (command)
        {
            case "--show-admin-key":
                Console.WriteLine(DedicatedAdminKey.Read(state));
                return 0;
            case "--regenerate-admin-key":
                if (!File.Exists(Path.Combine(state, ".dedicated")))
                    throw new InvalidDataException("Select an existing dedicated state directory.");
                using (DedicatedSetup.Lock(state)) DedicatedAdminKey.GetOrCreate(state, regenerate: true);
                Console.WriteLine("Replaced admin key. Use --show-admin-key to view it privately.");
                return 0;
            case "--setup":
            case "--run":
                if (command == "--setup" || (args.Length == 0 && !File.Exists(file)))
                {
                    using var setupLock = DedicatedSetup.Lock(state);
                    DedicatedSetup.Configure(state);
                    if (command == "--setup") return 0;
                }
                if (!File.Exists(file)) throw new InvalidDataException("Run --setup first.");
                saved = JsonSerializer.Deserialize<DedicatedSetup>(File.ReadAllText(file))
                    ?? throw new InvalidDataException("Run --setup first.");
                args = [saved.Preset, saved.Content, Path.Combine(AppContext.BaseDirectory, "..", "server"),
                    state, "--web", saved.Port.ToString()];
                break;
            default:
                Console.WriteLine(DedicatedSetup.Usage);
                return command == "--help" ? 0 : 2;
        }
    }
    int port = 0;
    bool web = args.Length == 6 && args[4] == "--web" && int.TryParse(args[5], out port) && port is > 0 and <= 65535;
    if (args.Length != 4 && !web)
    {
        Console.Error.WriteLine(DedicatedSetup.Usage);
        return 2;
    }

    var adminKey = saved == null ? Environment.GetEnvironmentVariable("ASRC_WEB_ADMIN_KEY") : null;
    Environment.SetEnvironmentVariable("ASRC_WEB_ADMIN_KEY", null); // Never inherit it in server processes.
    if (web && saved == null && OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY") is { Length: > 0 } directory)
    {
        var keyFile = Path.Combine(directory, "admin-key");
        if (File.Exists(keyFile)) adminKey = File.ReadAllText(keyFile).TrimEnd('\r', '\n');
    }
    if (web && adminKey != null && (adminKey.Length != 64 || !adminKey.All(Uri.IsHexDigit)))
        throw new InvalidDataException("Set ASRC_WEB_ADMIN_KEY to a randomly generated 32-byte key encoded as 64 hex digits.");
    var admins = SteamIds.Parse(Environment.GetEnvironmentVariable("ASRC_WEB_ADMIN_STEAM_IDS"));
    if (web && admins.Any(id => !SteamIds.IsValid(id)))
        throw new InvalidDataException("ASRC_WEB_ADMIN_STEAM_IDS contains an invalid SteamID64.");
    var paths = new RaceControlPaths(args[3]);
    var preset = DedicatedSetup.LoadPreset(paths, args[0]);

    var bind = saved?.Bind ?? Environment.GetEnvironmentVariable("ASRC_WEB_BIND_ADDRESS") ?? "127.0.0.1";
    var certificatePath = saved == null ? Environment.GetEnvironmentVariable("ASRC_WEB_CERTIFICATE")
        : bind != "127.0.0.1" ? Path.Combine(paths.DataRoot, "web.pfx") : null;
    using var certificate = web && certificatePath != null
        ? X509CertificateLoader.LoadPkcs12FromFile(certificatePath, "") : null;
    var webOptions = new RaceControlWebServerOptions(web, bind, port, admins)
    {
        Certificate = certificate,
        PlayerCertificatePath = Environment.GetEnvironmentVariable("ASRC_PLAYER_CERTIFICATE")
            ?? Path.Combine(paths.DataRoot, "players.pfx")
    };

    preset.AssettoCorsaRoot = Path.GetFullPath(args[1]);
    preset.ServerPayloadPath = Path.GetFullPath(args[2]);
    using var lease = DedicatedSetup.Lock(paths.DataRoot);
    var store = new ActiveEventStore(paths.DataRoot,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(args[0]))),
        preset.AssettoCorsaRoot);
    bool autoStart = false;
    if (web)
    {
        (preset, autoStart) = store.Restore(preset);
        DedicatedSetup.CheckPort(preset, port);
    }
    else if (preset.Network.IsInternet)
        throw new InvalidDataException("Use --web to review and confirm Internet hosting.");

    if (web && adminKey == null)
    {
        adminKey = DedicatedAdminKey.GetOrCreate(paths.DataRoot);
        Console.WriteLine($"Show the key with RaceControl.Dedicated --show-admin-key \"{paths.DataRoot}\"");
    }
    using var shutdown = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
    using var terminate = OperatingSystem.IsWindows() ? null :
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal => { signal.Cancel = true; shutdown.Cancel(); });

    var catalog = new AcContentScanner().Scan(preset.AssettoCorsaRoot, shutdown.Token);
    var registrations = new PlayerRegistrationStore(paths);
    using var management = new ServerManagementService(paths, new(), new());
    var control = new DedicatedControl(management, preset, catalog, registrations, store, autoStart);
    management.Process.LogReceived += (_, line) => Console.WriteLine(line);
    if (!web)
        management.Process.StateChanged += (_, state) =>
        {
            if (state == ServerProcessState.Stopped) shutdown.Cancel();
        };

    RaceControlWebServer? dashboard = null;
    async Task CheckDashboardAsync()
    {
        // Never follow the game onto another IP. A LAN certificate is issued for the
        // configured IP, and a different interface is not approved for administration.
        var network = control.ReadEvent().Preset.Network;
        bool available = bind == "127.0.0.1" || (network.BindAddress == bind && network.AutomaticBinding is { } binding
            ? binding.Resolve(bind, LanBinding.Current()) == bind
            : NetworkAddressService.GetServerIpv4Addresses().Contains(bind));
        var local = new RaceControlWebServerOptions(true, "127.0.0.1", port)
        {
            PlayerCertificatePath = webOptions.PlayerCertificatePath
        };
        var options = available ? webOptions : local;
        if (dashboard?.BrowserUrl == options.BrowserUrl && dashboard.IsRunning) return;
        if (dashboard != null) await dashboard.DisposeAsync();
        if (!available) Console.WriteLine($"Admin address {bind} unavailable. Using authenticated localhost access only.");
        dashboard = new RaceControlWebServer(options, paths, control, Console.WriteLine, registrations, adminKey: adminKey);
        try { await dashboard.StartAsync(shutdown.Token); }
        catch (Exception ex) when (available && bind != "127.0.0.1" &&
            ex is IOException or System.Net.Sockets.SocketException)
        {
            // DHCP can remove the address between enumeration and Kestrel's bind.
            await dashboard.DisposeAsync();
            Console.Error.WriteLine($"Admin listener unavailable. Using localhost only. {ex.Message}");
            dashboard = new RaceControlWebServer(local, paths, control, Console.WriteLine, registrations, adminKey: adminKey);
            await dashboard.StartAsync(shutdown.Token);
        }
    }

    try
    {
        if (web && !webOptions.TryValidate(out var validationError)) throw new InvalidDataException(validationError);
        if (web && bind != "127.0.0.1" && certificate == null)
            throw new InvalidDataException("A LAN dashboard requires HTTPS.");
        // An admin may remove a folder used by the startup preset. Keep the editor
        // accessible so the missing content can be restored after a service restart.
        if (web && (!catalog.Tracks.Any(t => t.TrackId == preset.TrackId && t.LayoutId == preset.TrackLayoutId)
                    || preset.Grid.Any(slot => !catalog.Cars.Any(c => c.Id == slot.CarId))))
            Console.WriteLine("Startup content is missing. Restore it or apply another preset in the Web GUI.");
        else if (preset.Network.IsInternet && !autoStart)
            Console.WriteLine("Internet hosting awaits confirmation in the Web GUI.");
        else
        {
            try { await control.LaunchOnBootAsync(shutdown.Token); }
            catch (Exception error) when (web && error is not OperationCanceledException)
            {
                Console.Error.WriteLine($"Startup failed. Review the event and Network in the Web GUI. {error.Message}");
            }
        }
        if (!web) await Task.Delay(Timeout.Infinite, shutdown.Token);
        await CheckDashboardAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(shutdown.Token))
        {
            await CheckDashboardAsync();
            await control.CheckAddressAsync(shutdown.Token);
        }
    }
    catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    finally
    {
        if (dashboard != null) await dashboard.DisposeAsync();
        if (management.Process.State != ServerProcessState.Stopped) await management.StopAsync();
    }
    return web ? 0 : management.Process.LastExitCode ?? 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
