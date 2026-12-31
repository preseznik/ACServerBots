using System.Security.Cryptography;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using Microsoft.AspNetCore.Http;

namespace AssettoServer.RaceControl.Core.Web;

// Passwords are write-only. Null preserves a password and an explicit empty string removes it.
internal sealed record WebNetwork(string Revision, string Hosting, string BindAddress,
    ushort TcpPort, ushort UdpPort, ushort HttpPort, bool Upnp, bool AutoStart,
    string? JoinPassword, string? AdminPassword, bool Automatic = false)
{
    internal NetworkOptions Apply(NetworkOptions current, int dashboardPort)
    {
        if (!Enum.TryParse<HostingMode>(Hosting, out var mode) || !Enum.IsDefined(mode) || mode.ToString() != Hosting)
            throw new EditorError("Choose a hosting mode.");
        var next = current with
        {
            Hosting = mode, BindAddress = BindAddress, TcpPort = TcpPort, UdpPort = UdpPort, HttpPort = HttpPort,
            EnableUpnp = Upnp, JoinPassword = JoinPassword ?? current.JoinPassword,
            AdminPassword = AdminPassword ?? current.AdminPassword
        };
        if (mode == HostingMode.Lan && (Upnp || AutoStart))
            throw new EditorError("LAN hosting cannot request Internet options.");
        next.AutomaticBinding = null;
        if (Automatic)
        {
            if (current.BindAddress == BindAddress && current.AutomaticBinding != null)
                next.AutomaticBinding = current.AutomaticBinding;
            else
            {
                var matches = LanBinding.Current().Where(x => x.Address == BindAddress).ToArray();
                if (matches.Length != 1)
                    throw new EditorError("Choose a private LAN address on a single adapter for automatic binding.");
                next.AutomaticBinding = matches[0].Adapter;
            }
        }
        else if (!NetworkAddressService.GetServerIpv4Addresses().Contains(BindAddress))
            throw new EditorError("Choose an IPv4 address on this host.");
        if (TcpPort == 0 || UdpPort == 0 || HttpPort == 0 || HttpPort == TcpPort
            || TcpPort == dashboardPort || HttpPort == dashboardPort || UdpPort == dashboardPort)
            throw new EditorError("Use ports 1–65535, separate TCP and HTTP ports and keep the dashboard port private.");
        foreach (var password in new[] { next.JoinPassword, next.AdminPassword })
            if (password == null || password.Length > 128 || password.Trim() != password || password.Any(char.IsControl)
                || password.Contains(';') || password.Contains('#'))
                throw new EditorError("Use up to 128 characters without control characters, leading or trailing spaces, semicolons or hash signs.");
        if (next.AdminPassword.Length > 0 && next.AdminPassword == next.JoinPassword)
            throw new EditorError("Use different join and in-game admin passwords.");
        return next;
    }
}

public sealed partial class RaceControlWebServer
{
    // A validated revision also binds launch consent to the current event and all network settings.
    // Key it so the revision cannot be used to guess a stored password offline.
    private readonly byte[] _networkKey = RandomNumberGenerator.GetBytes(32);
    private string NetworkRevision(WebEventState host) => Convert.ToHexString(HMACSHA256.HashData(_networkKey,
        JsonSerializer.SerializeToUtf8Bytes(new { host.Revision, host.Preset.Network, host.AutoStart })));

    private bool PrivateControl => !PlayersOnly && (IsLoopback || _options.Certificate != null);

    private object DescribeNetwork(WebEventState host)
    {
        var n = host.Preset.Network;
        return new
        {
            revision = NetworkRevision(host), hosting = n.Hosting.ToString(), n.BindAddress,
            automatic = n.AutomaticBinding != null,
            n.TcpPort, n.UdpPort, n.HttpPort, upnp = n.EnableUpnp,
            hasJoinPassword = n.JoinPassword.Length > 0, hasAdminPassword = n.AdminPassword.Length > 0,
            addresses = NetworkAddressService.GetServerIpv4Addresses(), webPort = _options.Port,
            players = _adminKey == null ? null : DescribePlayers(),
            dedicated = _adminKey != null, host.AutoStart, host.Preset.ServerName,
            missingSteamRuntime = OperatingSystem.IsLinux() && !File.Exists(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".steam", "sdk64", "steamclient.so"))
        };
    }

    private IResult ReadNetwork(HttpContext context)
    {
        if (!PrivateControl || !IsAdminRequest(context)) return Results.StatusCode(403);
        try { return Results.Ok(DescribeNetwork(EventState())); }
        catch (EditorError error) { return Results.Conflict(new { message = error.Message }); }
    }
}
