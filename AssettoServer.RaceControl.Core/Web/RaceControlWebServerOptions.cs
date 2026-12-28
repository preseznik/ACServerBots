using System.Net;
using System.Security.Cryptography.X509Certificates;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Validation;

namespace AssettoServer.RaceControl.Core.Web;

/// <param name="AdminSteamIds">
/// Verified SteamID64s allowed to administer the event over loopback or a private VPN.
/// </param>
public sealed record RaceControlWebServerOptions(bool Enabled, string BindAddress, int Port,
    IReadOnlyCollection<string>? AdminSteamIds = null)
{
    public X509Certificate2? Certificate { get; init; }
    internal Uri? PlayerOrigin { get; init; }
    public string? PlayerCertificatePath { get; init; }
    public string ListenerUrl => $"{(Certificate == null ? "http" : "https")}://{BindAddress}:{Port}";
    public string BrowserUrl => PlayerOrigin?.AbsoluteUri ?? ListenerUrl + "/";

    public IReadOnlyCollection<string> Admins { get; } = (AdminSteamIds ?? [])
        .Where(SteamIds.IsValid).Distinct(StringComparer.Ordinal).ToArray();

    public bool TryValidate(out string error)
    {
        if (!Enabled)
        {
            error = string.Empty;
            return true;
        }

        // Loopback, LAN or a VPN overlay such as Tailscale: never the 0.0.0.0 wildcard or a public address.
        // The listener also serves spectators. Administrative access requires a separate sign-in.
        if (!IPAddress.TryParse(BindAddress, out var address)
            || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || address.ToString() != BindAddress
            || !RaceControlValidator.TryHostAddress(BindAddress, out _, out _))
        {
            error = "Web GUI address must be loopback, a private LAN address or a VPN (100.64.0.0/10) address.";
            return false;
        }

        if (PlayerOrigin != null && Certificate == null && !IPAddress.IsLoopback(address))
        {
            error = "A player listener without its own TLS certificate must use loopback behind an HTTPS proxy.";
            return false;
        }
        if (Certificate != null && (!Certificate.HasPrivateKey || !Certificate.MatchesHostname(PlayerOrigin?.Host ?? BindAddress, allowCommonName: false)
            || DateTime.Now < Certificate.NotBefore || DateTime.Now > Certificate.NotAfter))
        {
            error = PlayerOrigin == null
                ? "Web GUI requires a valid TLS certificate with a private key and the bind IP in its subject alternative names."
                : "Use a current player TLS certificate with a private key and the public hostname in its subject alternative names.";
            return false;
        }

        if (Port is < 1 or > 65535)
        {
            error = "Web GUI port must be between 1 and 65535.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
