using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

[TestFixture]
public sealed class WebNetworkTests
{
    private static readonly WebNetwork Lan = new("", "Lan", "127.0.0.1", 9600, 9600, 8081, false, false, null, null);

    [TestCase("http://race.example.test")]
    [TestCase("https://127.0.0.1")]
    [TestCase("https://user@race.example.test")]
    [TestCase("https://race.example.test/admin")]
    [TestCase("https://race.example.test/?test")]
    [TestCase("https://race.example.test/#players")]
    public void PlayerWebsiteRequiresAnHttpsOrigin(string origin)
    {
        var website = PlayerWebsite.Off with { Enabled = true, Origin = origin };
        Assert.Throws<EditorError>(() => website.PublicOrigin());
    }

    [Test]
    public void PlayerWebsiteKeepsProxyPrivateAndRequiresSeparatePorts()
    {
        var website = PlayerWebsite.Off with { Enabled = true, Origin = "https://race.example.test" };
        Assert.That(website.PublicOrigin().Host, Is.EqualTo("race.example.test"));
        Assert.Throws<EditorError>(() => (website with { BindAddress = "192.168.1.5" }).PublicOrigin());
        var game = new NetworkOptions { TcpPort = 9600, UdpPort = 9601, HttpPort = 8081 };
        foreach (int port in new[] { 0, 9600, 9601, 8081, 8772, 65536 })
            Assert.Throws<EditorError>(() => (website with { Port = port }).CheckPorts(8772, game));
        var options = new RaceControlWebServerOptions(true, "192.168.1.5", 8773) { PlayerOrigin = website.PublicOrigin() };
        Assert.That(options.TryValidate(out _), Is.False);
        using var wrongCertificate = RaceControlWebServerTests.LoopbackCertificate("other.example.test");
        Assert.That((options with { Certificate = wrongCertificate }).TryValidate(out _), Is.False);
    }

    [Test]
    public void NullKeepsPasswordsAndEmptyClearsThemWithoutMutatingTheHost()
    {
        var current = new NetworkOptions { JoinPassword = "join", AdminPassword = "admin" };
        var changed = (Lan with { AdminPassword = "" }).Apply(current, 8772);
        Assert.That(changed.JoinPassword, Is.EqualTo("join"));
        Assert.That(changed.AdminPassword, Is.Empty);
        Assert.That(current.AdminPassword, Is.EqualTo("admin"));
        Assert.That((Lan with { JoinPassword = "other" }).Apply(current, 8772).AdminPassword, Is.EqualTo("admin"));
    }

    [Test]
    public void RefuseUnsafeBindingsPortsModesAndPasswordInjection()
    {
        foreach (var invalid in new[]
        {
            Lan with { BindAddress = "0.0.0.0" }, Lan with { Hosting = "2" }, Lan with { Upnp = true },
            Lan with { AutoStart = true }, Lan with { TcpPort = 0 }, Lan with { UdpPort = 0 },
            Lan with { HttpPort = 9600 }, Lan with { TcpPort = 8772 }, Lan with { HttpPort = 8772 },
            Lan with { UdpPort = 8772 }, Lan with { JoinPassword = "test\nADMIN_PASSWORD=x" },
            Lan with { JoinPassword = "same", AdminPassword = "same" }
        }) Assert.Throws<EditorError>(() => invalid.Apply(new(), 8772));
    }

    [TestCase(HostingMode.Public)]
    [TestCase(HostingMode.Unlisted)]
    public void InternetHostRemainsEditableAndDedicatedDraftDoesNotInheritSecrets(HostingMode mode)
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        var paths = new RaceControlPaths(files.DataRoot);
        var editor = new WebEventEditor(paths);
        var preset = files.CreatePreset();
        preset.Network = new() { Hosting = mode, BindAddress = "192.168.1.90", JoinPassword = "private", EnableUpnp = true };
        var host = new WebEventState(preset, files.Scan(), true, true);
        Assert.That(WebEventEditor.Supported(preset), Is.True);
        var id = editor.Save(host, new(null, host.Revision, true, WebRace.From(preset)), _ => []);
        var store = new PresetStore(paths);
        var saved = store.Load(store.List().Single().Path);
        Assert.That(saved.Network, Is.EqualTo(new NetworkOptions()));
        var active = editor.ForActivation(host, new(id, WebEventEditor.Revision(saved), host.Revision), _ => []);
        Assert.That(active.Network, Is.EqualTo(preset.Network));
    }

    [Test]
    public void AppliedEventSurvivesRestartButCannotOverrideDifferentBootstrapOrContent()
    {
        using var files = new TestContentFactory();
        files.CreateInstallation();
        Directory.CreateDirectory(files.DataRoot);
        var initial = files.CreatePreset();
        var selected = files.CreatePreset();
        selected.Network.Hosting = HostingMode.Unlisted;
        var store = new ActiveEventStore(files.DataRoot, "original", files.AcRoot);
        store.Save(selected, true);
        var expected = selected.Name;
        selected.Name = "unsaved draft";
        initial.ServerPayloadPath = "upgraded server";
        var (restored, start) = store.Restore(initial);
        Assert.That(start, Is.True);
        Assert.That(restored.Name, Is.EqualTo(expected));
        Assert.That(restored.Id, Is.EqualTo(selected.Id));
        Assert.That(restored.ServerPayloadPath, Is.EqualTo(initial.ServerPayloadPath));
        Assert.That(new ActiveEventStore(files.DataRoot, "other", files.AcRoot).Restore(initial), Is.EqualTo((initial, false)));
        Assert.That(new ActiveEventStore(files.DataRoot, "original", "other").Restore(initial), Is.EqualTo((initial, false)));
        selected.Network.Hosting = HostingMode.Lan;
        store.Save(selected, true);
        Assert.That(store.Restore(initial).AutoStart, Is.False);
    }
}
