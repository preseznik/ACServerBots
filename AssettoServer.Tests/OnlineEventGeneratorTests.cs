using System.Drawing;
using AssettoServer.Network.ClientMessages;
using AssettoServer.Server.Fps;
// ReSharper disable InconsistentNaming

namespace AssettoServer.Tests;

// Based on https://github.com/ac-custom-shaders-patch/acc-lua-sdk/blob/ca9530fbb5c81d0c23c4c1ba7a8f198870d2b2a3/tests/test_struct_item.lua
public class OnlineEventGeneratorTests
{
    [Test]
    public void Test_Minimal()
    {
        var testMessage1 = OnlineEventGenerator.ParseClientMessage(typeof(TestMessage1));
        Assert.That(OnlineEventGenerator.GenerateStructure(testMessage1.Key, testMessage1.Fields), Is.EqualTo("int i00;int i01;"));
        
        var testMessage2 = OnlineEventGenerator.ParseClientMessage(typeof(TestMessage2));
        Assert.That(OnlineEventGenerator.GenerateStructure(testMessage2.Key, testMessage2.Fields), Is.EqualTo("double i10;int i11;"));

        var testMessage3 = OnlineEventGenerator.ParseClientMessage(typeof(TestMessage3));
        Assert.That(OnlineEventGenerator.GenerateStructure(testMessage3.Key, testMessage3.Fields), Is.EqualTo("double i23;int i22;uint8_t i21;char i20[20];"));

        var testMessage4 = OnlineEventGenerator.ParseClientMessage(typeof(TestMessage4));
        Assert.That(OnlineEventGenerator.GenerateStructure(testMessage4.Key, testMessage4.Fields), Is.EqualTo("double i23;int i22[4];uint8_t i21;char i20[20];"));
        
        var testMessage5 = OnlineEventGenerator.ParseClientMessage(typeof(TestMessage5));
        Assert.That(OnlineEventGenerator.GenerateStructure(testMessage5.Key, testMessage5.Fields), Is.EqualTo("rgbm i51;float i50;"));
    }

    [Test]
    public void RaceWaitNoticeUsesReliableReadyAndRequiredCounts()
    {
        var definition = OnlineEventGenerator.ParseClientMessage(typeof(RaceWaitNoticePacket));

        Assert.Multiple(() =>
        {
            Assert.That(definition.Key, Is.EqualTo("ASRC_RaceWaitNotice"));
            Assert.That(definition.Udp, Is.False);
            Assert.That(definition.Structure, Does.Contain("uint8_t ready;uint8_t required;"));
        });
    }

    [TestCase(typeof(RaceHostCommandPacket))]
    [TestCase(typeof(RaceHostStatePacket))]
    [TestCase(typeof(RaceTimingPacket))]
    [TestCase(typeof(RaceRosterPacket))]
    public void RaceHostEventsMatchTheEmbeddedCompanion(Type packet)
    {
        var definition = OnlineEventGenerator.ParseClientMessage(packet);
        using var script = new StreamReader(packet.Assembly.GetManifestResourceStream(
            "AssettoServer.Server.Lua.race_control.lua")!);
        var layout = script.ReadToEnd().Split($"ac.StructItem.key('{definition.Key}')")[1].Split('}')[0];
        Assert.That(definition.Udp, Is.False);
        Assert.That(layout.Split("= ac.StructItem.").Length - 1, Is.EqualTo(definition.Fields.Count));
        foreach (var field in definition.Fields)
        {
            var type = field.Type.GetElementType() ?? field.Type;
            string kind = type == typeof(uint) ? "uint32()" : type == typeof(ushort) ? "uint16()"
                : type == typeof(string) ? $"string({field.Array})" : "byte()";
            if (field.Type.IsArray) kind = $"array(ac.StructItem.{kind}, {field.Array})";
            Assert.That(layout, Does.Contain($"{field.Name} = ac.StructItem.{kind}"));
        }
    }

