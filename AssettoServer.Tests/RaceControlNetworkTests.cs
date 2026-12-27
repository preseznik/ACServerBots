using System.Net;
using System.Runtime.CompilerServices;
using AssettoServer.Network.Udp;
using AssettoServer.Server;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Configuration.Kunos;
using AssettoServer.Server.Runtime;
using NUnit.Framework;

namespace AssettoServer.Tests;

public sealed class RaceControlNetworkTests
{
    [TestCase("192.168.1.138", 24, "192.168.1.255")]
    [TestCase("10.4.6.10", 23, "10.4.7.255")]
    [TestCase("172.16.0.5", 26, "172.16.0.63")]
    [TestCase("127.0.0.1", 8, null)]
    [TestCase("0.0.0.0", 0, null)]
    [TestCase("203.0.113.1", 24, null)]
    [TestCase("192.168.1.138", 31, null)]
    [TestCase("192.168.1.138", 32, null)]
    public void DiscoveryTargetsOnlyTheSelectedLan(string bind, int prefix, string? expected)
    {
        Assert.That(LanDiscovery.Broadcast(IPAddress.Parse(bind), prefix)?.ToString(), Is.EqualTo(expected));
    }

    [Test]
    public void DiscoveryAcceptsOnlyLocalLobbyProbes()
    {
        var broadcast = IPAddress.Parse("192.168.1.255");
        var client = IPAddress.Parse("192.168.1.173");
        Assert.That(LanDiscovery.IsProbe([200, 0, 0, 0], client, broadcast, 24), Is.True);
        Assert.That(LanDiscovery.IsProbe([200], client, broadcast, 24), Is.True);
        Assert.That(LanDiscovery.IsProbe([200], IPAddress.Parse("192.168.2.173"), broadcast, 24), Is.False);
        Assert.That(LanDiscovery.IsProbe([200, 1, 0, 0], client, broadcast, 24), Is.False);
        Assert.That(LanDiscovery.IsProbe([201], client, broadcast, 24), Is.False);
    }

    private static ACExtraConfiguration Internet(bool steam = true, bool? upnp = false) => new()
    {
        RaceControlInternet = true, UseSteamAuth = steam, EnableUPnP = upnp, NetworkBindAddress = "192.168.10.2"
    };

    [Test]
    public void InternetRequiresAuthenticatedDriversAndExplicitMappingChoice()
    {
        var mode = new RaceControlNetwork();
        var server = new ServerConfiguration { RegisterToLobby = true };
        Assert.Throws<InvalidOperationException>(() => mode.Configure(server, Internet(steam: false)));
        Assert.Throws<InvalidOperationException>(() => mode.Configure(server, Internet(upnp: null)));
        Assert.Throws<InvalidOperationException>(() => mode.Configure(server, new ACExtraConfiguration()));
        server.Password = server.AdminPassword = "shared";
        Assert.Throws<InvalidOperationException>(() => mode.Configure(server, Internet()));
    }

    [TestCase(true, true, "Registering", "Requesting")]
    [TestCase(false, false, "Unlisted", "Manual")]
    public void ReporterStartsPendingAndOnlyGameDetailsArePublic(bool listed, bool upnp, string lobby, string mapping)
    {
        var mode = new RaceControlNetwork();
        mode.Configure(new ServerConfiguration { RegisterToLobby = listed }, Internet(upnp: upnp));
        Assert.That(mode.Lobby, Is.EqualTo(lobby));
        Assert.That(mode.Mapping, Is.EqualTo(mapping));
        Assert.That(mode.Steam, Is.EqualTo("Connecting"));
        var outside = IPAddress.Parse("203.0.113.20");
        foreach (var route in new[] { "/metrics", "/api/configuration", "/content/track", "/static/config" })
            Assert.That(mode.AllowHttp(outside, route), Is.False);
        Assert.That(mode.ExternalHttp, Is.False);
        foreach (var route in new[] { "/info", "/JSON|123", "/api/details", "/api/scripts/0" })
            Assert.That(mode.AllowHttp(outside, route), Is.True);
        Assert.That(mode.ExternalHttp, Is.True);
        Assert.That(mode.AllowHttp(IPAddress.Loopback, "/api/configuration"), Is.True);
    }

    [TestCase("127.0.0.1", true)]
    [TestCase("10.0.1.3", true)]
    [TestCase("172.31.0.2", true)]
    [TestCase("172.32.0.2", false)]
    [TestCase("192.168.1.4", true)]
    [TestCase("100.64.1.1", true)]
    [TestCase("100.128.1.1", false)]
    [TestCase("203.0.113.20", false)]
    public void PrivateServerFiltersGameAndDiscoveryTrafficConsistently(string ip, bool allowed)
    {
        var mode = new RaceControlNetwork();
        mode.Configure(new ServerConfiguration(), new ACExtraConfiguration());
        var address = IPAddress.Parse(ip);
        Assert.That(mode.LanOnly, Is.True);
        Assert.That(mode.AllowHttp(address, "/INFO"), Is.EqualTo(allowed));
        Assert.That(RaceControlNetwork.Local(address), Is.EqualTo(allowed));
        Assert.That(PrivateNetworkAddress.IsLanOrVpn(new IPEndPoint(address, 9600).Serialize()), Is.EqualTo(allowed));
    }

    [Test]
    public void CapacityCountsAutoAndHumanDriversOnly()
    {
        // Capacity depends only on the two slot flags, so no running physics world is needed.
        static EntryCar Slot(AiMode mode, bool spectator = false)
        {
            var car = (EntryCar)RuntimeHelpers.GetUninitializedObject(typeof(EntryCar));
            car.IsSpectator = spectator;
            car.AiMode = mode;
            return car;
        }
        EntryCar[] grid = [Slot(AiMode.Auto), Slot(AiMode.Fixed), Slot(AiMode.None), Slot(AiMode.None, true)];
        Assert.That(EntryCarManager.DriverCapacity(grid, 0), Is.EqualTo(2));
        Assert.That(EntryCarManager.DriverCapacity(grid, 1), Is.EqualTo(1));
    }
}
