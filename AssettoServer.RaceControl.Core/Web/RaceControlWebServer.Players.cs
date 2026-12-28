using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using AssettoServer.RaceControl.Core.Models;
using Microsoft.AspNetCore.Http;
using QRCoder;

namespace AssettoServer.RaceControl.Core.Web;

internal sealed record PlayerWebsite(bool Enabled, string Origin, string BindAddress, int Port, bool Proxy)
{
    internal static readonly PlayerWebsite Off = new(false, "", "127.0.0.1", 8773, true);

    internal void CheckPorts(int dashboard, NetworkOptions game)
    {
        if (Port is < 1 or > 65535 || Port == dashboard || Port == game.TcpPort
            || Port == game.UdpPort || Port == game.HttpPort)
            throw new EditorError("Use a separate player port from 1 to 65535, different from the game and private Web ports.");
    }

    internal Uri PublicOrigin()
    {
        if (!Uri.TryCreate(Origin, UriKind.Absolute, out var url) || url.Scheme != "https"
            || url.HostNameType != UriHostNameType.Dns || !url.Host.Contains('.') || url.IsLoopback
            || url.Port == 0 || url.Host.EndsWith('.') || !url.Host.All(char.IsAscii)
            || url.PathAndQuery != "/" || url.Fragment.Length != 0 || url.UserInfo.Length != 0
            || Origin.Contains('\\') || Origin.Contains('@') || Origin.Any(char.IsWhiteSpace))
            throw new EditorError("Enter the HTTPS website address with a DNS hostname and optional port, without a path.");
        if (Proxy && BindAddress != "127.0.0.1")
            throw new EditorError("The HTTPS proxy must connect to 127.0.0.1.");
        return url;
    }
}

public sealed partial class RaceControlWebServer
{
    // One independent Kestrel application. Never attach the private dashboard's key or session store.
    private RaceControlWebServer? _players;
    private PlayerWebsite _website = PlayerWebsite.Off;
    private string? _playerError;
    private string PlayerSettingsPath => Path.Combine(_paths.DataRoot, "player-website.json");
    private FixedWindowRateLimiter? _playerRequests;

    private bool AllowPlayerRequest(HttpRequest request)
    {
        if (request.Path.Value is not ("/auth/steam/login" or CallbackPath or "/api/v1/registration")) return true;
        using var lease = _playerRequests!.AttemptAcquire();
        return lease.IsAcquired;
    }

    private object DescribePlayers()
    {
        var settings = _website;
        var link = settings.Enabled ? settings.Origin + "/#players" : null;
        return new
        {
            settings, error = _playerError, link,
            qr = link == null ? null : Convert.ToBase64String(PngByteQRCodeHelper.GetQRCode(link, QRCodeGenerator.ECCLevel.M, 5))
        };
    }

    private async Task RestorePlayersAsync()
    {
        if (!File.Exists(PlayerSettingsPath)) return;
        try
        {
            var settings = JsonSerializer.Deserialize<PlayerWebsite>(File.ReadAllText(PlayerSettingsPath));
            if (settings is { Enabled: true }) await ConfigurePlayersAsync(settings, EventState(), restoring: true);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or EditorError)
        {
            _playerError = "Public website could not start. " + error.Message;
            _log?.Invoke(_playerError);
        }
    }

    private async Task ConfigurePlayersAsync(PlayerWebsite settings, WebEventState host, bool restoring = false)
    {
        if (!settings.Enabled)
        {
            File.Delete(PlayerSettingsPath);
            await StopPlayersAsync();
            _playerError = null;
            return;
        }
        if (_players != null) throw new EditorError("Disable the player website before changing its settings.");
        settings.CheckPorts(_options.Port, host.Preset.Network);
        var origin = settings.PublicOrigin();
        if (origin.Port == _options.Port) throw new EditorError("Keep the private dashboard port out of the public URL.");
        settings = settings with { Origin = origin.GetLeftPart(UriPartial.Authority) };
        X509Certificate2? cert = null;
        if (!settings.Proxy)
        {
            try
            {
                cert = X509CertificateLoader.LoadPkcs12FromFile(_options.PlayerCertificatePath
                    ?? Path.Combine(_paths.DataRoot, "players.pfx"), "");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
            {
                throw new EditorError("Install a readable passwordless players.pfx in the host state folder or set ASRC_PLAYER_CERTIFICATE.");
            }
        }
        var options = new RaceControlWebServerOptions(true, settings.BindAddress, settings.Port)
            { PlayerOrigin = origin, Certificate = cert };
        RaceControlWebServer? listener = null;
        try
        {
            if (!options.TryValidate(out var message)) throw new EditorError(message);
            listener = new RaceControlWebServer(options, _paths, _control, _log, _registrations);
            await listener.StartAsync(_shutdown.Token);
            if (!restoring)
            {
                File.WriteAllText(PlayerSettingsPath + ".tmp", JsonSerializer.Serialize(settings));
                File.Move(PlayerSettingsPath + ".tmp", PlayerSettingsPath, true);
            }
            _players = listener;
            _website = settings;
            _playerError = null;
        }
        catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            throw new EditorError("Could not start the player website. Check the local address, port and state folder permissions.");
        }
        finally
        {
            if (_players == null)
            {
                if (listener != null) await listener.DisposeAsync();
                cert?.Dispose();
            }
        }
    }

    private async Task StopPlayersAsync()
    {
        if (_players == null) return;
        await _players.DisposeAsync();
        _players._options.Certificate?.Dispose();
        _players = null;
        _website = PlayerWebsite.Off;
    }
}