    [Test]
    public void OperatorSelectionAndRosterUseReliableMatchingModelFields()
    {
        foreach (var type in new[] { typeof(FpsLoadoutSelectPacket),
                     typeof(FpsLoadoutResultPacket), typeof(FpsRosterPacket) })
        {
            var definition = OnlineEventGenerator.ParseClientMessage(type);
            Assert.That(definition.Udp, Is.False);
            Assert.That(definition.Structure, Does.Contain("uint8_t operatorModel"));
            Assert.That(definition.Structure, Does.Contain("uint8_t operatorSkin"));
        }
        var catalog = OnlineEventGenerator.ParseClientMessage(typeof(FpsLoadoutCatalogPacket));
        Assert.That(catalog.Structure, Does.Contain("uint32_t allowedOperatorModels"));
        Assert.That(catalog.Structure, Does.Contain("uint8_t defaultOperatorModel"));
        Assert.That(catalog.Structure, Does.Contain("uint32_t allowedOfficerSkins"));
        Assert.That(catalog.Structure, Does.Contain("uint32_t allowedGhostSkins"));
        Assert.That(catalog.Structure, Does.Contain("uint8_t defaultOperatorSkin"));
        Assert.That(new FpsReadyPacket().Protocol, Is.EqualTo(7));
    }

