using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Validation;

namespace AssettoServer.RaceControl.Core.Network;

// Persist only connection metadata with the staged instance, never the passwords.
public sealed record ServerHosting(HostingMode Mode, string Address, int TcpPort, int UdpPort, int HttpPort,
    bool Upnp, bool Locked)
{
    public static ServerHosting From(NetworkOptions options) => new(options.Hosting, options.BindAddress,
        options.TcpPort, options.UdpPort, options.HttpPort, options.IsInternet && options.EnableUpnp,
        !string.IsNullOrWhiteSpace(options.JoinPassword));

    public bool Internet => Mode is HostingMode.Public or HostingMode.Unlisted;
    public string Label => Mode switch
    {
        HostingMode.Public => "Internet · Public",
        HostingMode.Unlisted => "Internet · Unlisted",
        _ => "LAN / VPN",
    };

    public ServerJoinInfo? Invite(string? publicIp)
    {
        if (!Internet || !IPAddress.TryParse(publicIp, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork
            || RaceControlValidator.TryHostAddress(publicIp, out _, out _)
            || address.GetAddressBytes() is [0 or >= 224, ..] or [169, 254, ..] or [198, 18 or 19, ..])
            return null;
        return ServerJoinInfo.Create(address.ToString(), HttpPort);
    }

    // Test only the running instance's local interface. Router reachability needs outside traffic.
    public async Task<LocalPortCheck> CheckLocalAsync()
    {
        if (!RaceControlValidator.TryHostAddress(Address, out _, out _))
            throw new InvalidOperationException("Choose a local server address first.");
        var host = IPAddress.Parse(Address);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var tcp = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Contains(new IPEndPoint(host, TcpPort));
        bool udp = false, http = false;
        try
        {
            using var socket = new UdpClient(AddressFamily.InterNetwork);
            socket.Connect(host, UdpPort);
            await socket.SendAsync(new byte[] { 0xc8 }, timeout.Token); // AC LobbyCheck
            var response = await socket.ReceiveAsync(timeout.Token);
            udp = response.Buffer is [0xc8, var low, var high] && low + (high << 8) == HttpPort;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
                { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 128 * 1024 };
            using var info = JsonDocument.Parse(await client.GetByteArrayAsync($"http://{host}:{HttpPort}/INFO"));
            http = info.RootElement.ValueKind == JsonValueKind.Object
                && info.RootElement.TryGetProperty("port", out var port)
                && port.ValueKind == JsonValueKind.Number && port.TryGetInt32(out int value) && value == UdpPort;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
        return new(tcp, udp, http);
    }
}

public sealed record LocalPortCheck(bool Tcp, bool Udp, bool Http);
