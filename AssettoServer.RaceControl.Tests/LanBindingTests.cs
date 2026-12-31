using System.Text.Json;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class LanBindingTests
{
    private const string Original = "192.168.1.138";
    private readonly LanBinding _nic = new("eth0", "001122334455", 24);

    [Test]
    public void FollowsOnlyOneMatchingLeaseAndPrefersConfiguredAddress()
    {
        LanBinding.Lease changed = new(_nic, "192.168.1.137");
        Assert.That(_nic.Resolve(Original, []), Is.Null);
        Assert.That(_nic.Resolve(Original, [changed]), Is.EqualTo(changed.Address));
        Assert.That(_nic.Resolve(Original, [changed, new(_nic, Original)]), Is.EqualTo(Original));
        Assert.That(_nic.Resolve(Original, [changed, new(_nic, "192.168.1.139")]), Is.Null);
        Assert.That(_nic.Resolve(Original, [changed with { Adapter = _nic with { AdapterId = "eth1" } }]), Is.Null);
        Assert.That(_nic.Resolve(Original, [changed with { Adapter = _nic with { Mac = "001122334456" } }]), Is.Null);
        Assert.That(_nic.Resolve(Original, [changed with { Adapter = _nic with { PrefixLength = 16 } }]), Is.Null);
    }

    [TestCase("192.168.2.1")]
    [TestCase("203.0.113.1")]
    [TestCase("100.64.1.1")]
    [TestCase("127.0.0.1")]
    [TestCase("0.0.0.0")]
    public void RejectsOtherNetworks(string address) =>
        Assert.That(_nic.Resolve(Original, [new(_nic, address)]), Is.Null);

    [Test]
    public void ExistingHostsStayFixedAndLocalhostCannotBeMadeAutomatic()
    {
        var old = JsonSerializer.Deserialize<NetworkOptions>("""{"BindAddress":"127.0.0.1"}""")!;
        Assert.That(old.AutomaticBinding, Is.Null);
        var edit = new WebNetwork("", "Lan", old.BindAddress, 9600, 9600, 8081, false, false, null, null);
        Assert.That(edit.Apply(old, 8772).AutomaticBinding, Is.Null);
        Assert.Throws<EditorError>(() => (edit with { Automatic = true }).Apply(old, 8772));
    }

    [Test]
    public void ReopeningOrEditingOtherSettingsDoesNotRepinAnUnavailableAdapter()
    {
        var host = new RaceControlPreset { Network = new() { BindAddress = Original, AutomaticBinding = _nic } };
        var edit = new WebNetwork("", "Lan", Original, 9601, 9601, 8081, false, false, null, null, true);
        var saved = edit.Apply(host.ForStaging().Network, 8772);
        Assert.That(saved.AutomaticBinding, Is.EqualTo(_nic));
        Assert.That(saved.BindAddress, Is.EqualTo(Original));
    }
}