    [Test]
    public void FpsProtocol_ProducesDistinctCspCompatibleMessageDefinitions()
    {
        Type[] packets =
        [
            typeof(FpsInputPacket), typeof(FpsReadyPacket), typeof(FpsEnvironmentRequestPacket),
            typeof(FpsLoadoutSelectPacket), typeof(FpsLoadoutCatalogPacket),
            typeof(FpsLoadoutResultPacket), typeof(FpsLoadoutStatePacket),
            typeof(FpsSnapshotPacket),
            typeof(FpsBoundaryPacket),
            typeof(FpsRosterPacket), typeof(FpsMatchPacket), typeof(FpsKillPacket), typeof(FpsHitPacket),
            typeof(FpsAwardPacket), typeof(FpsPickupPacket), typeof(FpsShotPacket),
            typeof(FpsGrenadeSnapshotPacket), typeof(FpsGrenadeExplodedPacket),
            typeof(FpsClientDiagnosticPacket),
            typeof(FpsAbilitiesPacket), typeof(FpsFieldDevicePacket),
        ];
        var definitions = packets.Select(OnlineEventGenerator.ParseClientMessage).ToArray();
        var snapshotDefinition = definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot");
        int snapshotPayloadBytes = snapshotDefinition.Fields.Sum(field =>
            Math.Abs(field.Size) * (field.Array ?? 1));
        var grenadeDefinition = definitions.Single(definition =>
            definition.Key == "ASRC_FpsGrenadeSnapshot");
        int grenadePayloadBytes = grenadeDefinition.Fields.Sum(field =>
            Math.Abs(field.Size) * (field.Array ?? 1));

        Assert.Multiple(() =>
        {
            Assert.That(definitions.Select(definition => definition.Key), Is.Unique);
            Assert.That(definitions.Select(definition => definition.PacketType), Is.Unique);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsInput").Udp, Is.True);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Udp, Is.True);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsBoundary").Udp,
                Is.False);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsBoundary").Structure,
                Does.Contain("float remainingSeconds"));
            Assert.That(grenadeDefinition.Udp, Is.True);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsKill").Udp, Is.False);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsAward").Udp,
                Is.False);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsAward").Structure,
                Does.Contain("uint32_t totalScore"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsPickup").Udp,
                Is.False);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsPickup").Structure,
                Does.Contain("uint32_t pickupID"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsPickup").Structure,
                Does.Contain("uint8_t droppedByActorID"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsPickup").Structure,
                Does.Contain("uint8_t result"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsPickup").Structure,
                Does.Contain("vec3 position"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsClientDiagnostic").Udp,
                Is.False);
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsClientDiagnostic").Structure,
                Does.Contain("char stage[48]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsClientDiagnostic").Structure,
                Does.Contain("uint8_t remoteActorID"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsClientDiagnostic").Structure,
                Does.Contain("vec3 remoteTarget"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsClientDiagnostic").Structure,
                Does.Contain("vec3 remoteRender"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"uint8_t actorIDs[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(snapshotDefinition.Structure,
                Does.Contain("uint32_t actionStates"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"uint32_t spawnCounts[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"uint8_t ammo[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"uint16_t vitals[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"uint8_t collisionDirections[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Not.Contain("vec2 collisionNormals"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsSnapshot").Structure,
                Does.Contain($"float reloadRemaining[{FpsSnapshotPacket.Capacity}]"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsMatch").Structure,
                Does.Contain("uint16_t maximumHealth"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsMatch").Structure,
                Does.Contain("float startCountdownSeconds"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsShot").Structure,
                Does.Contain("uint8_t impact"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsShot").Structure,
                Does.Contain("uint8_t targetID"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsShot").Structure,
                Does.Contain("uint8_t weaponType"));
            Assert.That(definitions.Single(definition => definition.Key == "ASRC_FpsInput").Structure,
                Does.Contain("uint16_t buttons"));
            Assert.That(grenadeDefinition.Structure,
                Does.Contain($"uint32_t grenadeIDs[{FpsGrenadeSnapshotPacket.Capacity}]"));
            Assert.That(snapshotPayloadBytes, Is.LessThanOrEqualTo(704),
                "CSP silently drops oversized UDP online events before invoking the Lua callback");
            Assert.That(grenadePayloadBytes, Is.LessThanOrEqualTo(512));
        });
    }

    [Test]
    public void FpsWorldRoutesOnlineEventsOverTheirDeclaredTransport()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FpsWorld.UsesUdpTransport<FpsShotPacket>(), Is.True);
            Assert.That(FpsWorld.UsesUdpTransport<FpsSnapshotPacket>(), Is.True);
            Assert.That(FpsWorld.UsesUdpTransport<FpsGrenadeSnapshotPacket>(), Is.True);
            Assert.That(FpsWorld.UsesUdpTransport<FpsAbilitiesPacket>(), Is.True);
            Assert.That(FpsWorld.UsesUdpTransport<FpsFieldDevicePacket>(), Is.False);
            Assert.That(FpsWorld.UsesUdpTransport<FpsBoundaryPacket>(), Is.False);
            Assert.That(FpsWorld.UsesUdpTransport<FpsHitPacket>(), Is.False);
            Assert.That(FpsWorld.UsesUdpTransport<FpsKillPacket>(), Is.False);
            Assert.That(FpsWorld.UsesUdpTransport<FpsAwardPacket>(), Is.False);
            Assert.That(FpsWorld.UsesUdpTransport<FpsPickupPacket>(), Is.False);
        });
    }
}

public class TestMessage1
{
    [OnlineEventField(Name = "i00")]
    public int i00;
    [OnlineEventField(Name = "i01")]
    public int i01;
}

public class TestMessage2
{
    [OnlineEventField(Name = "i10")]
    public double i10;
    [OnlineEventField(Name = "i11")]
    public int i11;
}

public class TestMessage3
{
    [OnlineEventField(Name = "i20", Size = 20)]
    public string i20 = null!;
    [OnlineEventField(Name = "i21")]
    public byte i21;
    [OnlineEventField(Name = "i22")]
    public int i22;
    [OnlineEventField(Name = "i23")]
    public double i23;
}

public class TestMessage4
{
    [OnlineEventField(Name = "i20", Size = 20)]
    public string i20 = null!;
    [OnlineEventField(Name = "i21")]
    public byte i21;
    [OnlineEventField(Name = "i22", Size = 4)]
    public int[] i22 = null!;
    [OnlineEventField(Name = "i23")]
    public double i23;
}

public class TestMessage5
{
    [OnlineEventField(Name = "i50")]
    public float i50;
    [OnlineEventField(Name = "i51")]
    public Color i51;
}
