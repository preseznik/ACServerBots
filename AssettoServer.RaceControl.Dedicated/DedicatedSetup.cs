using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;

internal sealed record DedicatedSetup(string Preset, string Content, string Bind, int Port)
{
    public const string Usage = """
        RaceControl.Dedicated [--setup | --run | --show-admin-key | --regenerate-admin-key] [STATE_DIR]
        RaceControl.Dedicated PRESET.json AC_ROOT SERVER_DIR STATE_DIR [--web PORT]
        """;

    public static FileStream Lock(string state)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(state);
        else Directory.CreateDirectory(state, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string marker = Path.Combine(state, ".dedicated");
        if (!File.Exists(marker) && Directory.EnumerateFileSystemEntries(state).Any())
            throw new IOException("Use an empty state directory or a previous dedicated server directory.");
        try { return File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new IOException("Stop the dedicated host before changing its settings or key.", e); }
    }

    public static RaceControlPreset LoadPreset(RaceControlPaths paths, string file)
    {
        var preset = new PresetStore(paths).Load(file);
        if (preset.Mode != EventMode.Racing || !Enum.IsDefined(preset.Network.Hosting) ||
            (!preset.Network.IsInternet && preset.Network.EnableUpnp) || preset.Network.ReviewDownloads)
            throw new InvalidDataException("Choose a racing preset without desktop download review. UPnP requires Internet hosting.");
        return preset;
    }

    public static void CheckPort(RaceControlPreset preset, int port)
    {
        if (port == preset.Network.HttpPort || port == preset.Network.TcpPort || port == preset.Network.UdpPort)
            throw new InvalidDataException("Choose a Web GUI port separate from the game server ports.");
    }

    private static string Ask(string prompt, string? fallback = null)
    {
        Console.Write(prompt + (fallback == null ? " > " : $" [{fallback}] > "));
        string input = Console.ReadLine()?.Trim().Trim('"') ?? throw new IOException("Setup cancelled.");
        return input.Length != 0 ? input : fallback ?? throw new InvalidDataException("A path is required.");
    }

    public static DedicatedSetup Configure(string state, string? servicePreset = null)
    {
        Console.WriteLine("Race Control dedicated server setup");
        if (servicePreset == null) Console.WriteLine($"Private settings folder: {state}");
        string presetFile = servicePreset ?? Path.GetFullPath(Ask("Racing preset JSON"));
        var preset = LoadPreset(new RaceControlPaths(state), presetFile);
        string content = "";
        if (servicePreset == null)
        {
            content = Path.GetFullPath(Ask("Private Assetto Corsa folder (contains content)"));
            foreach (var kind in new[] { "cars", "tracks", "weather" })
                if (!Directory.Exists(Path.Combine(content, "content", kind)))
                    throw new DirectoryNotFoundException($"Missing content/{kind}.");
        }

        var addresses = NetworkAddressService.GetServerIpv4Addresses();
        Console.WriteLine("Use 127.0.0.1 for local access. A LAN address enables HTTPS for players and administrators.");
        Console.WriteLine("Available addresses: " + string.Join(", ", addresses));
        string bind = Ask("Web GUI address", "127.0.0.1");
        if (!addresses.Contains(bind)) throw new InvalidDataException("Choose an address from the list.");
        if (!int.TryParse(Ask("Web GUI port", "8772"), out int port) || port is < 1 or > 65535)
            throw new InvalidDataException("Choose a port between 1 and 65535.");
        CheckPort(preset, port);

        bool lan = bind != "127.0.0.1";
        if (lan) CreateCertificate(state, bind);
        var settings = new DedicatedSetup(presetFile, content, bind, port);
        if (servicePreset == null)
        {
            DedicatedAdminKey.GetOrCreate(state);
            DedicatedAdminKey.WritePrivate(Path.Combine(state, "dedicated.json"), JsonSerializer.SerializeToUtf8Bytes(settings));
            Console.WriteLine($"Start with RaceControl.Dedicated --run \"{state}\"");
            Console.WriteLine($"Show the key with RaceControl.Dedicated --show-admin-key \"{state}\"");
        }
        else
        {
            File.WriteAllText(Path.Combine(state, "host.env"),
                $"ASRC_WEB_PORT={port}\nASRC_WEB_BIND_ADDRESS={bind}\n");
        }
        var url = $"{(lan ? "https" : "http")}://{bind}:{port}";
        Console.WriteLine($"Players: {url}/#players");
        Console.WriteLine($"Administration: {url}/admin");
        return settings;
    }

    private static void CreateCertificate(string state, string address)
    {
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=Race Control", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Parse(address));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        var now = DateTimeOffset.UtcNow;
        using var cert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
        DedicatedAdminKey.WritePrivate(Path.Combine(state, "web.pfx"), cert.Export(X509ContentType.Pfx, ""));
        DedicatedAdminKey.WritePrivate(Path.Combine(state, "web.cer"), cert.RawData);
        Console.WriteLine($"Generated a one-year self-signed certificate for {address}. Share only web.cer.");
        Console.WriteLine($"Verify SHA-256 before trusting it: {cert.GetCertHashString(HashAlgorithmName.SHA256)}");
    }
}
