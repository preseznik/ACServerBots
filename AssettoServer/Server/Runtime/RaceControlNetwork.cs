using System;
using System.Net;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Configuration.Kunos;

namespace AssettoServer.Server.Runtime;

// Owned by one server process. Only the local Race Control bridge publishes these observations.
public sealed class RaceControlNetwork
{
    internal bool LanOnly { get; private set; }
    internal bool Internet { get; private set; }
    internal volatile string Steam = "Connecting";
    internal volatile string Lobby = "Unlisted";
    internal volatile string Mapping = "Manual";
    internal volatile string PublicAddress = "";
    internal volatile bool ExternalTcp, ExternalUdp, ExternalHttp;

    internal void Configure(ServerConfiguration server, ACExtraConfiguration extra)
    {
        Internet = extra.RaceControlInternet;
        LanOnly = !Internet;
        if (LanOnly)
        {
            if (server.RegisterToLobby || extra.EnableUPnP == true)
                throw new InvalidOperationException("LAN hosting cannot publish a server or open router ports.");
            return;
        }

        if (extra.Fps.Enabled || !extra.UseSteamAuth || !extra.EnableUPnP.HasValue
            || !PrivateNetworkAddress.IsPrivateIpv4(extra.NetworkBindAddress)
            || IPAddress.IsLoopback(IPAddress.Parse(extra.NetworkBindAddress)))
            throw new InvalidOperationException("Internet races require a LAN interface, Steam authentication and an explicit UPnP choice.");
        if (!string.IsNullOrWhiteSpace(server.AdminPassword) && server.AdminPassword.Trim() == server.Password?.Trim())
            throw new InvalidOperationException("Use different admin and join passwords for internet hosting.");
        if (server.TcpPort == 0 || server.UdpPort == 0 || server.HttpPort == 0 || server.HttpPort == server.TcpPort)
            throw new InvalidOperationException("Choose valid game ports and a separate HTTP port.");
        if (server.RegisterToLobby) Lobby = "Registering";
        if (extra.EnableUPnP == true) Mapping = "Requesting";
    }

    internal static bool Local(IPAddress? address) => address != null
        && PrivateNetworkAddress.IsLanOrVpnIpv4(address.ToString());

    internal bool AllowHttp(IPAddress? address, string path)
    {
        if ((!Internet && !LanOnly) || Local(address)) return true;
        if (LanOnly || address == null) return false;
        // The game port needs CM discovery and CSP scripts. Keep admin APIs and metrics private.
        bool allowed = path.Equals("/INFO", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/JSON", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/details", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/scripts/", StringComparison.OrdinalIgnoreCase);
        if (allowed) ExternalHttp = true;
        return allowed;
    }
}
