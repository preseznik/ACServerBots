using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Validation;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class InternetHostingTests
{
    [TestCase(HostingMode.Lan, true, "0", "false", "false")]
    [TestCase(HostingMode.Unlisted, false, "0", "true", "false")]
    [TestCase(HostingMode.Unlisted, true, "0", "true", "true")]
    [TestCase(HostingMode.Public, false, "1", "true", "false")]
    [TestCase(HostingMode.Public, true, "1", "true", "true")]
    public void RegistrationAuthenticationAndMappingAreIndependent(HostingMode mode, bool upnp,
        string lobby, string auth, string mapping)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset(4);
        preset.Network.Hosting = mode;
        preset.Network.EnableUpnp = upnp;
        preset.Grid[0].Mode = SlotMode.Fixed;
        preset.Grid[1].Mode = SlotMode.Fixed;
        preset.Grid[1].DriverSteamIds.Add("76561198000000001");
        preset.Grid[2].Mode = SlotMode.Spectator;

        var result = new ServerConfigurationRenderer().Render(preset, factory.Scan());
        Assert.That(result.ServerConfiguration.Get("SERVER", "REGISTER_TO_LOBBY"), Is.EqualTo(lobby));
        Assert.That(result.ServerConfiguration.Get("SERVER", "MAX_CLIENTS"), Is.EqualTo("4"));
        Assert.That(result.ExtraConfiguration, Does.Contain("UseSteamAuth: " + auth));
        Assert.That(result.ExtraConfiguration, Does.Contain("EnableUPnP: " + mapping));
        if (mode == HostingMode.Lan)
            Assert.That(result.ExtraConfiguration, Does.Not.Contain("RaceControlInternet: true"));
        else
        {
            Assert.That(result.ExtraConfiguration, Does.Contain("RaceControlInternet: true"));
            Assert.That(result.ExtraConfiguration, Does.Contain("3-car grid · 2 driver slots · 1 fixed AI · 1 Auto"));
        }
    }

    [Test]
    public void StagingFreezesConsentAndPrivateCopiesDoNotAlterSavedOptions()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        var store = new PresetStore(new RaceControlPaths(factory.DataRoot));
        string legacy = Path.Combine(factory.Root, "old.json");
        File.WriteAllText(legacy, """{"Network":{"LanOnly":false}}""");
        Assert.That(store.Load(legacy).Network.Hosting, Is.EqualTo(HostingMode.Lan));
        preset.Network.Hosting = HostingMode.Public;
        preset.Network.EnableUpnp = true;
        var saved = store.Load(store.Save(preset));
        var staging = saved.ForStaging();
        var local = saved.ForStaging(forceLan: true);
        saved.Network.Hosting = HostingMode.Unlisted;
        Assert.That(staging.Network.Hosting, Is.EqualTo(HostingMode.Public));
        Assert.That(staging.Network.EnableUpnp, Is.True);
        Assert.That(local.Network.Hosting, Is.EqualTo(HostingMode.Lan));
        Assert.That(local.Network.EnableUpnp, Is.False);
        saved.Mode = EventMode.Fps;
        Assert.That(saved.ForStaging().Network.IsInternet, Is.False);
        Assert.That(ReleaseDefaults.SanitizePreset(preset).Network.IsInternet, Is.False);
    }

    [Test]
    public void CmTransferCannotPublishAnInternetPreset()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Network.Hosting = HostingMode.Public;
        var cm = new CmPresetService();
        var root = cm.ExportNew(preset, factory.Scan(), new ServerConfigurationRenderer());
        var path = Path.Combine(root, "server_cfg.ini");
        string server = File.ReadAllText(path);
        Assert.That(server, Does.Contain("REGISTER_TO_LOBBY=0"));
        File.WriteAllText(path, server.Replace("REGISTER_TO_LOBBY=0", "REGISTER_TO_LOBBY=1"));
        var imported = cm.Import(cm.List(factory.AcRoot).Single(), factory.AcRoot, factory.PayloadRoot);
        Assert.That(imported.Network.Hosting, Is.EqualTo(HostingMode.Lan));
    }

    [TestCase(HostingMode.Public)]
    [TestCase(HostingMode.Unlisted)]
    public void InternetValidationRequiresAnInterfaceDistinctPasswordsAndDriverSlots(HostingMode mode)
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var preset = factory.CreatePreset();
        preset.Network.Hosting = mode;
        var catalog = factory.Scan();
        bool Valid() => new RaceControlValidator().Validate(preset, catalog).IsValid;
        Assert.That(Valid(), Is.True);
        preset.Network.JoinPassword = preset.Network.AdminPassword = "secret";
        Assert.That(Valid(), Is.False);
        preset.Network.JoinPassword = "";
        foreach (var address in new[] { "127.0.0.1", "100.72.0.42", "0.0.0.0" })
        {
            preset.Network.BindAddress = address;
            Assert.That(Valid(), Is.False, address);
        }
        preset.Network.BindAddress = "192.168.0.55";
        preset.Network.UdpPort = 0;
        Assert.That(Valid(), Is.False);
        preset.Network.UdpPort = 9600;
        foreach (var slot in preset.Grid) slot.Mode = SlotMode.Fixed;
        Assert.That(Valid(), Is.False);
        preset.Grid[0].Mode = SlotMode.None;
        Assert.That(Valid(), Is.True);
    }

    [Test]
    public void PublicInvitesNeverFallBackToLocalOrIncludePasswords()
    {
        var host = ServerHosting.From(new NetworkOptions
            { Hosting = HostingMode.Unlisted, HttpPort = 8123, JoinPassword = "secret", AdminPassword = "admin" });
        Assert.That(host.ToString(), Does.Not.Contain("secret").And.Not.Contain("admin"));
        foreach (var ip in new[] { null, "127.0.0.1", "192.168.1.1", "100.70.1.1", "0.0.0.0", "169.254.0.1", "::1", "bad" })
            Assert.That(host.Invite(ip), Is.Null);
        Assert.That(host.Invite("203.0.113.42")!.ContentManagerLink, Is.EqualTo("acmanager://race/online/join?ip=203.0.113.42&httpPort=8123"));
        Assert.That((host with { Mode = HostingMode.Lan }).Invite("203.0.113.42"), Is.Null);
    }
}
