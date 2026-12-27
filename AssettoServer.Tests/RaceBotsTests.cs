using System.Numerics;
using AssettoServer.Server;
using AssettoServer.Server.Ai;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Server.Ai.Splines;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Runtime;
using AssettoServer.Shared.Model;

namespace AssettoServer.Tests;

[TestFixture]
public class RaceBotsTests
{
    [TestCase(0f, 130f)]
    [TestCase(0.75f, 182.5f)]
    [TestCase(0.9f, 193f)]
    [TestCase(1f, 200f)]
    public void FullSpeedOnStraightsOnlyRemovesTheSkillCeiling(float skill, float expectedKph)
    {
        const float carLimit = 200 / 3.6f;
        var defaults = new RaceAiParams();
        Assert.That(defaults.FullSpeedOnStraights, Is.False);
        Assert.That(RaceBotMath.StraightSpeedLimit(carLimit, skill, defaults.FullSpeedOnStraights) * 3.6f,
            Is.EqualTo(expectedKph).Within(0.001f));
        Assert.That(RaceBotMath.StraightSpeedLimit(carLimit, skill, true), Is.EqualTo(carLimit));
    }

    [TestCase(27.4f, 26.4f, 4.8f, 4.44f, true)]
    [TestCase(25.3f, 25.5f, 4.6f, 4.30f, true)]
    [TestCase(25.5f, 25.5f, 4.6f, 4.30f, true)]
    [TestCase(25.3f, 25.5f, 16f, 3.80f, false)]
    [TestCase(27.4f, 26.4f, 4.8f, 4.46f, false)]
    [TestCase(10f, 8f, 4.8f, 3.90f, false)]
    public void AllowForAnAbortedPassWhenSpeedsCrossUnderBraking(
        float speed, float otherSpeed, float gap, float side, bool reachable)
    {
        Assert.That(AiState.WithinMergeReach(speed, otherSpeed, gap, side), Is.EqualTo(reachable));
        Assert.That(AiState.WithinMergeReach(speed, otherSpeed, gap, -side), Is.EqualTo(reachable));
    }

    [TestCase(77.3f, 175.7f, 31.9f, 30f, 5f, true)]
    [TestCase(78.7f, 110.7f, 46.5f, 44f, 4f, true)]
    [TestCase(78.7f, 110.7f, 46.5f, 44f, -1f, false)] // Clear road ahead of the leader
    [TestCase(78.7f, 110.7f, 46.5f, 46.5f, 4f, false)] // No braking
    [TestCase(78.7f, 110.7f, 53.7f, 51.5f, 4f, false)] // Normal closing speed
    [TestCase(78.7f, 181f, 31.9f, 30f, 5f, false)] // Beyond the planning horizon
    [TestCase(40f, 110.7f, 16f, 15f, 4f, false)] // Plenty of braking room
    public void ABrakingQueueCanNeedMoreThanTheNormalObstacleRange(
        float speed, float distance, float lead, float target, float gap, bool expected)
    {
        Assert.That(RaceBotMath.ShouldTrackBrakingQueue(speed, distance, lead, target, gap, 17.85f),
            Is.EqualTo(expected));
    }

    [Test]
    public void BrakingQueueLeavesRoomBeforeNormalFollowingRange()
    {
        const float speed = 50, clearance = 40, lead = 35, deceleration = 8.5f;
        Assert.That(RaceBotMath.FollowingDecisionDistance(speed, lead, 1), Is.LessThan(clearance));
        float limit = RaceBotMath.BrakingQueueSpeedLimit(speed, clearance, lead, 30, 20, deceleration);
        Assert.That(limit, Is.InRange(lead, speed));
        // At 50 m/s the car covers 5 m in one decision, plus 3 m of emergency clearance.
        Assert.That(RaceBotMath.CornerBrakingDistance(limit, lead, deceleration), Is.EqualTo(32).Within(0.001f));
    }

    [TestCase(50, 35, 30, -1)]  // No bot ahead of the leader
    [TestCase(50, 35, 30, 35)]  // A full second ahead
    [TestCase(50, 35, 35, 10)]  // Constant speed
    [TestCase(35, 35, 30, 10)]  // Not closing
    [TestCase(50, 5, 0, 2)]     // Slow traffic has separate controls
    public void BrakingQueueLeavesOtherApproachesAlone(float speed, float lead, float target, float gap)
    {
        Assert.That(RaceBotMath.BrakingQueueSpeedLimit(speed, 40, lead, target, gap, 8.5f),
            Is.EqualTo(float.PositiveInfinity));
    }

    [TestCase(0f, 0.4f, 0, true)]
    [TestCase(0.11f, 0.3f, 0, true)]
    [TestCase(0.16f, 2f, 0, true)]
    [TestCase(0.13f, 0.3f, 0, false)]
    [TestCase(0.16f, 0.4f, 0, false)]
    [TestCase(0.125f, 0.4f, 0, false, true)]
    [TestCase(0f, 0.4f, 1, false)]
    [TestCase(0f, 0.4f, -1, false)]
    public void PassingLaneChecksBetweenGroundedEndpoints(float ridge, float ramp, int wallFacing,
        bool allowed, bool rounded = false)
    {
        // The road rises 20 cm across the lane, with an optional ridge halfway across.
        // The rounded crest has a shallow top but a steep face 2 cm below it.
        float Height(float x) => x == 2 ? ridge : rounded && Math.Abs(2 - x) < 0.2f ? 0.11f : 0;
        Vector3 Road(float x, float z) => new(x, 0.05f * x + Height(x), z);
        var road = new List<Kn5Triangle>();
        float[] cuts = rounded ? [-1, 2 - ramp, 1.85f, 2, 2.15f, 2 + ramp, 5] : [-1, 2 - ramp, 2, 2 + ramp, 5];
        for (int i = 1; i < cuts.Length; i++)
        {
            float left = cuts[i - 1], right = cuts[i];
            road.Add(new Kn5Triangle(Road(left, -2), Road(left, 2), Road(right, -2)));
            road.Add(new Kn5Triangle(Road(left, 2), Road(right, 2), Road(right, -2)));
        }
        var wall = new Kn5Triangle(new Vector3(3, 0, -wallFacing), new Vector3(3, 0, wallFacing),
            new Vector3(3, 2, 0));
        var asset = new RacePhysicsAsset
        {
            Grid = [], RouteSurface = [], TrackTriangles = road,
            TrackBarrierTriangles = wallFacing == 0 ? [] : [wall],
            CarColliderVertices = new Dictionary<string, Vector3[]>(),
            CarWheelColliders = new Dictionary<string, RaceWheelCollider[]>(),
            CarProtocolReferenceHeights = new Dictionary<string, float>()
        };
        var options = ServerRuntimeOptions.CreateSimulation(Path.GetTempPath(), 1, 30, 300, 500);
        using var world = new RaceBotPhysicsWorld(asset, new RacePhysicsParams(), options);
        var line = Road(0, 0);
        var edge = Road(4, 0);
        Assert.That(world.HasReliableTrackSurface(edge, 0.75f, true), Is.True);
        Assert.That(world.HasReliableTrackSurface(edge, 0.75f, true, line), Is.EqualTo(allowed));

        if (wallFacing != 0)
        {
            // With 60 cm left to the wall, slow traffic fits but a fast pass can overshoot.
            var passingEdge = Road(2.4f, 0);
            Assert.That(world.HasReliableTrackSurface(passingEdge, 0.75f, true, line,
                RaceBotMath.PassTrackEdgeReserveMeters(10)), Is.True);
            Assert.That(world.HasReliableTrackSurface(passingEdge, 0.75f, true, line,
                RaceBotMath.PassTrackEdgeReserveMeters(50)), Is.False);
        }
    }

    [TestCase(-5.5f, -0.8f, true)]
    [TestCase(5.5f, -0.8f, true)]
    [TestCase(0f, -0.8f, false)]
    [TestCase(-5.5f, 0f, false)]
    [TestCase(0f, 0f, false)]
    public void LocalColliderMustFixBothMisalignmentAndGroundPenetration(float shiftZ, float shiftY, bool useLocal)
    {
        RaceWheelCollider[] wheels =
        [
            new(new(0.8f, 0.3f, 1.36f), 0.3f), new(new(-0.8f, 0.3f, 1.36f), 0.3f),
            new(new(0.8f, 0.3f, -1.36f), 0.3f), new(new(-0.8f, 0.3f, -1.36f), 0.3f)
        ];
        Vector3[] local = [new(-1, 0.1f, -2.4f), new(1, 0.1f, 2.4f), new(-1, 1.3f, 2), new(1, 1.3f, -2)];
        var transform = Matrix4x4.CreateRotationY(2.55f) * Matrix4x4.CreateTranslation(0, shiftY, shiftZ);
        var world = Array.ConvertAll(local, vertex => Vector3.Transform(vertex, transform));
        var result = RacePhysicsAssetBuilder.AlignCarCollider(world, transform, wheels);
        if (useLocal)
        {
            for (int i = 0; i < local.Length; i++)
                Assert.That(Vector3.Distance(local[i], result[i]), Is.LessThan(1e-5f));
        }
        else
            Assert.That(result, Is.SameAs(world));

        Assert.That(RacePhysicsAssetBuilder.AlignCarCollider(world, null, wheels), Is.SameAs(world));
        var wideAxles = Array.ConvertAll(wheels, wheel => wheel with { Center = wheel.Center * 2 });
        Assert.That(RacePhysicsAssetBuilder.AlignCarCollider(world, transform, wideAxles), Is.SameAs(world));
    }

    [Test]
    public void LiveRacecraftRetainsOverridesAndReusesEachSlotsPaceRoll()
    {
        var initial = new RacecraftSettings(0.75f, 10, 0.5f, 15);
        var live = initial with { Skill = 1, Aggression = 0.8f, AggressionVariance = 0 };
        var baseline = initial.Resolve(4, -1, -1);
        Assert.That(baseline.Skill, Is.EqualTo(RaceBotMath.RacecraftValue(0.75f, 10, 4, 0x51ED, true)));
        Assert.That(baseline.Aggression, Is.EqualTo(RaceBotMath.RacecraftValue(0.5f, 15, 4, 0xA663)));
        Assert.That(live.Resolve(4, -1, -1), Is.EqualTo((1f, 0.8f)));
        Assert.That(live.Resolve(4, 0, -1), Is.EqualTo((0f, 0.8f)));
        Assert.That(live.Resolve(4, -1, 0.35f), Is.EqualTo((1f, 0.35f)));
        Assert.That(initial.Resolve(4, -1, -1), Is.EqualTo(baseline));
    }

    [Test]
    public void ParodyDriverNamesAreStableAndUniqueForEverySessionSlot()
    {
        string[] firstPass = Enumerable.Range(0, 256)
            .Select(slot => RaceBotDriverNames.ForSlot(slot, offset: 37, step: 73))
            .ToArray();
        string[] secondPass = Enumerable.Range(0, 256)
            .Select(slot => RaceBotDriverNames.ForSlot(slot, offset: 37, step: 73))
            .ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(firstPass.Distinct().Count(), Is.EqualTo(256));
            Assert.That(secondPass, Is.EqualTo(firstPass));
            Assert.That(firstPass, Has.All.Matches<string>(name => name.Contains(' ')));
        });
    }

    [Test]
    public void LegacyBotNamingStillUsesTheConfiguredPrefix()
    {
        Assert.That(RaceBotDriverNames.Resolve(false, "Custom", 12),
            Is.EqualTo("Custom 12"));
    }

    [Test]
    public void LiveBridgeUsesSixtyHertzSnapshotsOnlyDuringManualTakeover()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceControlBridge.GetSnapshotIntervalMilliseconds(false), Is.EqualTo(50));
            Assert.That(RaceControlBridge.GetSnapshotIntervalMilliseconds(true), Is.EqualTo(16));
        });
    }

    [Test]
    public void TrackModelListIgnoresMissingDynamicSceneryObjects()
    {
        string trackRoot = Path.Combine(Path.GetTempPath(), $"race-models-{Guid.NewGuid():N}");
        Directory.CreateDirectory(trackRoot);
        try
        {
            string trackModel = Path.Combine(trackRoot, "spa.kn5");
            File.WriteAllBytes(trackModel, []);
            string modelsIni = Path.Combine(trackRoot, "models.ini");
            File.WriteAllText(modelsIni, """
                [MODEL_0]
                FILE=spa.kn5

                [DYNAMIC_OBJECT_0]
                FILE=11.kn5
                """);

            var files = RacePhysicsAssetBuilder.ReadModelFiles(modelsIni, trackRoot, "spa");

            Assert.That(files, Is.EqualTo(new[] { trackModel }));
        }
        finally
        {
            Directory.Delete(trackRoot, recursive: true);
        }
    }

    [Test]
    public void TrackModelListStillRejectsMissingPhysicalModel()
    {
        string trackRoot = Path.Combine(Path.GetTempPath(), $"race-models-{Guid.NewGuid():N}");
        Directory.CreateDirectory(trackRoot);
        try
        {
            string modelsIni = Path.Combine(trackRoot, "models.ini");
            File.WriteAllText(modelsIni, """
                [MODEL_0]
                FILE=missing.kn5

                [DYNAMIC_OBJECT_0]
                FILE=also-missing.kn5
                """);

            Assert.That(() => RacePhysicsAssetBuilder.ReadModelFiles(modelsIni, trackRoot, "spa"),
                Throws.TypeOf<FileNotFoundException>()
                    .With.Message.Contains("missing.kn5"));
        }
        finally
        {
            Directory.Delete(trackRoot, recursive: true);
        }
    }

    [Test]
    public void CountdownHoldingOnlyAppliesBeforeRaceStart()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceBotMath.ShouldHoldForCountdown(SessionType.Race, 999, 1000), Is.True);
            Assert.That(RaceBotMath.ShouldHoldForCountdown(SessionType.Race, 1000, 1000), Is.False);
            Assert.That(RaceBotMath.ShouldHoldForCountdown(SessionType.Practice, 999, 1000), Is.False);
        });
    }

    [Test]
    public void EveryRaceBotSharesTheSameLaunchGraceWindow()
    {
        const long start = 10_000;

        Assert.Multiple(() =>
        {
            Assert.That(RaceBotMath.IsInRaceLaunchWindow(SessionType.Race, start - 1, start), Is.False);
            Assert.That(RaceBotMath.IsInRaceLaunchWindow(SessionType.Race, start, start), Is.True);
            Assert.That(RaceBotMath.IsInRaceLaunchWindow(SessionType.Race,
                start + RaceBotMath.RaceLaunchGraceMilliseconds - 1, start), Is.True);
            Assert.That(RaceBotMath.IsInRaceLaunchWindow(SessionType.Race,
                start + RaceBotMath.RaceLaunchGraceMilliseconds, start), Is.False);
            Assert.That(RaceBotMath.IsInRaceLaunchWindow(SessionType.Practice, start, start), Is.False);
            Assert.That(RaceBotMath.CanTransitionLane(SessionType.Race,
                start + RaceBotMath.RaceLaneTransitionDelayMilliseconds - 1, start), Is.False);
            Assert.That(RaceBotMath.CanTransitionLane(SessionType.Race,
                start + RaceBotMath.RaceLaneTransitionDelayMilliseconds, start), Is.True);
        });
    }

    [Test]
    public void RaceListenerAcceptsPrivateIpv4AndRejectsPublicOrWildcardAddresses()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PrivateNetworkAddress.IsPrivateIpv4("192.168.1.10"), Is.True);
            Assert.That(PrivateNetworkAddress.IsPrivateIpv4("10.20.30.40"), Is.True);
            Assert.That(PrivateNetworkAddress.IsPrivateIpv4("172.20.1.2"), Is.True);
            Assert.That(PrivateNetworkAddress.IsPrivateIpv4("0.0.0.0"), Is.False);
            Assert.That(PrivateNetworkAddress.IsPrivateIpv4("8.8.8.8"), Is.False);
        });
    }

    [Test]
    public void RaceListenerAcceptsVpnOverlayButNotNeighbouringPublicAddresses()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("100.64.0.1"), Is.True);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("100.101.102.103"), Is.True);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("100.127.255.255"), Is.True);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("192.168.1.10"), Is.True);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("100.63.255.255"), Is.False);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("100.128.0.1"), Is.False);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("0.0.0.0"), Is.False);
            Assert.That(PrivateNetworkAddress.IsLanOrVpnIpv4("8.8.8.8"), Is.False);
        });
    }

    [Test]
    public void ClosedSplineSupportsGridPlacementBehindStart()
    {
        var points = CreateClosedSpline(100, 10);
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.Multiple(() =>
        {
            Assert.That(layout.LengthMeters, Is.EqualTo(1000));
            Assert.That(RaceSplineLayout.GetPointBehind(points, 0, 25), Is.EqualTo(97));
            Assert.That(layout.SignedDistanceAhead(98, 0, 2, 0, points), Is.EqualTo(40));
            Assert.That(layout.SignedDistanceAhead(2, 0, 98, 0, points), Is.EqualTo(-40));
            Assert.That(layout.SignedDistanceAhead(0, 0.5f, 1, 0.5f, points), Is.EqualTo(10));
            Assert.That(layout.DistanceFromStart(2, 0.5f, points), Is.EqualTo(25));
        });
    }

    [Test]
    public void SharpGridCrestLimitsSpeedEvenWhenTheRoadIsStraight()
    {
        var points = CreateClosedSpline(100, 2);
        for (int i = -10; i <= 10; i++)
            points[(i + 100) % 100].Position = new Vector3(0, Math.Min(0, i * 0.2f), i * 2);
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.That(layout.CrestSpeedSquared(0), Is.EqualTo(60 * 9.80665f).Within(0.01f));
        Assert.That(layout.CrestSpeedSquared(96), Is.EqualTo(float.PositiveInfinity));
        Assert.That(layout.CrestSpeedSquared(4), Is.EqualTo(float.PositiveInfinity));
    }

    [Test]
    public void SteepCrestAwayFromTheGridLimitsSpeedButTheClimbDoesNot()
    {
        var points = CreateClosedSpline(150, 2);
        for (int i = -12; i <= 12; i++)
            points[75 + i].Position = new Vector3(0, Math.Min(0, i * 0.25f), i * 2);
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.That(layout.CrestSpeedSquared(75), Is.EqualTo(96 * 9.80665f).Within(0.01f));
        Assert.That(layout.CrestSpeedSquared(69), Is.EqualTo(float.PositiveInfinity));
        Assert.That(layout.CrestSpeedSquared(81), Is.EqualTo(float.PositiveInfinity));

        for (int i = -12; i <= 12; i++)
            points[75 + i].Position = new Vector3(0, Math.Min(0, i * 0.16f), i * 2);
        Assert.That(RaceSplineLayout.Create(points, 0).CrestSpeedSquared(75), Is.EqualTo(float.PositiveInfinity));
    }

    [Test]
    public void FullPaceBrakingCorrectsFalseStartFinishBendsButKeepsRealCorners()
    {
        var points = CreateClosedSpline(100, 2);
        for (int i = 0; i < points.Length; i++)
        {
            int sideIndex = (i + 10) % points.Length;
            float offset = (sideIndex % 25) * 2;
            points[i].Position = (sideIndex / 25) switch
            {
                0 => new Vector3(offset, 0, 0),
                1 => new Vector3(50, 0, offset),
                2 => new Vector3(50 - offset, 0, 50),
                _ => new Vector3(0, 0, 50 - offset)
            };
            points[i].Radius = 1000;
        }

        points[0].Radius = 44;
        points[^1].Radius = 58;
        points[15].Radius = 20;
        points[20].Radius = 75;
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.Multiple(() =>
        {
            Assert.That(layout.GetFullPaceBrakingRadius(0, points[0].Radius), Is.EqualTo(1000));
            Assert.That(layout.GetFullPaceBrakingRadius(99, points[99].Radius), Is.EqualTo(1000));
            Assert.That(layout.GetFullPaceBrakingRadius(15, points[15].Radius), Is.EqualTo(20));
            Assert.That(layout.GetFullPaceBrakingRadius(20, points[20].Radius), Is.EqualTo(75));
            Assert.That(points[0].Radius, Is.EqualTo(44));
        });
    }

    [Test]
    public void HumanOnTheSameLineRemainsInTheObstacleCorridorAcrossABendAndLapWrap()
    {
        const int botPoint = 78;
        const int humanPoint = 11;
        var points = CreateClosedSpline(80, 0);
        for (int i = 0; i < points.Length; i++)
        {
            float angle = MathF.Tau * i / points.Length;
            points[i].Position = new Vector3(MathF.Cos(angle) * 30, 0, MathF.Sin(angle) * 30);
            points[i].SideLeft = points[i].SideRight = 5;
        }
        for (int i = 0; i < points.Length; i++)
            points[i].Length = Vector3.Distance(points[i].Position, points[points[i].NextId].Position);
        var layout = RaceSplineLayout.Create(points, 0);
        var botPosition = points[botPoint].Position;
        var forward = Vector3.Normalize(points[botPoint + 1].Position - botPosition);
        var humanPosition = points[humanPoint].Position;
        var projection = layout.ProjectPosition(points, humanPoint, humanPosition);

        Assert.That(projection, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(Math.Abs(Vector3.Dot(humanPosition - botPosition, Vector3.Cross(Vector3.UnitY, forward))),
                Is.GreaterThan(RaceBotMath.StoppedQueueLateralCorridorMeters));
            Assert.That(projection!.Value.LateralOffsetMeters, Is.EqualTo(0).Within(0.001f));
            Assert.That(layout.SignedDistanceAhead(layout.DistanceFromStart(botPoint, 0, points),
                projection.Value.DistanceFromStart), Is.EqualTo(points[0].Length * 13).Within(0.001f));
            Assert.That(layout.ProjectPosition(points, humanPoint, humanPosition + 4 * Vector3.UnitY), Is.Null);
        });
    }

    [Test]
    public void HumanPastHillclimbFinishDoesNotProjectOntoTheLastSegment()
    {
        var points = CreateClosedSpline(30, 10);
        points[0].PreviousId = -1;
        points[^1].NextId = -1;
        for (int i = 0; i < points.Length; i++)
            points[i].Position = new Vector3(0, 0, i * 10);
        var layout = RaceSplineLayout.Create(points, 0, pointToPoint: true);

        Assert.That(layout.ProjectPosition(points, 29, points[29].Position + 40 * Vector3.UnitZ), Is.Null);
    }

    [TestCase(0.3f, 0f, 1f, 0)]
    [TestCase(0.8f, 0f, 1f, 40)]
    [TestCase(0.1f, 2f, 1f, 40)]
    [TestCase(0.3f, 0f, -1f, 40)]
    public void GridProjectionOnlyPrefersAnAdjacentStartBranch(float offset, float height,
        float direction, int expected)
    {
        var points = CreateClosedSpline(100, 10);
        for (int index = 0; index < points.Length; index++)
            points[index].Position = new Vector3(50, 0, 10 * index);
        points[0].Position = new Vector3(offset, height, 0);
        points[1].Position = new Vector3(offset, height, 10 * direction);
        points[40].Position = Vector3.Zero;
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.That(layout.ResolveGridPoint(points, Vector3.Zero, Vector3.UnitZ, 40, 0),
            Is.EqualTo(expected));
    }

    [Test]
    public void GridProjectionKeepsTheNearestPointOnTheSameStretchOfRoad()
    {
        var points = CreateClosedSpline(100, 10);
        for (int index = 0; index < points.Length; index++)
            points[index].Position = new Vector3(50, 0, 10 * index);
        points[15].Position = new Vector3(0, 0, -0.4f);
        points[16].Position = Vector3.Zero;
        var layout = RaceSplineLayout.Create(points, 0);

        Assert.That(layout.ResolveGridPoint(points, Vector3.Zero, Vector3.UnitZ, 16, 0), Is.EqualTo(16));
    }

    [Test]
    public void OpenSplineIsRejected()
    {
        var points = CreateClosedSpline(30, 10);
        points[^1].NextId = -1;
        Assert.That(() => RaceSplineLayout.Create(points, 0), Throws.TypeOf<ConfigurationException>());
    }

    [Test]
    public void PointToPointSplineMeasuresDistanceWithoutWrapping()
    {
        var points = CreateClosedSpline(30, 10);
        points[0].PreviousId = -1;
        points[^1].NextId = -1;
        for (int i = 0; i < points.Length; i++)
            points[i].Position = new Vector3(0, 0, i * 10);
        points[0].Radius = 44;
        var layout = RaceSplineLayout.Create(points, 0, pointToPoint: true);

        Assert.Multiple(() =>
        {
            Assert.That(layout.LengthMeters, Is.EqualTo(290));
            Assert.That(layout.GetFullPaceBrakingRadius(0, points[0].Radius), Is.EqualTo(44));
            Assert.That(layout.SignedDistanceAhead(28, 0, 1, 0, points), Is.EqualTo(-270));
            Assert.That(() => RaceSplineLayout.Create(points, 1, pointToPoint: true),
                Throws.TypeOf<ConfigurationException>());
        });
    }

    [Test]
    public void HillclimbGateRequiresAForwardCrossingBetweenTheMarkers()
    {
        var gate = RaceTimingGate.Create(new Vector3(-4, 0, 0), new Vector3(4, 0, 0),
            Vector3.Zero, Vector3.UnitZ);

        Assert.Multiple(() =>
        {
            Assert.That(gate.CrossedForward(-Vector3.UnitZ, Vector3.UnitZ), Is.True);
            Assert.That(gate.CrossedForward(Vector3.UnitZ, -Vector3.UnitZ), Is.False);
            Assert.That(gate.CrossedForward(new Vector3(5, 0, -1), new Vector3(5, 0, 1)), Is.False);
            Assert.That(gate.CrossedForward(new Vector3(0, 5, -1), new Vector3(0, 5, 1)), Is.False);
        });
    }

    [Test]
    public void LapTrackerRequiresForwardProgressAndRejectsDoubleCrossing()
    {
        var tracker = new RaceLapTracker(0, 100);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.ObservePointTransition(99, 0, 5, true), Is.False, "grid launch is not a lap");
            Assert.That(tracker.ObservePointTransition(10, 11, 90, false), Is.False, "wrong-way movement is ignored");
            Assert.That(tracker.ObservePointTransition(10, 11, 90, true), Is.False);
            Assert.That(tracker.ObservePointTransition(99, 0, 5, true), Is.True);
            Assert.That(tracker.ObservePointTransition(99, 0, 1, true), Is.False, "double crossing is rejected");
            Assert.That(tracker.CompletedLaps, Is.EqualTo(1));
        });
    }

    [Test]
    public void FreezeRosterHonorsNoneAutoAndFixedSlots()
    {
        var frozen = RaceParticipantPolicy.FreezeBotRoster([
            ((byte)0, AiMode.None, false),
            ((byte)1, AiMode.Auto, true),
            ((byte)2, AiMode.Auto, false),
            ((byte)3, AiMode.Fixed, false)
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(frozen, Is.EquivalentTo(new byte[] { 2, 3 }));
            Assert.That(RaceParticipantPolicy.ShouldReplaceDisconnectedDriver(raceRosterFrozen: true), Is.False);
            Assert.That(RaceParticipantPolicy.ShouldReplaceDisconnectedDriver(raceRosterFrozen: false), Is.True);
        });
    }

    [Test]
    public void MidRaceTakeoverOnlyClaimsActiveAutoBot()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(true, true, AiMode.Auto, true), Is.True);
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(false, true, AiMode.Auto, true), Is.False);
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(true, false, AiMode.Auto, true), Is.False);
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(true, true, AiMode.Auto, false), Is.False);
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(true, true, AiMode.Fixed, true), Is.False);
            Assert.That(RaceParticipantPolicy.CanTakeOverBotSlot(true, true, AiMode.None, false), Is.False);
        });
    }

    [Test]
    public void FirstHumanRestartWaitsForBotOnlyTransitionAndRearmsWhenEmpty()
    {
        var gate = new FirstHumanSessionRestartGate();

        Assert.Multiple(() =>
        {
            Assert.That(gate.TrySchedule(false, 1, true), Is.False, "disabled configurations must not restart");
            Assert.That(gate.TrySchedule(true, 1, false), Is.False, "human-only rosters must not restart");
            Assert.That(gate.TrySchedule(true, 2, true), Is.False, "additional humans must not restart");
            Assert.That(gate.TrySchedule(true, 1, true), Is.True, "the first human in a bot-only roster should restart");
            Assert.That(gate.TrySchedule(true, 1, true), Is.False, "the same occupied period must restart only once");
        });

        gate.UpdateConnectedHumanCount(0);

        Assert.That(gate.TrySchedule(true, 1, true), Is.True, "an empty server should re-arm the next first-human restart");
    }

    [Test]
    public void RaceRestartClearsPerClientBotInterpolationState()
    {
        var packetSequences = new byte[] { 17, 248 };
        var lastSeenStates = new AiState?[2];
        var lastSeenSpawns = new byte[] { 4, 9 };
        var lastUpdateTimes = new long[] { 12_000, 13_000 };

        EntryCar.ResetAiClientInterpolationState(packetSequences, lastSeenStates,
            lastSeenSpawns, lastUpdateTimes);

        Assert.Multiple(() =>
        {
            Assert.That(packetSequences, Is.EqualTo(new byte[] { 0, 0 }));
            Assert.That(lastSeenSpawns, Is.EqualTo(new byte[] { 0, 0 }));
            Assert.That(lastUpdateTimes, Is.EqualTo(new long[] { 0, 0 }));
            Assert.That(EntryCar.ShouldRefreshAiClientRepresentation(true, true), Is.True);
            Assert.That(EntryCar.ShouldRefreshAiClientRepresentation(false, true), Is.False);
            Assert.That(EntryCar.ShouldRefreshAiClientRepresentation(true, false), Is.False);
        });
    }

    [Test]
    public void RaceGridPoseUsesExactAcStartTransform()
    {
        var orientation = Quaternion.CreateFromYawPitchRoll(0.4f, -0.1f, 0.05f);
        var transform = Matrix4x4.CreateFromQuaternion(orientation)
                        * Matrix4x4.CreateTranslation(12.5f, 3.25f, -44);
        var pose = RaceGridPose.FromMatrix(transform);

        Assert.Multiple(() =>
        {
            Assert.That(pose.Position, Is.EqualTo(new Vector3(12.5f, 3.25f, -44)));
            Assert.That(Math.Abs(Quaternion.Dot(pose.Orientation, orientation)), Is.EqualTo(1).Within(1e-5f));
        });
    }

    [Test]
    public void RacePhysicsAssetRoundTripsExactGeometryAndGrid()
    {
        string path = Path.Combine(Path.GetTempPath(), $"race-physics-{Guid.NewGuid():N}.bin");
        try
        {
            var asset = new RacePhysicsAsset
            {
                Grid = [new RaceGridPose(new Vector3(1, 2, 3), Quaternion.Identity)],
                RouteSurface =
                [
                    new RaceRoutePoint(new Vector3(0, 4, 0), 5, 6, Vector3.UnitY),
                    new RaceRoutePoint(new Vector3(0, 5, 10), 5, 6, Vector3.UnitY)
                ],
                TrackTriangles = [new Kn5Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ)],
                TrackBarrierTriangles = [new Kn5Triangle(Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ)],
                CarColliderVertices = new Dictionary<string, Vector3[]>
                {
                    ["test_car"] = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ]
                },
                CarWheelColliders = new Dictionary<string, RaceWheelCollider[]>
                {
                    ["test_car"] =
                    [
                        new RaceWheelCollider(new Vector3(0.7f, 0.3f, 1.2f), 0.3f),
                        new RaceWheelCollider(new Vector3(-0.7f, 0.3f, 1.2f), 0.3f),
                        new RaceWheelCollider(new Vector3(0.7f, 0.3f, -1.2f), 0.3f),
                        new RaceWheelCollider(new Vector3(-0.7f, 0.3f, -1.2f), 0.3f)
                    ]
                },
                CarProtocolReferenceHeights = new Dictionary<string, float>
                {
                    ["test_car"] = 0.42f
                }
            };

            asset.Save(path);
            var loaded = RacePhysicsAsset.Load(path);

            Assert.Multiple(() =>
            {
                Assert.That(loaded.Grid, Has.Count.EqualTo(1));
                Assert.That(loaded.Grid[0].Position, Is.EqualTo(new Vector3(1, 2, 3)));
                Assert.That(loaded.RouteSurface, Has.Count.EqualTo(2));
                Assert.That(loaded.RouteSurface[1].Position.Y, Is.EqualTo(5));
                Assert.That(loaded.TrackTriangles, Has.Count.EqualTo(1));
                Assert.That(loaded.TrackTriangles[0].C, Is.EqualTo(Vector3.UnitZ));
                Assert.That(loaded.TrackBarrierTriangles, Has.Count.EqualTo(1));
                Assert.That(loaded.CarColliderVertices["TEST_CAR"], Has.Length.EqualTo(4));
                Assert.That(loaded.CarWheelColliders["TEST_CAR"], Has.Length.EqualTo(4));
                Assert.That(loaded.CarWheelColliders["TEST_CAR"][0].Radius, Is.EqualTo(0.3f));
                Assert.That(loaded.CarProtocolReferenceHeights["TEST_CAR"], Is.EqualTo(0.42f));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Kn5TrackTrianglesAreRewoundForBepuVisibleFaces()
    {
        var source = new Kn5Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ);
        var converted = RaceBotPhysicsWorld.ToBepuTrackTriangle(source);

        Assert.Multiple(() =>
        {
            Assert.That(converted.A, Is.EqualTo(source.A));
            Assert.That(converted.B, Is.EqualTo(source.C));
            Assert.That(converted.C, Is.EqualTo(source.B));
        });
    }

    [Test]
    public void RacePhysicsFidelityDefaultsToBalancedAndKeepsExactAsset()
    {
        var physics = new RacePhysicsParams();

        Assert.Multiple(() =>
        {
            Assert.That(physics.Fidelity, Is.EqualTo(RacePhysicsFidelity.Balanced));
            Assert.That(physics.AssetFile, Is.EqualTo("race-physics.bin"));
            Assert.That(physics.Friction, Is.GreaterThan(0));
        });
    }

    [Test]
    public void PhysicalTrackMeshSelectionUsesAcSurfaceConventions()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("1ROAD"), Is.True);
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("ROAD_SUB0"), Is.False);
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("curb_graph"), Is.False);
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("crb-grph15"), Is.False);
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("WALL_OUTER"), Is.True);
            Assert.That(RacePhysicsAssetBuilder.IsPhysicalTrackMesh("grandstand"), Is.False);
            Assert.That(RacePhysicsAssetBuilder.IsBarrierTrackMesh("12WALL001"), Is.True);
            Assert.That(RacePhysicsAssetBuilder.IsBarrierTrackMesh("22TRM-NRM004"), Is.False);
        });
    }

    [Test]
    public void TrackTriangleDeduplicationIgnoresVertexOrderAndSubMillimetreNoise()
    {
        var first = new Kn5Triangle(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ);
        var reversed = new Kn5Triangle(
            Vector3.UnitZ + new Vector3(0.00001f),
            Vector3.UnitX,
            Vector3.Zero);
        var distinct = new Kn5Triangle(Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ);

        var result = RacePhysicsAssetBuilder.DeduplicateTriangles([first, reversed, distinct]);

        Assert.That(result, Is.EqualTo(new[] { first, distinct }));
    }

    [Test]
    public void ProtocolRotationRoundTripsRigidBodyOrientation()
    {
        var protocol = new Vector3(0.6f, -0.2f, 0.1f);
        var roundTrip = RacePhysicsMath.ToProtocolRotation(RacePhysicsMath.FromProtocolRotation(protocol));

        Assert.Multiple(() =>
        {
            Assert.That(roundTrip.X, Is.EqualTo(protocol.X).Within(1e-5f));
            Assert.That(roundTrip.Y, Is.EqualTo(protocol.Y).Within(1e-5f));
            Assert.That(roundTrip.Z, Is.EqualTo(protocol.Z).Within(1e-5f));
        });
    }

    [Test]
    public void ProtocolRotationUsesAssettoCorsaForwardConvention()
    {
        var expectedForward = Vector3.Normalize(new Vector3(1, 0.2f, 0));
        var protocol = new Vector3(
            MathF.Atan2(expectedForward.Z, expectedForward.X) - MathF.PI / 2,
            -(MathF.Atan2(new Vector2(expectedForward.Z, expectedForward.X).Length(), expectedForward.Y) - MathF.PI / 2),
            0);

        var orientation = RacePhysicsMath.FromProtocolRotation(protocol);
        var actualForward = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, orientation));

        Assert.That(Vector3.Dot(actualForward, expectedForward), Is.GreaterThan(0.999f));
    }

    [Test]
    public void RaceControlTelemetryUsesAuthoritativeBotOrientation()
    {
        Quaternion botOrientation = RacePhysicsMath.FromForward(Vector3.UnitX);
        var ai = default(RaceAiStateSnapshot) with { Orientation = botOrientation };

        Quaternion resolved = RaceControlBridge.ResolveTelemetryOrientation(ai, Vector3.Zero);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, resolved);

        Assert.That(Vector3.Dot(forward, Vector3.UnitX), Is.GreaterThan(0.999f),
            "an empty slot-level client status must not replace the bot's physical heading");
    }

    [Test]
    public void RaceControlTelemetryUsesAuthoritativeBotDrivetrain()
    {
        var ai = default(RaceAiStateSnapshot) with
        {
            ProtocolGear = 5,
            EngineRpm = 6123,
        };

        RaceBotVehicleTelemetry resolved = RaceControlBridge.ResolveTelemetryDrivetrain(ai,
            clientGear: 1, clientEngineRpm: 0);
        RaceBotVehicleTelemetry human = RaceControlBridge.ResolveTelemetryDrivetrain(null,
            clientGear: 3, clientEngineRpm: 4500);

        Assert.Multiple(() =>
        {
            Assert.That(resolved.ProtocolGear, Is.EqualTo(5),
                "an empty slot-level client status must not report a moving bot as neutral");
            Assert.That(resolved.EngineRpm, Is.EqualTo(6123));
            Assert.That(human.ProtocolGear, Is.EqualTo(3));
            Assert.That(human.EngineRpm, Is.EqualTo(4500));
        });
    }

    [Test]
    public void AcStartPoseIsGroundedOnPhysicalTrackSurface()
    {
        var triangles = new[]
        {
            new Kn5Triangle(new Vector3(-10, 5, -10), new Vector3(-10, 5, 10), new Vector3(10, 5, -10))
        };
        var pose = new RaceGridPose(new Vector3(0, 6.125f, 0), Quaternion.Identity);

        var grounded = RacePhysicsAssetBuilder.GroundGridPose(pose, triangles);

        Assert.That(grounded.Position, Is.EqualTo(new Vector3(0, 5, 0)));
    }

    [Test]
    public void StaggeredGridCanUseTightlyBoundedLayoutRoadFallback()
    {
        var pose = new RaceGridPose(new Vector3(8, 6, 0), Quaternion.Identity);
        var routeTriangles = new[]
        {
            new Kn5Triangle(new Vector3(-2, 5, -2), new Vector3(-2, 5, 2),
                new Vector3(2, 5, -2))
        };
        var layoutTriangles = routeTriangles.Append(
            new Kn5Triangle(new Vector3(6, 5.45f, -2), new Vector3(6, 5.45f, 2),
                new Vector3(10, 5.45f, -2))).ToArray();

        var grounded = RacePhysicsAssetBuilder.GroundGridPose(pose, routeTriangles,
            layoutTriangles, out bool usedLayoutFallback);

        Assert.Multiple(() =>
        {
            Assert.That(usedLayoutFallback, Is.True);
            Assert.That(grounded.Position.Y, Is.EqualTo(5.45f));
        });
    }

    [Test]
    public void GridPoseCanSnapSidewaysToNearbySelectedRouteSurface()
    {
        var pose = new RaceGridPose(new Vector3(5.4f, 6, 0), Quaternion.Identity);
        var routeTriangles = new[]
        {
            new Kn5Triangle(new Vector3(-5, 5, -5), new Vector3(-5, 5, 5),
                new Vector3(5, 5, -5)),
            new Kn5Triangle(new Vector3(5, 5, -5), new Vector3(-5, 5, 5),
                new Vector3(5, 5, 5))
        };

        var grounded = RacePhysicsAssetBuilder.GroundGridPose(pose, routeTriangles, [],
            out bool usedLayoutFallback, out float snapDistance);

        Assert.Multiple(() =>
        {
            Assert.That(usedLayoutFallback, Is.False);
            Assert.That(snapDistance, Is.EqualTo(0.4f).Within(0.001f));
            Assert.That(grounded.Position, Is.EqualTo(new Vector3(5, 5, 0)));
            Assert.That(grounded.Orientation, Is.EqualTo(pose.Orientation));
        });
    }

    [Test]
    public void GridPoseDoesNotSnapAcrossAnUnboundedGap()
    {
        var pose = new RaceGridPose(new Vector3(12, 6, 0), Quaternion.Identity);
        var routeTriangles = new[]
        {
            new Kn5Triangle(new Vector3(-5, 5, -5), new Vector3(-5, 5, 5),
                new Vector3(5, 5, -5))
        };

        Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, routeTriangles, [],
                out _, out _), Throws.TypeOf<InvalidDataException>());
    }

    [TestCase(5.18f)]
    [TestCase(5.307f)]
    [TestCase(5.887f)]
    [TestCase(-0.198f)]
    public void GridHeightCorrectionRequiresPhysicalRoadAndProjectedLine(float drop)
    {
        var pose = new RaceGridPose(new Vector3(0, drop, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f));
        Kn5Triangle[] route = [new(new(-2, 0, -2), new(-2, 0, 3), new(3, 0, -2))];
        RaceRoutePoint[] line = [new(Vector3.Zero, 5, 5, Vector3.UnitY)];

        var grounded = RacePhysicsAssetBuilder.GroundGridPose(pose, route, [],
            out bool usedLayoutFallback, out float snapDistance, line);

        Assert.Multiple(() =>
        {
            Assert.That(grounded, Is.EqualTo(pose with { Position = Vector3.Zero }));
            Assert.That(usedLayoutFallback, Is.False);
            Assert.That(snapDistance, Is.Zero);
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, route, [], out _, out _),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, [], route, out _, out _, line),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose with { Position = new Vector3(4, drop, 0) },
                route, [], out _, out _, line), Throws.TypeOf<InvalidDataException>());
        });
    }

    [TestCase(6.1f)]
    [TestCase(-0.31f)]
    public void GridHeightCorrectionHasHardLimits(float height)
    {
        var pose = new RaceGridPose(new Vector3(0, height, 0), Quaternion.Identity);
        Kn5Triangle[] road = [new(new(-2, 0, -2), new(-2, 0, 3), new(3, 0, -2))];
        Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, road, [], out _, out _,
            [new(Vector3.Zero, 5, 5, Vector3.UnitY)]), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void GridHeightCorrectionRejectsAnotherDeckOrAnUnrelatedRoute()
    {
        var pose = new RaceGridPose(new Vector3(0, 5.3f, 0), Quaternion.Identity);
        Kn5Triangle[] road = [new(new(-2, 0, -2), new(-2, 0, 3), new(3, 0, -2))];
        Kn5Triangle[] deck = [new(new(-2, 3, -2), new(-2, 3, 3), new(3, 3, -2))];
        var lower = new RaceRoutePoint(Vector3.Zero, 5, 5, Vector3.UnitY);
        var upper = new RaceRoutePoint(new(0, 3, 0), 5, 5, Vector3.UnitY);
        Assert.Multiple(() =>
        {
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, road, [], out _, out _, [upper]),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, road, [], out _, out _, [lower, upper]),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, road, deck, out _, out _, [lower]),
                Throws.TypeOf<InvalidDataException>());
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CircuitGridStopsAtMissingOrUngroundableStart(bool missing)
    {
        List<Kn5Triangle> road = [new(new(-4, 0, -4), new(-4, 0, 15), new(15, 0, -4))];
        var surface = new RaceRouteSurfaceResult(road, road, 1, 1, false,
            [new(Vector3.Zero, 5, 5, Vector3.UnitY)]);
        var markers = new SortedDictionary<int, Matrix4x4>
        {
            [0] = Matrix4x4.CreateTranslation(0, 1, 5),
            [1] = Matrix4x4.CreateTranslation(0, 5.3f, 0),
            [3] = Matrix4x4.CreateTranslation(0, 1, -3)
        };
        if (!missing) markers[2] = Matrix4x4.CreateTranslation(0, 8, 0);

        var grid = RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, [], out var limit);
        Assert.That(grid.Select(p => p.Pose.Position.Z), Is.EqualTo(new[] { 5f, 0f }));
        Assert.That(grid[1].Corrected, Is.True);
        Assert.That(limit, Does.Contain("AC_START_2"));
    }

    [TestCase(90)]
    [TestCase(180)]
    public void RolledStartsKeepOnlyAnAlignedHeadingAndRejectOverlap(int rollDegrees)
    {
        List<Kn5Triangle> road = [new(new(-4, 0, -4), new(-4, 0, 15), new(15, 0, -4))];
        var surface = new RaceRouteSurfaceResult(road, road, 1, 1, false,
            [new(Vector3.Zero, 5, 5, Vector3.UnitY), new(new(0, 0, 5), 5, 5, Vector3.UnitY)]);
        var rolled = Matrix4x4.CreateRotationZ(rollDegrees * MathF.PI / 180);
        var markers = new SortedDictionary<int, Matrix4x4>
        {
            [0] = rolled * Matrix4x4.CreateTranslation(0, 1, 5),
            [1] = rolled * Matrix4x4.CreateTranslation(0, 1, 0),
            [2] = rolled * Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(0, 1, -3)
        };
        var grid = RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, [], out var limit);
        Assert.That(grid, Has.Count.EqualTo(2));
        Assert.That(grid.All(p => p.Corrected && p.Pose.Orientation == Quaternion.Identity), Is.True);
        Assert.That(limit, Does.Contain("AC_START_2").And.Contain("tilted"));

        markers[2] = Matrix4x4.CreateTranslation(0.1f, 1, 0);
        grid = RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, [], out limit);
        Assert.That(grid, Has.Count.EqualTo(2));
        Assert.That(limit, Does.Contain("AC_START_2").And.Contain("AC_START_1"));

        var remote = surface with { ProjectedRoute = [new(new(60, 0, 0), 5, 5, Vector3.UnitY),
                                                      new(new(60, 0, 5), 5, 5, Vector3.UnitY)] };
        Assert.That(RacePhysicsAssetBuilder.GroundCircuitGrid(markers, remote, [], out limit), Is.Empty);
        Assert.That(limit, Does.Contain("AC_START_0"));
    }

    [TestCase(6, false)]
    [TestCase(0, true)]
    public void MultilevelLaunchRejectsWrongDeckOrOpposingLane(float height, bool reverse)
    {
        List<Kn5Triangle> road = [new(new(-4, 0, -4), new(-4, 0, 15), new(15, 0, -4))];
        var route = new RaceRoutePoint[]
        {
            new(new(0, height, 0), 4, 4, Vector3.UnitY),
            new(new(0, height, reverse ? -5 : 5), 4, 4, Vector3.UnitY)
        };
        var surface = new RaceRouteSurfaceResult(road, road, 1, 1, true, route);
        var markers = new SortedDictionary<int, Matrix4x4> { [0] = Matrix4x4.CreateTranslation(0, 1, 0) };
        Assert.That(RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, road, out var limit), Is.Empty);
        Assert.That(limit, Does.Contain("AC_START_0").And.Contain("selected road"));
    }

    [Test]
    public void BuriedBridgeStartsUseOnlyTheVerifiedDeckAtTheOriginalCoordinates()
    {
        var deck = CreateHorizontalTriangle(new(0, 4.68f, 0), 30);
        var lower = CreateHorizontalTriangle(new(0, -1.76f, 0), 3);
        var surface = new RaceRouteSurfaceResult([deck], [deck, lower], 2, 1, true,
            [new(new(0, 4.68f, -6), 4, 4, Vector3.UnitY), new(new(0, 4.68f, 0), 4, 4, Vector3.UnitY)]);
        var markers = new SortedDictionary<int, Matrix4x4>
        {
            [0] = Matrix4x4.CreateTranslation(0, 0.5f, 0), // Lower road under the bridge.
            [1] = Matrix4x4.CreateTranslation(2, 0.4f, -6) // No road below.
        };
        var grid = RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, [deck, lower], out var limit);
        Assert.That(limit, Is.Null);
        Assert.That(grid, Has.Count.EqualTo(2));
        for (int i = 0; i < grid.Count; i++)
        {
            Assert.That(grid[i].Pose.Position, Is.EqualTo(markers[i].Translation with { Y = 4.68f }));
            Assert.That(grid[i].Pose.Orientation, Is.EqualTo(Quaternion.Identity));
            Assert.That(grid[i].Corrected && !grid[i].LayoutFallback && grid[i].Snap == 0, Is.True);
        }
    }

    [Test]
    public void LiftedBridgeStartFollowsDeckSlopeWithoutChangingHeading()
    {
        var deck = new Kn5Triangle(new(-5, 3, -10), new(0, 5, 10), new(5, 3, -10));
        var normal = Vector3.Normalize(new Vector3(0, 1, -0.1f));
        var surface = new RaceRouteSurfaceResult([deck], [deck], 1, 1, true,
            [new(new(0, 4, 0), 4, 4, normal), new(new(0, 4.5f, 5), 4, 4, normal)]);
        var markers = new SortedDictionary<int, Matrix4x4> { [0] = Matrix4x4.Identity };
        var start = RacePhysicsAssetBuilder.GroundCircuitGrid(markers, surface, [deck], out _).Single();

        Assert.That(Vector3.Dot(Vector3.Transform(Vector3.UnitY, start.Pose.Orientation), normal),
            Is.EqualTo(1).Within(1e-5f));
        Assert.That(Vector3.Transform(Vector3.UnitZ, start.Pose.Orientation).X, Is.Zero.Within(1e-5f));
    }

    [Test]
    public void BridgeLiftRejectsAmbiguousUnsupportedAndMisalignedStarts()
    {
        var deck = CreateHorizontalTriangle(new(0, 4, 0), 8);
        var lower = CreateHorizontalTriangle(new(0, -2, 0), 8);
        var surface = new RaceRouteSurfaceResult([deck], [deck], 1, 1, true,
            [new(new(0, 4, 0), 4, 4, Vector3.UnitY), new(new(0, 4, 5), 4, 4, Vector3.UnitY)]);
        void Reject(RaceRouteSurfaceResult candidate, float height = 0, float yaw = 0)
        {
            var markers = new SortedDictionary<int, Matrix4x4>
            {
                [0] = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateTranslation(0, height, 0)
            };
            Assert.That(RacePhysicsAssetBuilder.GroundCircuitGrid(markers, candidate,
                candidate.GridGroundingTriangles, out _), Is.Empty);
        }

        Reject(surface with { UsesSplineRibbon = false });
        Reject(surface with { Triangles = [deck, lower] });
        Reject(surface with { GridGroundingTriangles = [lower] });
        Reject(surface with { GridGroundingTriangles = [deck, CreateHorizontalTriangle(Vector3.Zero, 8)] });
        Reject(surface, height: -1.1f);
        Reject(surface, yaw: MathF.PI / 4);
    }

    [Test]
    public void LaunchFollowsRisingRampPastLowerRoadButStillRejectsMissingSupport()
    {
        var grid = new RaceGridPose(Vector3.Zero, Quaternion.Identity);
        // The lower surface is closer to the previous height at 10 m, then ends.
        var lower = CreateHorizontalTriangle(new(0, 0.45f, 10), 3);
        Kn5Triangle ramp = new(new(-10, -1, -10), new(0, 4, 40), new(10, -1, -10));
        Assert.That(RacePhysicsAssetBuilder.HasGridLaunchSupport(grid, [ramp, lower]), Is.True);
        Kn5Triangle shortRamp = new(new(-10, -1, -10), new(0, 1.4f, 14), new(10, -1, -10));
        var high = CreateHorizontalTriangle(new(0, 3, 20), 8);
        Assert.That(RacePhysicsAssetBuilder.HasGridLaunchSupport(grid, [shortRamp, lower, high]), Is.False);
    }

    [Test]
    public void UnsupportedLaunchCutsGridAtFirstBadSlotWithoutRenumbering()
    {
        List<Kn5Triangle> road =
        [
            new(new(-5, 0, -5), new(-5, 0, 50), new(5, 0, -5)),
            new(new(5, 0, -5), new(-5, 0, 50), new(5, 0, 50))
        ];
        var first = new RaceGridPose(new(0, 0, 20), Quaternion.Identity);
        var second = new RaceGridPose(new(0, 0, 10), Quaternion.Identity);
        var invalid = new RaceGridPose(new(15, 0, 5), Quaternion.Identity);
        List<RaceGridPose> grid = [first, second, invalid, new(Vector3.Zero, Quaternion.Identity)];
        string? limit = null;
        RacePhysicsAssetBuilder.CheckLaunchFootprints(grid, road, [], [], ref limit);
        Assert.That(grid, Is.EqualTo(new[] { first, second }));
        Assert.That(limit, Does.Contain("AC_START_2"));
        Assert.That(() => RacePhysicsAssetBuilder.CheckLaunchFootprints([first, invalid, second], road,
            [], [], ref limit), Throws.TypeOf<InvalidDataException>().With.Message.Contains("AC_START_1"));
    }

    [Test]
    public void PitExitGridHasSpacingAndPutsPoleAheadOfTheOtherSlots()
    {
        RaceRoutePoint[] route =
        [
            new(Vector3.Zero, 4, 4, Vector3.UnitY),
            new(new Vector3(0, 0, 60), 4, 4, Vector3.UnitY),
            new(new Vector3(0, 0, 220), 4, 4, Vector3.UnitY)
        ];
        var grid = RacePhysicsAssetBuilder.BuildPitExitGrid(route, route[1].Position, Vector3.UnitZ, 4);

        Assert.Multiple(() =>
        {
            Assert.That(grid.Select(pose => pose.Position.Z), Is.EqualTo(new[] { 196f, 184f, 172f, 160f }));
            Assert.That(grid.Select(pose => pose.Orientation), Is.All.EqualTo(Quaternion.Identity));
        });
    }

    [Test]
    public void PitExitGridRequiresAnAlignedMergeAndRoomForAllSlots()
    {
        RaceRoutePoint[] route =
        [
            new(Vector3.Zero, 4, 4, Vector3.UnitY),
            new(new Vector3(0, 0, 120), 4, 4, Vector3.UnitY)
        ];
        Assert.Multiple(() =>
        {
            Assert.That(() => RacePhysicsAssetBuilder.BuildPitExitGrid(route, Vector3.Zero, -Vector3.UnitZ, 2),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.BuildPitExitGrid(route, new Vector3(4, 0, 0), Vector3.UnitZ, 2),
                Throws.TypeOf<InvalidDataException>());
            Assert.That(() => RacePhysicsAssetBuilder.BuildPitExitGrid(route, Vector3.Zero, Vector3.UnitZ, 4),
                Throws.TypeOf<InvalidDataException>());
        });
    }

    [Test]
    public void LayoutGridFallbackAddsLaunchSupportToFinalCollider()
    {
        var pose = new RaceGridPose(new Vector3(0, 5, 0), Quaternion.Identity);
        var route = new[]
        {
            new RaceRoutePoint(new Vector3(8, 5, 0), 4, 4, Vector3.UnitY),
            new RaceRoutePoint(new Vector3(8, 5, 25), 4, 4, Vector3.UnitY)
        };
        var routeTriangles = new[]
        {
            new Kn5Triangle(new Vector3(7, 5, -5), new Vector3(7, 5, 30),
                new Vector3(9, 5, -5)),
            new Kn5Triangle(new Vector3(9, 5, -5), new Vector3(7, 5, 30),
                new Vector3(9, 5, 30))
        };
        var layoutTriangles = routeTriangles.Concat(new[]
        {
            new Kn5Triangle(new Vector3(-5, 5, -5), new Vector3(-5, 5, 30),
                new Vector3(5, 5, -5)),
            new Kn5Triangle(new Vector3(5, 5, -5), new Vector3(-5, 5, 30),
                new Vector3(5, 5, 30)),
            new Kn5Triangle(new Vector3(-5, 2, -5), new Vector3(-5, 2, 30),
                new Vector3(5, 2, -5))
        }).ToArray();

        var launchSupport = RacePhysicsAssetBuilder.BuildGridLaunchSupportTriangles(
            pose, route, layoutTriangles);
        var finalTriangles = RacePhysicsAssetBuilder.DeduplicateTriangles(
            routeTriangles.Concat(launchSupport));

        Assert.Multiple(() =>
        {
            Assert.That(RacePhysicsAssetBuilder.HasGridLaunchSupport(pose, routeTriangles),
                Is.False, "the route-filtered collider reproduces the missing grid surface");
            Assert.That(RacePhysicsAssetBuilder.HasGridLaunchSupport(pose, finalTriangles),
                Is.True, "validation must use the triangles actually written to race-physics.bin");
            Assert.That(launchSupport.Any(triangle => triangle.A.Y == 2), Is.False,
                "the bounded launch apron must not import an unrelated lower deck");
        });
    }

    [Test]
    public void LayoutGridFallbackRejectsAnUnrelatedLowerDeck()
    {
        var pose = new RaceGridPose(new Vector3(8, 6, 0), Quaternion.Identity);
        var lowerDeck = new[]
        {
            new Kn5Triangle(new Vector3(6, 4, -2), new Vector3(6, 4, 2),
                new Vector3(10, 4, -2))
        };

        Assert.That(() => RacePhysicsAssetBuilder.GroundGridPose(pose, [], lowerDeck, out _),
            Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void OffSurfaceOrRecoveringBotIsNotARaceObstacle()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceBotPhysicsWorld.IsRaceObstacleEligible(4, 0.2f, 0), Is.True);
            Assert.That(RaceBotPhysicsWorld.IsRaceObstacleEligible(1, 0.2f, 0), Is.False);
            Assert.That(RaceBotPhysicsWorld.IsRaceObstacleEligible(4, 2, 0), Is.False);
            Assert.That(RaceBotPhysicsWorld.IsRaceObstacleEligible(4, 0.2f, 0.1f), Is.False);
        });
    }

    [Test]
    public void WheelCollidersUseStandardAcWheelNodesAndIgnoreOtherTransforms()
    {
        var transforms = new[]
        {
            new Kn5NamedTransform("BODY_OUTLIER", Matrix4x4.CreateTranslation(0, -3, 0)),
            new Kn5NamedTransform("WHEEL_LF", Matrix4x4.CreateTranslation(0.7f, 0.31f, 1.2f)),
            new Kn5NamedTransform("WHEEL_RF", Matrix4x4.CreateTranslation(-0.7f, 0.31f, 1.2f)),
            new Kn5NamedTransform("WHEEL_LR", Matrix4x4.CreateTranslation(0.72f, 0.33f, -1.2f)),
            new Kn5NamedTransform("WHEEL_RR", Matrix4x4.CreateTranslation(-0.72f, 0.33f, -1.2f))
        };

        var wheels = RacePhysicsAssetBuilder.ReadWheelColliders(transforms, "test_car");

        Assert.Multiple(() =>
        {
            Assert.That(wheels, Has.Length.EqualTo(4));
            Assert.That(wheels.Select(wheel => wheel.Radius), Is.EqualTo(new[] { 0.31f, 0.31f, 0.33f, 0.33f }));
            Assert.That(wheels.Min(wheel => wheel.Center.Y - wheel.Radius), Is.Zero.Within(1e-6f));
        });
    }

    [Test]
    public void AuthoritativeCarDataSeparatesTyreRadiusFromVisualWheelHeight()
    {
        var transforms = new[]
        {
            new Kn5NamedTransform("WHEEL_LF", Matrix4x4.CreateTranslation(0.764f, 0.171f, 1.322f)),
            new Kn5NamedTransform("WHEEL_RF", Matrix4x4.CreateTranslation(-0.764f, 0.171f, 1.322f)),
            new Kn5NamedTransform("WHEEL_LR", Matrix4x4.CreateTranslation(0.755f, 0.172f, -1.329f)),
            new Kn5NamedTransform("WHEEL_RR", Matrix4x4.CreateTranslation(-0.755f, 0.172f, -1.329f))
        };
        var calibration = new RaceCarPhysicsCalibration(0.315f, 0.325f,
            new Vector3(0, -0.45f, -0.075f), "test");

        var wheels = RacePhysicsAssetBuilder.ReadWheelColliders(transforms, "test_car", calibration);
        float protocolHeight = RacePhysicsAssetBuilder.GetProtocolReferenceHeight(transforms,
            "test_car", calibration);

        Assert.Multiple(() =>
        {
            Assert.That(wheels.Select(wheel => wheel.Radius),
                Is.EqualTo(new[] { 0.315f, 0.315f, 0.325f, 0.325f }));
            Assert.That(wheels.Select(wheel => wheel.Center.Y),
                Is.EqualTo(new[] { 0.315f, 0.315f, 0.325f, 0.325f }));
            Assert.That(protocolHeight, Is.EqualTo(0.6185f).Within(1e-4f));
        });
    }

    [Test]
    public void ProtocolReferenceCompensatesClientGraphicsOffsetAndVisualWheelHeight()
    {
        float golfReference = RacePhysicsAssetBuilder.GetProtocolReferenceHeight(
            0.315f, 0.171719f, -0.45f);
        float gt3Reference = RacePhysicsAssetBuilder.GetProtocolReferenceHeight(
            0.34625f, 0.341871f, -0.387f);

        Assert.Multiple(() =>
        {
            Assert.That(golfReference, Is.EqualTo(0.613281f).Within(1e-6f));
            Assert.That(gt3Reference, Is.EqualTo(0.411379f).Within(1e-6f));
            Assert.That(golfReference - 0.45f + 0.171719f,
                Is.EqualTo(0.335f).Within(1e-6f),
                "the rendered wheel centre should sit one tyre radius plus clearance above the road");
        });
    }

    [Test]
    public void PackedCarDataReaderLoadsTyresAndGraphicsOffsetWithoutExtraction()
    {
        string root = Path.Combine(Path.GetTempPath(), $"acd-car-{Guid.NewGuid():N}");
        const string model = "test_car";
        string carRoot = Path.Combine(root, model);
        Directory.CreateDirectory(carRoot);
        try
        {
            WriteTestAcd(Path.Combine(carRoot, "data.acd"), model, new Dictionary<string, string>
            {
                ["tyres.ini"] = "[FRONT]\nRADIUS=0.31\nDY_REF=1.4\nDX_REF=1.6\n[REAR]\nRADIUS=0.33\nDY_REF=1.5\nDX_REF=1.3\n",
                ["car.ini"] = "[BASIC]\nTOTALMASS=605\nGRAPHICS_OFFSET=0,-0.2,-0.05\n",
                ["engine.ini"] = "[ENGINE_DATA]\nMINIMUM=150\nLIMITER=875",
                ["drivetrain.ini"] = "[TRACTION]\nTYPE=FWD\n[GEARS]\nCOUNT=1\nGEAR_1=1\nFINAL=5",
                ["ai.ini"] = "[GEARS]\nUP=500"
            });

            var calibration = AcCarPhysicsReader.Read(carRoot, model);
            var performance = AcCarPhysicsReader.ReadPerformance(carRoot, model, readMass: true);

            Assert.Multiple(() =>
            {
                Assert.That(performance.Gearing.TopGearKph, Is.Null);
                Assert.That(performance.Gearing.IdleRpm, Is.EqualTo(150));
                Assert.That(performance.Gearing.Limiter, Is.EqualTo(875));
                Assert.That(performance.Gearing.UpshiftRpm, Is.EqualTo(500));
                Assert.That(performance.Gearing.RpmPerKph!.Single(), Is.EqualTo(42.784f).Within(0.01f));
                Assert.That(performance.MassKg, Is.EqualTo(605));
                Assert.That(performance.LateralGripG, Is.EqualTo(1.4f));
                Assert.That(performance.BrakeDeceleration, Is.EqualTo(1.3f * 9.80665f).Within(1e-5f));
                Assert.That(Directory.Exists(Path.Combine(carRoot, "data")), Is.False);
                Assert.That(calibration.FrontTyreRadius, Is.EqualTo(0.31f));
                Assert.That(calibration.RearTyreRadius, Is.EqualTo(0.33f));
                Assert.That(calibration.GraphicsOffset, Is.EqualTo(new Vector3(0, -0.2f, -0.05f)));
                Assert.That(calibration.Source, Is.EqualTo("data.acd"));
            });
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public void RouteSurfaceFilterReplacesAmbiguousDecksWithSelectedRouteRibbon()
    {
        const int pointCount = 96;
        var route = Enumerable.Range(0, pointCount).Select(index =>
        {
            float angle = index * MathF.Tau / pointCount;
            return new RaceRoutePoint(new Vector3(MathF.Cos(angle) * 30, 0, MathF.Sin(angle) * 30),
                4, 4, Vector3.UnitY);
        }).ToArray();
        var lower = route.Select(point => CreateHorizontalTriangle(point.Position, 2)).ToArray();
        var upper = route.Select(point => CreateHorizontalTriangle(point.Position with { Y = 6 }, 2)).ToArray();

        var filtered = RaceRouteSurfaceBuilder.Filter(lower.Concat(upper).ToArray(), route);

        Assert.Multiple(() =>
        {
            Assert.That(filtered.Triangles, Has.Count.EqualTo(lower.Length * 2));
            Assert.That(filtered.Triangles.All(triangle =>
                Math.Abs((triangle.A.Y + triangle.B.Y + triangle.C.Y) / 3) < 0.01f), Is.True);
            Assert.That(filtered.Triangles.SelectMany(triangle =>
                    new[] { triangle.A, triangle.B, triangle.C })
                .Max(vertex => new Vector2(vertex.X, vertex.Z).Length()),
                Is.GreaterThan(34.5f),
                "the synthetic surface should retain a non-raceable suspension shoulder outside the 4 m lane");
            Assert.That(filtered.CenterlineCoverage, Is.GreaterThan(0.9));
            Assert.That(filtered.UsesSplineRibbon, Is.True);
        });
    }

    [Test]
    public void RouteSurfaceRibbonRequiresSustainedMultilevelEvidence()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceRouteSurfaceBuilder.ShouldUseSplineRibbon(2_000, 1, 0), Is.False,
                "one local overlap must not replace an otherwise physical circuit with a ribbon");
            Assert.That(RaceRouteSurfaceBuilder.ShouldUseSplineRibbon(2_000, 40, 0), Is.False);
            Assert.That(RaceRouteSurfaceBuilder.ShouldUseSplineRibbon(2_000, 50, 0), Is.True);
            Assert.That(RaceRouteSurfaceBuilder.ShouldUseSplineRibbon(2_000, 0, 50), Is.True);
        });
    }

    [Test]
    public void RouteSurfaceFilterUsesContinuousRibbonForMultilevelLayout()
    {
        const int pointsPerDeck = 96;
        var route = Enumerable.Range(0, pointsPerDeck * 2).Select(index =>
        {
            int point = index % pointsPerDeck;
            float angle = point * MathF.Tau / pointsPerDeck;
            float height = index < pointsPerDeck ? 0 : 6;
            return new RaceRoutePoint(new Vector3(MathF.Cos(angle) * 30, height,
                    MathF.Sin(angle) * 30), 4, 4, Vector3.UnitY);
        }).ToArray();
        var lower = route.Take(pointsPerDeck)
            .Select(point => CreateHorizontalTriangle(point.Position, 2));
        var upper = route.Skip(pointsPerDeck)
            .Select(point => CreateHorizontalTriangle(point.Position, 2));

        var filtered = RaceRouteSurfaceBuilder.Filter(lower.Concat(upper).ToArray(), route);

        Assert.Multiple(() =>
        {
            Assert.That(filtered.UsesSplineRibbon, Is.True);
            Assert.That(filtered.Triangles, Has.Count.GreaterThan(pointsPerDeck * 3));
            Assert.That(filtered.CenterlineCoverage, Is.GreaterThan(0.9));
        });
    }

    [Test]
    public void RouteSurfaceProjectionUsesMatchingPhysicalRoadHeight()
    {
        const int pointCount = 96;
        var route = Enumerable.Range(0, pointCount).Select(index =>
        {
            float angle = index * MathF.Tau / pointCount;
            return new RaceRoutePoint(new Vector3(MathF.Cos(angle) * 100, 0.55f,
                    MathF.Sin(angle) * 100), 4, 4, Vector3.UnitY);
        }).ToArray();
        var physicalRoad = route.Select(point =>
        {
            var center = point.Position with { Y = 0 };
            return new Kn5Triangle(center + new Vector3(-2, -1, -2),
                center + new Vector3(0, 0, 2), center + new Vector3(2, 1, -2));
        }).ToArray();

        var projected = RaceRouteSurfaceBuilder.ProjectRouteToPhysicalSurface(route, physicalRoad);

        Assert.That(projected.Select(point => Math.Abs(point.Position.Y)),
            Is.All.LessThanOrEqualTo(0.11f),
            "a synthetic multilevel ribbon must follow the matching physical deck, not raw spline height");
        Assert.That(projected.Select(point => point.SurfaceNormal),
            Is.All.EqualTo(Vector3.UnitY),
            "collision helper normals must not twist the route-authored suspension ribbon");
    }

    [Test]
    public void SurfaceAtlasInterpolatesSelectedDeckAndBankAcrossTheLane()
    {
        var normal = Vector3.Normalize(new Vector3(0.2f, 1, 0));
        var atlas = new RaceSurfaceAtlas(
        [
            new RaceRoutePoint(new Vector3(0, 10, 0), 5, 5, normal),
            new RaceRoutePoint(new Vector3(0, 12, 10), 5, 5, normal),
            new RaceRoutePoint(new Vector3(0, 10, 20), 5, 5, normal)
        ]);

        bool found = atlas.TrySample(new Vector3(2, 11, 5), out var sample);

        Assert.Multiple(() =>
        {
            Assert.That(found, Is.True);
            Assert.That(sample.Height, Is.EqualTo(10.6f).Within(0.02f));
            Assert.That(sample.DistanceFromCenter, Is.EqualTo(2).Within(0.01f));
            Assert.That(sample.HalfWidth, Is.EqualTo(5));
            Assert.That(sample.Normal, Is.EqualTo(normal));
        });
    }

    [TestCase(0.1f, 7f)]
    [TestCase(0.5f, 0f)]
    public void SurfaceAtlasKeepsTheExpectedDeckWhenAnotherCenterlineIsCloser(float x, float height)
    {
        var atlas = new RaceSurfaceAtlas(
        [
            new RaceRoutePoint(new Vector3(0, 0, -40), 4, 4, Vector3.UnitY),
            new RaceRoutePoint(new Vector3(0, 0, 40), 4, 4, Vector3.UnitY),
            new RaceRoutePoint(new Vector3(0.6f, 7, 40), 4, 4, Vector3.UnitY),
            new RaceRoutePoint(new Vector3(0.6f, 7, -40), 4, 4, Vector3.UnitY)
        ]);

        bool found = atlas.TrySample(new Vector3(x, height, 0), out var sample);

        Assert.That(found, Is.True);
        Assert.That(sample.Height, Is.EqualTo(height));
    }

    [Test]
    public void SurfaceAtlasDoesNotClaimDistantUnrelatedGeometry()
    {
        var atlas = new RaceSurfaceAtlas(
        [
            new RaceRoutePoint(new Vector3(0, 10, 0), 5, 5, Vector3.UnitY),
            new RaceRoutePoint(new Vector3(0, 10, 10), 5, 5, Vector3.UnitY)
        ]);

        Assert.That(atlas.TrySample(new Vector3(100, 0, 100), out _), Is.False);
    }

    [Test]
    public void OpenSurfaceAtlasDoesNotJoinItsEndpoints()
    {
        RaceRoutePoint[] route =
        [
            new(new(-100, 0, 0), 4, 4, Vector3.UnitY),
            new(new(-100, 0, 100), 4, 4, Vector3.UnitY),
            new(new(100, 0, 100), 4, 4, Vector3.UnitY),
            new(new(100, 0, 0), 4, 4, Vector3.UnitY)
        ];

        Assert.That(new RaceSurfaceAtlas(route, closed: false).TrySample(Vector3.Zero, out _), Is.False);
    }

    [Test]
    public void RouteBarrierFilterKeepsNearbyWallsButRejectsFloorsAndOtherDecks()
    {
        const int pointCount = 96;
        var route = Enumerable.Range(0, pointCount).Select(index =>
        {
            float angle = index * MathF.Tau / pointCount;
            return new RaceRoutePoint(new Vector3(MathF.Cos(angle) * 30, 0, MathF.Sin(angle) * 30),
                4, 4, Vector3.UnitY);
        }).ToArray();
        var point = route[0].Position;
        var floor = CreateHorizontalTriangle(point, 2);
        var wallBase = point + new Vector3(-3.5f, 0, 0);
        var nearbyWall = new Kn5Triangle(wallBase + new Vector3(0, -0.5f, -1),
            wallBase + new Vector3(0, 2, -1), wallBase + new Vector3(0, 2, 1));
        var upperDeckWall = new Kn5Triangle(wallBase + new Vector3(0, 10, -1),
            wallBase + new Vector3(0, 12, -1), wallBase + new Vector3(0, 12, 1));
        var remoteWall = nearbyWall with
        {
            A = nearbyWall.A + new Vector3(50, 0, 0),
            B = nearbyWall.B + new Vector3(50, 0, 0),
            C = nearbyWall.C + new Vector3(50, 0, 0)
        };

        var filtered = RaceRouteSurfaceBuilder.FilterBarriers(
            [floor, nearbyWall, upperDeckWall, remoteWall], route);

        Assert.Multiple(() =>
        {
            Assert.That(filtered.SourceTriangles, Is.EqualTo(4));
            Assert.That(filtered.Triangles, Is.EqualTo(new[] { nearbyWall }));
        });
    }

    private static Kn5Triangle CreateHorizontalTriangle(Vector3 center, float radius) => new(
        center + new Vector3(-radius, 0, -radius),
        center + new Vector3(0, 0, radius),
        center + new Vector3(radius, 0, -radius));

    private static void WriteTestAcd(string path, string model, IReadOnlyDictionary<string, string> entries)
    {
        byte[] key = System.Text.Encoding.ASCII.GetBytes(AcCarPhysicsReader.CreateAcdKey(model));
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        foreach (var (name, text) in entries)
        {
            byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
            byte[] data = System.Text.Encoding.UTF8.GetBytes(text);
            writer.Write(nameBytes.Length);
            writer.Write(nameBytes);
            writer.Write(data.Length);
            for (int i = 0; i < data.Length; i++)
            {
                writer.Write(unchecked((byte)(data[i] + key[i % key.Length])));
                writer.Write(new byte[3]);
            }
        }
    }

    [Test]
    public void ProtocolPositionUsesModelWheelHeightWithoutMovingPhysicalOrigin()
    {
        var wheels = new[]
        {
            new RaceWheelCollider(new Vector3(0.7f, 0.31f, 1.2f), 0.31f),
            new RaceWheelCollider(new Vector3(-0.7f, 0.31f, 1.2f), 0.31f),
            new RaceWheelCollider(new Vector3(0.72f, 0.33f, -1.2f), 0.33f),
            new RaceWheelCollider(new Vector3(-0.72f, 0.33f, -1.2f), 0.33f)
        };
        var physicalOrigin = new Vector3(12, 4, -8);
        var orientation = Quaternion.CreateFromYawPitchRoll(0.4f, -0.15f, 0.08f);
        float referenceHeight = RaceBotPhysicsWorld.GetProtocolReferenceHeight(wheels);

        var protocolPosition = RaceBotPhysicsWorld.ToProtocolPosition(physicalOrigin, orientation, referenceHeight);
        var roundTrip = RaceBotPhysicsWorld.FromProtocolPosition(protocolPosition, orientation, referenceHeight);

        Assert.Multiple(() =>
        {
            Assert.That(referenceHeight, Is.EqualTo(0.32f).Within(1e-6f));
            Assert.That(Vector3.Distance(protocolPosition, physicalOrigin), Is.EqualTo(0.32f).Within(1e-5f));
            Assert.That(roundTrip.X, Is.EqualTo(physicalOrigin.X).Within(1e-5f));
            Assert.That(roundTrip.Y, Is.EqualTo(physicalOrigin.Y).Within(1e-5f));
            Assert.That(roundTrip.Z, Is.EqualTo(physicalOrigin.Z).Within(1e-5f));
        });
    }

    [TestCase(0.2f, 0.12f)]
    [TestCase(0.32f, 0.16f)]
    [TestCase(0.6f, 0.22f)]
    public void SuspensionTravelScalesWithWheelRadiusWithinStableBounds(float radius, float expected)
    {
        Assert.That(RaceBotPhysicsWorld.GetSuspensionLength(radius), Is.EqualTo(expected).Within(1e-6f));
    }

    [Test]
    public void SuspensionLimitsPreventTheChassisCollapsingOntoTheRoad()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceBotPhysicsWorld.GetSuspensionCompressionLimit(0.2f), Is.EqualTo(0.06f));
            Assert.That(RaceBotPhysicsWorld.GetSuspensionCompressionLimit(0.32f), Is.EqualTo(0.08f));
            Assert.That(RaceBotPhysicsWorld.GetSuspensionCompressionLimit(0.6f), Is.EqualTo(0.10f));
            Assert.That(RaceBotPhysicsWorld.GetSuspensionExtensionLimit(0.32f), Is.EqualTo(0.04f));
        });
    }

    [Test]
    public void RaycastSurfaceHeightTracksAuthoredSlopeWithoutLag()
    {
        float height = RaceBotPhysicsWorld.StabilizeSurfaceHeight(10, 10.08f,
            0.08f, true, 0.04f, out bool limited);

        Assert.Multiple(() =>
        {
            Assert.That(height, Is.EqualTo(10.08f).Within(1e-6f));
            Assert.That(limited, Is.False);
        });
    }

    [TestCase(10, 3)]
    [TestCase(20, 2)]
    [TestCase(29, 2)]
    [TestCase(30, 1)]
    [TestCase(60, 1)]
    [TestCase(120, 1)]
    public void LongTicksKeepSuspensionStepsAtLeastThirtyHertz(int hz, int expected) =>
        Assert.That(RaceBotPhysicsWorld.SuspensionSubsteps(1f / hz), Is.EqualTo(expected));

    [TestCase(120, 0.12f)]
    [TestCase(60, 0.12f)]
    [TestCase(30, 0.28f)]
    public void PredictedClimbScalesOnLongTicksWithoutIncreasingTheImpactAllowance(int hz, float expected)
    {
        float dt = 1f / hz;
        float climb = RaceBotPhysicsWorld.LimitAtlasSurfaceStep(1, dt);
        Assert.That(climb, Is.EqualTo(expected).Within(1e-6f));
        Assert.That(RaceBotPhysicsWorld.LimitAtlasSurfaceStep(-1, dt), Is.EqualTo(-expected).Within(1e-6f));
        Assert.That(RaceBotPhysicsWorld.LimitAtlasSurfaceStep(0.05f, dt), Is.EqualTo(0.05f));
        float height = RaceBotPhysicsWorld.StabilizeSurfaceHeight(0, 1, climb, true, 0.04f, out bool limited);
        Assert.That(height, Is.EqualTo(expected + 0.04f).Within(1e-6f));
        Assert.That(limited, Is.True);
    }

    [TestCase(2.9952f, 2.9958f, 0.12f)]  // Silverstone, flat asphalt below the atlas
    [TestCase(-8.6586f, -8.6585f, 0.12f)]  // Brands Hatch grid
    [TestCase(10f, 10f, -0.12f)]
    [TestCase(10f, 9.99f, -0.12f)]
    public void PredictedSlopeCannotPushATyrePastItsMeasuredSurface(float previous, float hit, float step)
    {
        float height = RaceBotPhysicsWorld.StabilizeSurfaceHeight(previous, hit, step, true, 0.04f, out bool limited);

        Assert.That(height, Is.EqualTo(hit).Within(1e-6f));
        Assert.That(limited, Is.False);
    }

    [TestCase(9.5f, 0.12f, 9.96f)]
    [TestCase(10.5f, -0.12f, 10.04f)]
    public void OpposingSlopeStillMovesTowardsTheMeasuredSurface(float hit, float step, float expected)
    {
        float height = RaceBotPhysicsWorld.StabilizeSurfaceHeight(10, hit, step, true, 0.04f, out bool limited);

        Assert.That(height, Is.EqualTo(expected).Within(1e-6f));
        Assert.That(limited, Is.True);
    }

    [Test]
    public void RaycastSurfaceHeightBoundsAnUnexpectedTriangleStep()
    {
        float upward = RaceBotPhysicsWorld.StabilizeSurfaceHeight(10, 10.50f,
            0.02f, true, 0.04f, out bool upwardLimited);
        float downward = RaceBotPhysicsWorld.StabilizeSurfaceHeight(10, 9.50f,
            -0.02f, true, 0.04f, out bool downwardLimited);

        Assert.Multiple(() =>
        {
            Assert.That(upward, Is.EqualTo(10.06f).Within(1e-6f));
            Assert.That(downward, Is.EqualTo(9.94f).Within(1e-6f));
            Assert.That(upwardLimited, Is.True);
            Assert.That(downwardLimited, Is.True);
        });
    }

    [Test]
    public void FirstRaycastSurfaceSampleUsesThePhysicalHeightDirectly()
    {
        float height = RaceBotPhysicsWorld.StabilizeSurfaceHeight(0, 14.25f,
            0, false, 0.04f, out bool limited);

        Assert.That(height, Is.EqualTo(14.25f));
        Assert.That(limited, Is.False);
    }

    [Test]
    public void RaycastSurfaceNormalsBlendAcrossTriangleBoundaries()
    {
        var previous = Vector3.UnitY;
        var banked = Vector3.Normalize(new Vector3(0.4f, 1, 0));
        var smoothed = RaceBotPhysicsWorld.SmoothSurfaceNormal(previous, banked, 0.25f);

        Assert.Multiple(() =>
        {
            Assert.That(smoothed.Length(), Is.EqualTo(1).Within(1e-6f));
            Assert.That(smoothed.X, Is.GreaterThan(0));
            Assert.That(smoothed.X, Is.LessThan(banked.X));
            Assert.That(smoothed.Y, Is.GreaterThan(0.98f));
        });
    }

    [Test]
    public void TrackSupportMatchesVerticalSpeedToTheAuthoredSlope()
    {
        var slope = Vector3.Normalize(new Vector3(0, 0.1f, 1));
        var velocity = new Vector3(0, 5, 20);

        Assert.Multiple(() =>
        {
            Assert.That(RaceBotPhysicsWorld.GetTargetVerticalSpeed(slope, velocity, Quaternion.Identity),
                Is.EqualTo(slope.Y * 20).Within(1e-5f));
            Assert.That(RaceBotPhysicsWorld.GetTargetVerticalSpeed(Vector3.UnitY, velocity, Quaternion.Identity),
                Is.EqualTo(5).Within(1e-5f));
        });
    }

    [Test]
    public void ExcessUpwardSpeedIgnoresMotionExpectedFromTheAuthoredSlope()
    {
        var uphill = Vector3.Normalize(new Vector3(0, 0.2f, 1));
        float expectedVerticalSpeed = uphill.Y * 30;

        Assert.Multiple(() =>
        {
            Assert.That(RaceBotPhysicsWorld.GetExcessUpwardSpeed(uphill,
                uphill * 30), Is.Zero.Within(1e-5f));
            Assert.That(RaceBotPhysicsWorld.GetExcessUpwardSpeed(uphill,
                uphill * 30 + Vector3.UnitY * 3), Is.EqualTo(3).Within(1e-5f));
            Assert.That(RaceBotPhysicsWorld.GetExcessUpwardSpeed(Vector3.Zero,
                Vector3.UnitY * 2), Is.EqualTo(2).Within(1e-5f));
        });
    }

    [Test]
    public void RacePhysicsStabilityCutsDriveAndRequestsRecoveryWhenOverturned()
    {
        var physicalOrigin = new Vector3(10, 2, 20);

        Assert.Multiple(() =>
        {
            Assert.That(RaceBotPhysicsWorld.GetRecoveryAssessmentTarget(
                    new Vector3(20, 100, 30), new Vector3(5, 4, 6)),
                Is.EqualTo(new Vector3(20, 4, 30)),
                "course recovery needs the planned X/Z and the locally sampled road height");
            Assert.That(RaceBotPhysicsWorld.GetDriveScale(1), Is.EqualTo(1));
            Assert.That(RaceBotPhysicsWorld.GetDriveScale(0.2f), Is.Zero);
            Assert.That(RaceBotPhysicsWorld.NeedsRecovery(0.33f, physicalOrigin,
                physicalOrigin, 20), Is.True,
                "a side-lying car must recover before it reaches the fully overturned diagnostic threshold");
            Assert.That(RaceBotPhysicsWorld.GetCourseDriveScale(0, 0.5f), Is.EqualTo(1),
                "a legal passing lane must retain full drive regardless of its distance from the racing line");
            Assert.That(RaceBotPhysicsWorld.GetCourseDriveScale(2, 0.5f), Is.EqualTo(1));
            Assert.That(RaceBotPhysicsWorld.GetCourseDriveScale(4, 0.5f),
                Is.EqualTo(0.675f).Within(1e-6f));
            Assert.That(RaceBotPhysicsWorld.GetCourseDriveScale(10, 0.5f),
                Is.EqualTo(0.35f).Within(1e-6f),
                "a far-off-road bot must retain enough drive to return rather than become an obstacle");
            Assert.That(RaceBotPhysicsWorld.GetCourseDriveScale(2, 4), Is.Zero);
            Assert.That(RaceBotMath.CourseBoundaryErrorMeters(3.75f, 5, 5, 1), Is.Zero,
                "the physical car centre at the legal corridor edge is still on course");
            Assert.That(RaceBotMath.CourseBoundaryErrorMeters(5, 5, 5, 1),
                Is.EqualTo(1.25f).Within(1e-6f));
            Assert.That(RaceBotMath.CourseBoundaryErrorMeters(-5, 5, 5, 1),
                Is.EqualTo(1.25f).Within(1e-6f));
            Assert.That(RaceBotMath.OffroadTargetSpeedScale(0), Is.EqualTo(1));
            Assert.That(RaceBotMath.OffroadTargetSpeedScale(1),
                Is.EqualTo(0.725f).Within(1e-6f));
            Assert.That(RaceBotMath.OffroadTargetSpeedScale(2),
                Is.EqualTo(RaceBotMath.MinimumOffroadTargetSpeedScale).Within(1e-6f));
            Assert.That(RaceBotPhysicsWorld.GetSteeringLookAheadMeters(20, 4, 2),
                Is.LessThan(RaceBotPhysicsWorld.GetSteeringLookAheadMeters(20, 4)),
                "off-road recovery must turn inward sooner than ordinary lane tracking");
            Assert.That(RaceBotPhysicsWorld.ApplyOffroadPlanarDrag(
                    new Vector3(3, 2, 4), 2, 1),
                Is.EqualTo(new Vector3(1.2f, 2, 1.6f)),
                "off-road resistance must slow planar motion without altering road height");
            Assert.That(RaceBotPhysicsWorld.NeedsRecovery(-0.9f, physicalOrigin, physicalOrigin, 20), Is.True);
            Assert.That(RaceBotPhysicsWorld.NeedsRecovery(1, physicalOrigin,
                physicalOrigin + new Vector3(11, 0, 0), 1), Is.True);
            Assert.That(RaceBotPhysicsWorld.NeedsRecovery(1, physicalOrigin,
                physicalOrigin + new Vector3(11, 0.3f, 0), 5), Is.False,
                "a moving car should be allowed to steer back from a moderate course error");
            Assert.That(RaceBotPhysicsWorld.NeedsRecovery(1, physicalOrigin,
                physicalOrigin + new Vector3(26, 0.3f, 0), 20), Is.True,
                "an extreme departure should recover even while the car is moving");
            Assert.That(RaceBotPhysicsWorld.NeedsImmediateRecovery(1, physicalOrigin,
                physicalOrigin + new Vector3(0, 1.5f, 0), Vector3.Zero, Vector3.UnitZ), Is.True);
            Assert.That(RaceBotPhysicsWorld.NeedsImmediateRecovery(1, physicalOrigin, physicalOrigin,
                new Vector3(0, 7, 20), Vector3.UnitZ), Is.True);
            Assert.That(RaceBotPhysicsWorld.NeedsImmediateRecovery(1, physicalOrigin, physicalOrigin,
                new Vector3(0, 4, 20), Vector3.Normalize(new Vector3(0, 0.2f, 1))), Is.False);
            Assert.That(RaceBotPhysicsWorld.NeedsImmediateRecovery(0.04f, physicalOrigin,
                physicalOrigin, Vector3.Zero, Vector3.UnitZ), Is.True,
                "a nearly side-lying car must not wait in the zero-drive recovery gap");
            Assert.That(RaceBotPhysicsWorld.IsSuspensionCollapsed(1, 0.13f), Is.True);
            Assert.That(RaceBotPhysicsWorld.IsSuspensionCollapsed(2, 0.5f), Is.False,
                "a single compressed wheel during ordinary cornering is not a collapsed chassis");
            Assert.That(RaceBotPhysicsWorld.NeedsCriticalRecovery(1,
                physicalOrigin with { Y = 1.2f }, physicalOrigin, 0), Is.True,
                "a chassis physically below the supported road must bypass the post-recovery cooldown");
            Assert.That(RaceBotPhysicsWorld.NeedsCriticalRecovery(1,
                physicalOrigin with { Y = 1.6f }, physicalOrigin, 4), Is.False,
                "a supported car crossing a bank or crest must not bypass its recovery cooldown");
        });
    }

    [Test]
    public void RacePhysicsAttitudeControlCountersRollWithoutSuppressingTargetHeading()
    {
        var rolled = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f);
        var correctedVelocity = RaceBotPhysicsWorld.CalculateStabilizedAngularVelocity(
            rolled, Vector3.UnitZ, Vector3.Zero, 1f / 60);
        var alignedVelocity = RaceBotPhysicsWorld.CalculateStabilizedAngularVelocity(
            Quaternion.Identity, Vector3.UnitZ, Vector3.Zero, 1f / 60);
        var boundedImpactVelocity = RaceBotPhysicsWorld.CalculateStabilizedAngularVelocity(
            Quaternion.Identity, Vector3.UnitZ, new Vector3(20, 0, 0), 1f / 60);

        Assert.Multiple(() =>
        {
            Assert.That(correctedVelocity.Z, Is.LessThan(0), "positive roll must receive a negative restoring rate");
            Assert.That(correctedVelocity.Length(), Is.LessThanOrEqualTo(16f / 60 + 1e-5f));
            Assert.That(alignedVelocity.Length(), Is.Zero.Within(1e-6f));
            Assert.That(boundedImpactVelocity.Length(), Is.LessThanOrEqualTo(2.5f));
        });
    }

    [Test]
    public void RaceLaneTransitionRequiresForwardMotionAndIsSpeedBounded()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 0, 1), Is.Zero,
                "a held car must not translate into its lane");
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 0.9f, 1), Is.Zero,
                "near-stationary motion must not advance a lane change");
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 10, 1), Is.EqualTo(0.6f).Within(1e-6f));
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 30, 1), Is.EqualTo(0.9f).Within(1e-6f));
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 10, 1, 2),
                Is.EqualTo(1.2f).Within(1e-6f), "committed passes may request a quicker path change");
            Assert.That(RaceBotMath.AdvanceLaneOffset(0, 2, 10, 1,
                    RaceBotMath.RaceGridMergeTransitionMultiplier),
                Is.EqualTo(0.3f).Within(1e-6f), "the launch merge must be gentler than a normal line change");
            Assert.That(RaceBotMath.AdvanceLaneOffset(1.9f, 2, 30, 1), Is.EqualTo(2));
            Assert.That(RaceBotMath.AdvanceReachableLaneOffset(0, 5, 0, 30, 1, 4),
                Is.EqualTo(2.15f).Within(1e-6f),
                "a committed pass must not move the commanded lane farther than the chassis can follow");
            Assert.That(RaceBotMath.AdvanceReachableLaneOffset(2.15f, 5, 1, 30, 1, 4),
                Is.EqualTo(3.15f).Within(1e-6f),
                "the command lead follows physical progress rather than accumulating every tick");
            Assert.That(RaceBotMath.AdvanceReachableLaneOffset(0, -4, 0, 0, 1, 4,
                    stoppedPass: true),
                Is.EqualTo(-0.8f).Within(1e-6f),
                "a stopped-obstacle pass may begin turning from rest without teleporting sideways");
        });
    }

    [TestCase(SessionType.Practice)]
    [TestCase(SessionType.Qualifying)]
    [TestCase(SessionType.Race)]
    public void GridLaunchRequiresForwardDistanceAndAnOpenMergeCorridor(SessionType session)
    {
        const long start = 10_000;

        Assert.Multiple(() =>
        {
            Assert.That(RaceBotMath.CanBeginGridLineMerge(session, start + 10_000, start,
                RaceBotMath.RaceGridForwardLaunchDistanceMeters - 0.1f, corridorOccupied: false), Is.False,
                "elapsed time alone must not pull a bot off its grid line");
            Assert.That(RaceBotMath.CanBeginGridLineMerge(session, start + 10_000, start,
                RaceBotMath.RaceGridForwardLaunchDistanceMeters, corridorOccupied: true), Is.False,
                "a bot must not merge into an occupied line");
            Assert.That(RaceBotMath.CanBeginGridLineMerge(session,
                start + RaceBotMath.RaceLaneTransitionDelayMilliseconds, start,
                RaceBotMath.RaceGridForwardLaunchDistanceMeters, corridorOccupied: false), Is.True);
            Assert.That(RaceBotMath.CanBeginGridPathBlend(session,
                start + RaceBotMath.RaceLaneTransitionDelayMilliseconds, start,
                RaceBotMath.RaceGridForwardLaunchDistanceMeters), Is.True,
                "track-course blending must not wait for lateral merge space");
            Assert.That(RaceBotMath.OccupiesGridLineMergeCorridor(5, 1, 1.5f), Is.True);
            Assert.That(RaceBotMath.OccupiesGridLineMergeCorridor(
                RaceBotMath.RaceGridMergeFrontClearanceMeters + 0.1f, 1, 1.5f), Is.False);
            Assert.That(RaceBotMath.OccupiesGridLineMergeCorridor(5, -2, 2), Is.False);
        });
    }

    [Test]
    public void RaceGridLaunchFollowsAuthoredHeadingBeforeBlendingToSpline()
    {
        var gridOrigin = new Vector3(10, 5, 20);
        var gridForward = Vector3.UnitX;
        var currentPosition = new Vector3(18, 6, 20);
        var splineForward = Vector3.UnitZ;
        var launchTarget = RaceBotMath.GridLaunchLineTarget(gridOrigin, gridForward,
            currentPosition, referenceHeight: 7);
        var launchForward = RaceBotMath.BlendGridLaunchForward(gridForward, splineForward, blend: 0);
        var mergedForward = RaceBotMath.BlendGridLaunchForward(gridForward, splineForward, blend: 1);
        var steeringDirection = RaceBotPhysicsWorld.CalculateSteeringDirection(currentPosition,
            launchTarget, launchForward, 10);

        Assert.Multiple(() =>
        {
            Assert.That(launchTarget, Is.EqualTo(new Vector3(18, 7, 20)));
            Assert.That(RaceBotMath.GridLaunchDistance(gridOrigin, gridForward, currentPosition),
                Is.EqualTo(8).Within(1e-6f));
            Assert.That(Vector3.Dot(launchForward, gridForward), Is.GreaterThan(0.999f),
                "the pre-merge controller must use the authored grid heading");
            Assert.That(Vector3.Dot(mergedForward, splineForward), Is.GreaterThan(0.999f));
            Assert.That(Vector3.Dot(steeringDirection, gridForward), Is.GreaterThan(0.999f),
                "a grid/spline heading mismatch must not produce immediate steering");
            Assert.That(RaceBotPhysicsWorld.CalculateSteeringDirectionToTarget(Vector3.Zero,
                    new Vector3(4, 0, 10), Vector3.UnitZ).X,
                Is.GreaterThan(0), "an authored look-ahead point must steer into the upcoming curve");
            Assert.That(RaceBotMath.AdvanceGridPathBlend(0, 20, 1), Is.EqualTo(0.5f));
            Assert.That(RaceBotMath.PlanarHeadingDifferenceDegrees(gridForward, splineForward),
                Is.EqualTo(90).Within(1e-4f));
        });
    }

    [Test]
    public void RaceSteeringTurnsTowardLaneWithoutInjectingSidewaysDrive()
    {
        var steeringDirection = RaceBotPhysicsWorld.CalculateSteeringDirection(Vector3.Zero,
            new Vector3(2, 0, 0), Vector3.UnitZ, 10);
        float lookAhead = RaceBotPhysicsWorld.GetSteeringLookAheadMeters(10);
        float recoveryLookAhead = RaceBotPhysicsWorld.GetSteeringLookAheadMeters(10, 5);
        float steeringAngle = RaceBotPhysicsWorld.CalculateSteeringAngle(Vector3.UnitZ,
            steeringDirection, lookAhead, 2.5f);
        float yawRate = RaceBotPhysicsWorld.CalculateTargetYawRate(10, 2.5f, steeringAngle, 1);
        var driveDelta = RaceBotPhysicsWorld.CalculateLongitudinalVelocityDelta(Vector3.UnitZ, 5, 0.1f);

        Assert.Multiple(() =>
        {
            Assert.That(steeringDirection.X, Is.GreaterThan(0));
            Assert.That(recoveryLookAhead, Is.GreaterThan(lookAhead),
                "course recovery should use a gentler intercept than ordinary line following");
            Assert.That(steeringAngle, Is.GreaterThan(0));
            Assert.That(yawRate, Is.GreaterThan(0));
            Assert.That(RaceBotPhysicsWorld.CalculateTargetYawRate(0, 2.5f, steeringAngle, 1), Is.Zero,
                "steering a stationary car must not rotate or translate it");
            Assert.That(RaceBotPhysicsWorld.MoveSteeringAngle(0, 1, 0.1f),
                Is.EqualTo(0.15f).Within(1e-6f), "steering input must not snap between locks");
            Assert.That(Vector3.Dot(driveDelta, Vector3.UnitX), Is.Zero.Within(1e-6f),
                "engine force must stay on the longitudinal axis");
            Assert.That(Vector3.Dot(driveDelta, Vector3.UnitZ), Is.EqualTo(0.5f).Within(1e-6f));
            Assert.That(RaceBotPhysicsWorld.CalculateTargetYawRate(20, 2.5f,
                RaceBotPhysicsWorld.MaximumSteeringAngleRadians, 1), Is.LessThan(9.81f / 20),
                "yaw control must leave grip available to remove lateral slip");
            Assert.That(RaceBotPhysicsWorld.CalculateSlipStabilizedYawRate(0.3f, -0.2f, 20, 1),
                Is.LessThan(0.3f), "stability control must counter yaw away from the velocity vector");
        });
    }

    [TestCase(26.4f, true)]
    [TestCase(35f, false)]
    public void TimedOutPassReturnChecksTheCarClosingFromBehind(float rearCarSpeed, bool clear)
    {
        float risk = RaceBotMath.PredictiveCorridorInteractionCost(-18, 25.6f, rearCarSpeed,
            2.3f, 0.72f, 0.72f, 0.72f, 4.3f, 4.3f, 2.95f, 4.1f);

        Assert.That(float.IsFinite(risk), Is.EqualTo(clear));
    }

    [Test]
    public void TightBankedBendsRequireBothCurvatureAndCamber()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RaceBotMath.IsTightBankedBend(23.2f, 0.26f), Is.True);
            Assert.That(RaceBotMath.IsTightBankedBend(44.8f, -0.23f), Is.True);
            Assert.That(RaceBotMath.IsTightBankedBend(23.2f, 0.08f), Is.False);
            Assert.That(RaceBotMath.IsTightBankedBend(141.7f, 0.26f), Is.False);
            Assert.That(RaceBotMath.IsTightBankedBend(0, 0.26f), Is.False);
        });
    }

    [Test]
    public void PositiveSkillVariationPreservesTheLastSliderSteps()
    {
        float Skill(float baseline) => RaceBotMath.RacecraftValue(baseline, 10, 0, 0x51ED,
            limitToHeadroom: true);
        Assert.That(Skill(0.75f), Is.EqualTo(RaceBotMath.RacecraftValue(0.75f, 10, 0, 0x51ED)).Within(1e-6f));
        Assert.That(Skill(0.99f), Is.GreaterThan(Skill(0.9f)).And.LessThan(1));
        Assert.That(RaceBotMath.RacecraftValue(0.99f, 10, 0, 0x51ED), Is.EqualTo(1));
        Assert.That(RaceBotMath.RacecraftValue(0.99f, 10, 1, 0x51ED, limitToHeadroom: true),
            Is.EqualTo(RaceBotMath.RacecraftValue(0.99f, 10, 1, 0x51ED)));
    }

    [TestCase(13.76f, 1.21f, -2.569f, 2.576f, true)] // Barcelona, two Porsches alongside
    [TestCase(11.96f, 4.25f, -2.66f, 2.677f, false)] // Red Bull Ring, still behind
    [TestCase(12f, 1f, 2.325f, 2.5f, false)] // Too little room
    [TestCase(10f, 1f, 2.5f, 2.5f, true)]
    [TestCase(10f, 1.01f, 2.5f, 2.5f, false)]
    [TestCase(10f, 1f, 2.65f, 3f, false)] // Wider bodies
    [TestCase(-2f, 0.2f, 2.9f, 2.5f, false)]
    public void DrawingAheadRequiresBothSpaceAndClosingSpeed(float closingSpeed, float gap, float lateral,
        float required, bool expected)
    {
        Assert.That(RaceBotMath.WillDrawAhead(closingSpeed, gap, lateral, required), Is.EqualTo(expected));
    }

    [Test]
    public void MovingPassNeedsAClosingSpeedAndRoomToAccelerate()
    {
        Assert.That(RaceBotMath.ShouldAttemptPass(30, 30, 14, 0.5f), Is.False);
        Assert.That(RaceBotMath.ShouldAttemptPass(30, 30, 14, 0.5f, freeSpeed: 40), Is.True);
        Assert.That(RaceBotMath.FollowingTargetSpeed(30, 32, 18, 0.5f), Is.GreaterThan(30));
        Assert.That(RaceBotMath.FollowingTargetSpeed(30, 30, 8, 0.5f), Is.LessThan(30));
        Assert.That(RaceBotMath.HasSustainedPassAccelerationClearance(3, 2.75f, 1000, 1349, false), Is.False);
        Assert.That(RaceBotMath.HasSustainedPassAccelerationClearance(3, 2.75f, 1000, 1350, false), Is.True);
        Assert.That(RaceBotMath.ShouldAttemptPass(32, 30, 14, 0.5f), Is.True);
        Assert.That(RaceBotMath.CommittedPassApproachSpeed(30, 7), Is.EqualTo(30));
        Assert.That(RaceBotMath.CommittedPassApproachSpeed(30, 15), Is.EqualTo(34));
        Assert.That(RaceBotMath.CommittedPassApproachSpeed(30, 30), Is.EqualTo(35));
    }

    [Test]
    public void DamperUsesMeasuredRoadMotionAfterFirstContact()
    {
        var velocity = new Vector3(40, 2, 0);
        var normal = Vector3.Normalize(new Vector3(0.25f, 1, 0));
        Assert.That(RaceBotPhysicsWorld.DamperVelocity(velocity, normal, true, 0.04f, 0.02f),
            Is.Zero.Within(1e-5f), "the car and road rose together");
        Assert.That(RaceBotPhysicsWorld.DamperVelocity(velocity, normal, true, 0.08f, 0.02f),
            Is.LessThan(0), "the road rose faster than the chassis");
        Assert.That(RaceBotPhysicsWorld.DamperVelocity(velocity, normal, false, 1, 0.02f),
            Is.EqualTo(Vector3.Dot(velocity, normal)));
    }

    [Test]
    public void BrakingAndTurningShareTyreForce()
    {
        Assert.That(RaceBotMath.LongitudinalGripFraction(0), Is.EqualTo(1));
        Assert.That(RaceBotMath.LongitudinalGripFraction(-0.8f), Is.EqualTo(0.6f).Within(1e-5f));
        Assert.That(RaceBotMath.LongitudinalGripFraction(1.1f), Is.Zero);
        float straight = RaceBotMath.ApproachSpeedSquared(800, 100000, 5, 15, 0.9025f);
        float bend = RaceBotMath.ApproachSpeedSquared(800, 1000, 5, 15, 0.9025f);
        Assert.That(bend, Is.GreaterThan(800).And.LessThan(straight));
        Assert.That(RaceBotMath.ApproachSpeedSquared(1200, 1000, 5, 15, 0.9025f),
            Is.EqualTo(902.5f).Within(0.001f));
    }

    [Test]
    public void PassingLineLeavesGripForTheLaneChange()
    {
        Assert.That(RaceBotMath.NeedsRacingLine(100, 0, 26, 1), Is.False);
        Assert.That(RaceBotMath.NeedsRacingLine(100, -4, 26, 1), Is.True);
        Assert.That(RaceBotMath.NeedsRacingLine(100, 4, 26, 1.5f), Is.False);
        Assert.That(RaceBotMath.NeedsRacingLine(32, 0, 10, 1.5f), Is.True);
    }

    [Test]
    public void AutomaticSteeringCanFollowThePlannedCornerWithinTyreGrip()
    {
        const float radius = 125;
        const float wheelbase = 2.5f;
        const float gripG = 1;
        float speed = MathF.Sqrt(RaceBotMath.CorneringSpeedSquared(radius, gripG, 1));
        float requestedSteering = MathF.Atan(wheelbase / radius);
        float requiredYawRate = speed / radius;

        float manualYawRate = RaceBotPhysicsWorld.CalculateTargetYawRate(speed, wheelbase,
            requestedSteering, gripG);
        float automaticYawRate = RaceBotPhysicsWorld.CalculateTargetYawRate(speed, wheelbase,
            requestedSteering, gripG, automaticSteering: true);
        float stabilizedYawRate = RaceBotPhysicsWorld.CalculateSlipStabilizedYawRate(
            automaticYawRate, 0, speed, gripG, automaticSteering: true);
        float saturatedYawRate = RaceBotPhysicsWorld.CalculateTargetYawRate(speed, wheelbase,
            RaceBotPhysicsWorld.MaximumSteeringAngleRadians, gripG, automaticSteering: true);

        Assert.Multiple(() =>
        {
            Assert.That(manualYawRate, Is.EqualTo(9.81f / speed * 0.7f).Within(1e-6f));
            Assert.That(manualYawRate, Is.LessThan(requiredYawRate));
            Assert.That(stabilizedYawRate, Is.EqualTo(requiredYawRate).Within(1e-6f));
            Assert.That(saturatedYawRate, Is.LessThan(gripG * 9.81f / speed));
        });
    }

    [Test]
    public void RaceTyreGripRemovesSlipGraduallyAndSteeringTelemetryIsBounded()
    {
        var velocity = new Vector3(5, 0, 20);
        var corrected = RaceBotPhysicsWorld.ApplyLateralGrip(velocity, Vector3.UnitZ, 1, 1f / 60);
        float removedLateralSpeed = velocity.X - corrected.X;

        Assert.Multiple(() =>
        {
            Assert.That(removedLateralSpeed, Is.GreaterThan(0));
            Assert.That(removedLateralSpeed, Is.LessThanOrEqualTo(9.81f / 60 + 1e-6f),
                "tyre grip must not snap the velocity vector sideways");
            Assert.That(corrected.Z, Is.EqualTo(velocity.Z).Within(1e-6f));
            Assert.That(RaceBotPhysicsWorld.CalculateSlipAngleDegrees(Vector3.UnitZ * 20,
                Vector3.UnitZ), Is.Zero.Within(1e-6f));
            Assert.That(RaceBotPhysicsWorld.CalculateSlipAngleDegrees(velocity, Vector3.UnitZ),
                Is.EqualTo(MathF.Atan2(5, 20) * 180 / MathF.PI).Within(1e-5f));
            Assert.That(RaceBotPhysicsWorld.EncodeSteeringAngle(0), Is.EqualTo(127));
            Assert.That(RaceBotPhysicsWorld.EncodeSteeringAngle(
                RaceBotPhysicsWorld.MaximumSteeringAngleRadians), Is.Zero,
                "AC's visual wheel convention is opposite the rigid-body positive-yaw convention");
            Assert.That(RaceBotPhysicsWorld.EncodeSteeringAngle(
                -RaceBotPhysicsWorld.MaximumSteeringAngleRadians), Is.EqualTo(254));
        });
    }

    [Test]
    public void RaceWheelbaseComesFromPreparedFrontAndRearAxles()
    {
        RaceWheelCollider[] wheels =
        [
            new(new Vector3(-0.8f, 0.32f, 1.4f), 0.32f),
            new(new Vector3(0.8f, 0.32f, 1.4f), 0.32f),
            new(new Vector3(-0.8f, 0.32f, -1.2f), 0.32f),
            new(new Vector3(0.8f, 0.32f, -1.2f), 0.32f)
        ];

        Assert.That(RaceBotPhysicsWorld.GetWheelbaseMeters(wheels), Is.EqualTo(2.6f).Within(1e-6f));
    }

    [Test]
    public void RacePassWidthIncludesPreparedWheelFootprint()
    {
        Vector3[] chassisVertices =
        [
            new(-0.7f, 0, -1),
            new(0.7f, 0, 1),
        ];
        RaceWheelCollider[] wheels =
        [
            new(new Vector3(-0.8f, 0.3f, 1), 0.3f),
            new(new Vector3(0.8f, 0.3f, 1), 0.3f),
            new(new Vector3(-0.8f, 0.3f, -1), 0.3f),
            new(new Vector3(0.8f, 0.3f, -1), 0.3f),
        ];

        Assert.That(RaceBotPhysicsWorld.GetVehicleHalfWidthMeters(chassisVertices, wheels),
            Is.EqualTo(1.1f).Within(1e-6f),
            "passing clearance must include the tyres rather than only the chassis mesh");
    }

    [Test]
    public void RecoveryPosePlacesThePhysicalOriginOnTheTrackTarget()
    {
        var trackTarget = new Vector3(20, 4, -15);
        var targetForward = Vector3.Normalize(new Vector3(1, 0.12f, 2));

        var pose = RaceBotPhysicsWorld.CreateRecoveryPose(trackTarget, targetForward);
        var recoveredProtocolPosition = RaceBotPhysicsWorld.ToProtocolPosition(
            pose.Position, pose.Orientation, 0.32f);
        var recoveredForward = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, pose.Orientation));
        var expectedRoadTangent = Vector3.Normalize(targetForward with { Y = 0 });

        Assert.Multiple(() =>
        {
            Assert.That(Vector3.Distance(pose.Position, trackTarget), Is.LessThan(1e-5f));
            Assert.That(Vector3.Distance(recoveredProtocolPosition, trackTarget),
                Is.EqualTo(0.32f).Within(1e-5f));
            Assert.That(Vector3.Dot(recoveredForward, expectedRoadTangent), Is.GreaterThan(0.999f),
                "recovery projects authored forward onto the supported road plane");
            Assert.That(RaceBotPhysicsWorld.GetUprightDot(pose.Orientation), Is.GreaterThan(0.99f));
        });
    }

    [Test]
    public void RecoveryPoseAlignsToTheSupportedRoadBank()
    {
        var trackTarget = new Vector3(20, 4, -15);
        var roadNormal = Vector3.Normalize(new Vector3(0.22f, 1, 0.08f));
        var targetForward = Vector3.Normalize(new Vector3(1, 0.12f, 2));

        var pose = RaceBotPhysicsWorld.CreateRecoveryPose(trackTarget, targetForward, roadNormal);
        var recoveredUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, pose.Orientation));
        var recoveredForward = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, pose.Orientation));

        Assert.Multiple(() =>
        {
            Assert.That(Vector3.Dot(recoveredUp, roadNormal), Is.GreaterThan(0.999f));
            Assert.That(Math.Abs(Vector3.Dot(recoveredForward, roadNormal)), Is.LessThan(1e-5f));
            Assert.That(RaceBotPhysicsWorld.GetUprightDot(pose.Orientation, roadNormal),
                Is.GreaterThan(0.999f),
                "a correctly banked car is upright relative to its road rather than world-up");
        });
    }

    [Test]
    public void RecoveryTeleportDoesNotCountAsRaceProgress()
    {
        var previousPosition = Vector3.Zero;
        var recoveredPosition = new Vector3(0, 0, 40);

        Assert.Multiple(() =>
        {
            Assert.That(AiState.CalculatePhysicsForwardProgress(recoveredPosition, previousPosition,
                Vector3.UnitZ, recoveryCount: 1, previousRecoveryCount: 0), Is.Zero);
            Assert.That(AiState.CalculatePhysicsForwardProgress(recoveredPosition, previousPosition,
                Vector3.UnitZ, recoveryCount: 1, previousRecoveryCount: 1), Is.EqualTo(40));
        });
    }

    [TestCase(0.1f, 1f, 1.1f)]
    [TestCase(10f, 1f, 1.25f)]
    [TestCase(-10f, 1f, 0.75f)]
    [TestCase(10f, 0f, 0f)]
    [TestCase(10f, -1f, 0f)]
    public void SplineCorrectionIsBoundedByForwardTravel(float error, float travel, float expected)
    {
        Assert.That(AiState.CalculatePhysicsForwardProgress(Vector3.UnitZ * travel, Vector3.Zero,
            Vector3.UnitZ, 0, 0, error), Is.EqualTo(expected).Within(0.0001f));
    }

    [Test]
    public void MidRaceTakeoverReplacesBotWithFreshHumanResult()
    {
        var results = new Dictionary<byte, EntryCarResult>
        {
            [0] = Result("Leader", laps: 1, total: 100_000),
            [2] = Result("Bot 2", laps: 2, total: 190_000)
        };
        var human = Result("Late driver", laps: 0, total: 0);

        var leaderLaps = RaceParticipantPolicy.ReplaceParticipant(results, 2, human);
        var packetRows = SessionManager.BuildClassificationLaps(results, SessionType.Race);

        Assert.Multiple(() =>
        {
            Assert.That(results[2], Is.SameAs(human));
            Assert.That(results[2].NumLaps, Is.Zero);
            Assert.That(leaderLaps, Is.EqualTo(1));
            Assert.That(results[0].RacePos, Is.Zero);
            Assert.That(results[2].RacePos, Is.EqualTo(1));
            Assert.That(packetRows.Single(row => row.SessionId == 2).NumLaps, Is.Zero);
            Assert.That(RaceParticipantPolicy.HasUnfinishedActiveParticipant([(true, results[2])]), Is.True);
        });
    }

    [Test]
    public void ClassificationOrdersFinishersBeforeDnfThenByProgress()
    {
        var results = new Dictionary<byte, EntryCarResult>
        {
            [0] = Result("Human", laps: 3, total: 300_000),
            [1] = Result("Bot 1", laps: 3, total: 295_000),
            [2] = Result("DNF", laps: 2, total: 200_000, dnf: true)
        };

        Assert.That(RaceParticipantPolicy.OrderClassification(results).Select(x => x.Key), Is.EqualTo(new byte[] { 1, 0, 2 }));
    }

    [Test]
    public void RaceControlStopMarksOnlyUnfinishedParticipantsDnf()
    {
        var finished = Result("Finished", laps: 3, total: 300_000);
        finished.HasCompletedLastLap = true;
        var running = Result("Running", laps: 2, total: 200_000);
        var alreadyDnf = Result("DNF", laps: 1, total: 100_000, dnf: true);
        var results = new Dictionary<byte, EntryCarResult>
        {
            [0] = finished,
            [1] = running,
            [2] = alreadyDnf,
        };

        SessionManager.MarkUnfinishedParticipantsDnf(results);

        Assert.Multiple(() =>
        {
            Assert.That(finished.IsDnf, Is.False);
            Assert.That(running.IsDnf, Is.True);
            Assert.That(alreadyDnf.IsDnf, Is.True);
        });
    }

    [Test]
    public void SpectatorsAreExcludedFromClassificationAndDnfHandling()
    {
        var leader = Result("Leader", laps: 2, total: 120_000);
        var follower = Result("Follower", laps: 1, total: 70_000);
        var spectator = Result("Camera", laps: 0, total: 0);
        spectator.IsSpectator = true;
        var results = new Dictionary<byte, EntryCarResult>
        {
            [0] = leader,
            [1] = spectator,
            [2] = follower,
        };

        var leaderLaps = RaceParticipantPolicy.RefreshClassification(results);
        var packetRows = SessionManager.BuildClassificationLaps(results, SessionType.Race);
        SessionManager.MarkUnfinishedParticipantsDnf(results);

        Assert.Multiple(() =>
        {
            Assert.That(leaderLaps, Is.EqualTo(2));
            Assert.That(RaceParticipantPolicy.OrderClassification(results).Select(result => result.Key),
                Is.EqualTo(new byte[] { 0, 2 }));
            Assert.That(packetRows.Select(row => row.SessionId), Is.EqualTo(new byte[] { 0, 2 }));
            Assert.That(spectator.RacePos, Is.EqualTo(byte.MaxValue));
            Assert.That(spectator.IsDnf, Is.False);
            Assert.That(RaceParticipantPolicy.HasUnfinishedActiveParticipant([(true, spectator)]), Is.False);
        });
    }

    [Test]
    public void RaceCompletionWaitsForActiveHumanAndBotButNotDnf()
    {
        var finished = Result("Finished", 3, 300_000);
        finished.HasCompletedLastLap = true;
        var racing = Result("Bot", 2, 200_000);
        var dnf = Result("Disconnected", 1, 100_000, dnf: true);

        Assert.Multiple(() =>
        {
            Assert.That(RaceParticipantPolicy.HasUnfinishedActiveParticipant([(true, finished), (true, racing)]), Is.True);
            Assert.That(RaceParticipantPolicy.HasUnfinishedActiveParticipant([(true, finished), (true, dnf)]), Is.False);
            Assert.That(RaceParticipantPolicy.HasUnfinishedActiveParticipant([(true, finished), (false, racing)]), Is.False);
        });
    }

    [Test]
    public void RaceDrivingMathBrakesFollowsOvertakesAndBoundsRecovery()
    {
        var slowCorner = RaceBotMath.CorneringSpeedSquared(20, 0.65f, 0.5f);
        var fastCorner = RaceBotMath.CorneringSpeedSquared(200, 0.65f, 0.5f);

        Assert.Multiple(() =>
        {
            Assert.That(slowCorner, Is.LessThan(fastCorner));
            Assert.That(RaceBotMath.FollowingTargetSpeed(30, 10, 3, 0.5f), Is.EqualTo(10));
            Assert.That(RaceBotMath.FollowingTargetSpeed(30, 10, 18, 0.5f), Is.GreaterThan(10));
            Assert.That(RaceBotMath.CornerBrakingDistance(30, 15, 8.5f),
                Is.EqualTo(51.3841f).Within(0.001f));
            float cornerLimit = 15;
            float approachLimit = RaceBotMath.CornerApproachSpeedLimit(cornerLimit, 50, 8.5f);
            Assert.That(approachLimit, Is.GreaterThan(cornerLimit));
            Assert.That(RaceBotMath.CornerBrakingDistance(approachLimit, cornerLimit, 8.5f),
                Is.EqualTo(50).Within(0.001f));
            Assert.That(RaceBotMath.ChooseOvertakeOffset(5, 1, 0.8f, 0), Is.LessThan(0));
            Assert.That(RaceBotMath.ChooseOvertakeOffset(1, 1, 0.8f, 0), Is.Zero);
            Assert.That(RaceBotMath.ChooseOvertakeOffset(5, 1, 0.1f, 0), Is.LessThan(-1.4f));
            Assert.That(RaceBotMath.BaseLaneOffset(4, 4, 0), Is.EqualTo(-1.2f));
            Assert.That(RaceBotMath.BaseLaneOffset(4, 4, 1), Is.EqualTo(1.2f));
            Assert.That(RaceBotMath.BaseLaneOffset(1, 1, 1), Is.Zero);
            Assert.That(RaceBotMath.RacingLineOffset(4, 4, 0, 90),
                Is.Not.EqualTo(RaceBotMath.RacingLineOffset(4, 4, 0, 0)));
            Assert.That(Math.Abs(RaceBotMath.RacingLineOffset(4, 4, 3, 101)
                                 - RaceBotMath.RacingLineOffset(4, 4, 3, 100)),
                Is.LessThan(0.02f), "line variation must be continuous rather than a lane jump");
            Assert.That(RaceBotMath.RacingLineOffset(1, 1, 1, 500), Is.Zero);
            Assert.That(RaceBotMath.GridPaceFactor(0.15f, 0, useFullPace: false), Is.EqualTo(0.85f));
            Assert.That(RaceBotMath.GridPaceFactor(0.15f, 1, useFullPace: false), Is.EqualTo(1));
            Assert.That(RaceBotMath.GridPaceFactor(0.15f, 4, useFullPace: false), Is.EqualTo(0.8875f).Within(1e-6f));
            Assert.That(RaceBotMath.GridPaceFactor(0.02f, 2, useFullPace: false), Is.EqualTo(0.99f));
            Assert.That(RaceBotMath.GridPaceFactor(0.15f, 0, useFullPace: true), Is.EqualTo(1));
            Assert.That(RaceBotMath.RacecraftValue(0.75f, 0, 3, 17), Is.EqualTo(0.75f));
            float variedRacecraft = RaceBotMath.RacecraftValue(0.75f, 20, 3, 17);
            float repeatedRacecraft = RaceBotMath.RacecraftValue(0.75f, 20, 3, 17);
            Assert.That(repeatedRacecraft, Is.EqualTo(variedRacecraft));
            Assert.That(variedRacecraft,
                Is.InRange(0.60f, 0.90f));
            Assert.That(variedRacecraft,
                Is.Not.EqualTo(RaceBotMath.RacecraftValue(0.75f, 20, 4, 17)));
            Assert.That(variedRacecraft,
                Is.Not.EqualTo(RaceBotMath.RacecraftValue(0.75f, 20, 3, 23)));
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0, 5, 5, false, false, 0),
                Is.EqualTo(-3.75f));
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0.65f, 5, 5, false, false, 0),
                Is.EqualTo(-3.15f).Within(1e-6f));
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0, 5, 5, true, false, 0),
                Is.EqualTo(3.75f));
            Assert.That(RaceBotMath.CommittedPassTarget(1.2f, true, 6, 6),
                Is.EqualTo(-2.6f).Within(1e-6f));
            Assert.That(RaceBotMath.CommittedPassTarget(1.2f, false, 6, 6),
                Is.EqualTo(4.75f), "a committed lane must remain inside the car-safe track bound");
            Assert.That(RaceBotMath.LimitPassCorridorWidth(20, 1), Is.EqualTo(6.75f),
                "bad or permissive spline widths must not send a racer far off the usable road");
            Assert.That(RaceBotMath.LimitPassCorridorWidth(4, 1), Is.EqualTo(4));
            Assert.That(RaceBotMath.IsPracticalPassTarget(0, 6.5f, 10), Is.True);
            Assert.That(RaceBotMath.IsPracticalPassTarget(0, 6.6f, 10), Is.False,
                "a moving pass should wait for a usable corridor instead of crossing the track");
            Assert.That(RaceBotMath.IsPracticalPassTarget(0, 5, 0), Is.True,
                "a stopped car must remain passable even when only a wide escape route exists");
            Assert.That(RaceBotMath.HasPassTargetClearance(-3.2f, 0.2f, 10), Is.False);
            Assert.That(RaceBotMath.HasPassTargetClearance(4.0f, 0.2f, 10), Is.True);
            Assert.That(RaceBotMath.HasPassTargetClearance(-3.2f, 0.2f, 0), Is.True,
                "stopped-car escape must accept the best available safe corridor");
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0, 4, 4, false, false, 0),
                Is.EqualTo(-2.75f).Within(1e-6f),
                "a normal-width car should use a narrow but physically safe passing lane");
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0, 1, 1, false, false, 0), Is.Null);
            Assert.That(RaceBotMath.PassingTargetSpeed(20, 30, 20, 0.5f), Is.EqualTo(25f));
            Assert.That(RaceBotMath.PassingTargetSpeed(20, 21, 20, 1), Is.EqualTo(23.52f).Within(1e-5f));
            Assert.That(RaceBotMath.YieldingTargetSpeed(30, 20, 12, 0),
                Is.EqualTo(19.6f).Within(1e-5f));
            Assert.That(RaceBotMath.YieldingTargetSpeed(30, 20, 12, 1),
                Is.EqualTo(20).Within(1e-5f));
            Assert.That(RaceBotMath.YieldingTargetSpeed(9, 20, 20, 0), Is.EqualTo(9));
            Assert.That(RaceBotMath.YieldingTargetSpeed(30, 2, 2, 0), Is.EqualTo(2.45f).Within(1e-5f));
            Assert.That(RaceBotMath.PassingCornerSpeedLimit(20, 30, 0), Is.EqualTo(20f));
            Assert.That(RaceBotMath.PassingCornerSpeedLimit(20, 30, 1), Is.EqualTo(20.4f).Within(0.001f));
            Assert.That(RaceBotMath.PassingCornerSpeedLimit(4, 30, 0), Is.EqualTo(10));
            Assert.That(RaceBotMath.PassingCornerSpeedLimit(float.PositiveInfinity, 30, 0), Is.EqualTo(30f));
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 19, 12, 0.1f), Is.True);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 19, 20, 0.1f), Is.True);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 19, 25, 0.1f), Is.False);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 25, 20, 0.1f), Is.False);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 0, 0.9f, 0.1f), Is.False);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 0, 2, 0.1f), Is.True,
                "an already-close follower must still escape around a stationary race obstacle");
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 0, 3.4f, 0.1f), Is.True);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 0, 3.6f, 0.1f), Is.True,
                "a stopped bot must remain passable after the follower has braked close");
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 5, 7.9f, 0.1f), Is.False);
            Assert.That(RaceBotMath.ShouldAttemptPass(20, 0, 8.1f, 0.1f), Is.True);
            Assert.That(RaceBotMath.ShouldAttemptPass(0, 0, 4, 0.1f), Is.True,
                "a stopped queue must not deadlock the pass planner");
            float stoppedClearance = RaceBotMath.RequiredPassSeparation(0.9f, 0.85f,
                stoppedObstacle: true);
            Assert.That(stoppedClearance, Is.EqualTo(2.1f).Within(1e-6f),
                "a stopped-car pass should use collider widths instead of a fixed four-metre lane");
            Assert.That(RaceBotMath.RequiredPassSeparation(1.5f, 1.5f,
                stoppedObstacle: true), Is.EqualTo(3.1f).Within(1e-6f),
                "wide cars must not have their required clearance capped");
            float golfMovingClearance = RaceBotMath.RequiredPassSeparation(1.08f, 1.08f,
                stoppedObstacle: false);
            Assert.That(golfMovingClearance, Is.EqualTo(2.51f).Within(1e-6f));
            Assert.That(RaceBotMath.PassTrackEdgeReserveMeters(0), Is.EqualTo(0.35f));
            Assert.That(RaceBotMath.PassTrackEdgeReserveMeters(40), Is.EqualTo(0.8f));
            Assert.That(RaceBotMath.MaximumPredictivePassCenterOffsetMeters(0),
                Is.EqualTo(4.5f));
            Assert.That(RaceBotMath.MaximumPredictivePassCenterOffsetMeters(60),
                Is.EqualTo(3.8f),
                "GT-speed prediction must not select the unreliable outer track edge");
            Assert.That(RaceBotMath.ChoosePassTarget(0, -0.37f, 4.85f, 3.65f,
                    false, false, 0, golfMovingClearance, 1.08f),
                Is.EqualTo(2.4f).Within(1e-6f),
                "a Golf-sized racer must be able to pass in the measured Shuto corridor");
            Assert.That(RaceBotMath.ChoosePassTarget(0, -0.37f, 4.85f, 3.65f,
                    false, false, 0, golfMovingClearance, 1.08f, 0.8f),
                Is.EqualTo(-2.97f).Within(1e-6f),
                "a high-speed pass should reserve tracking room at the edge and use the safer side");
            Assert.That(RaceBotMath.ChoosePassTarget(0, 1.32f, 3, 3,
                    false, false, 0, stoppedClearance), Is.EqualTo(-1.75f).Within(1e-6f),
                "the narrow Battersea corridor must retain a legal escape lane");
            Assert.That(RaceBotMath.ChoosePassTarget(0, 0, 3, 3,
                    false, false, 0, 3.35f, 1.5f), Is.Null,
                "a wide car must reject a corridor that would put its own collider off track");
            Assert.That(RaceBotMath.PassAccelerationSeparation(stoppedClearance,
                stoppedObstacle: true), Is.EqualTo(2.25f).Within(1e-6f));
            Assert.That(RaceBotMath.PassLaneRearReservationDistance(0, 0), Is.EqualTo(4),
                "a stationary queue more than one car behind must not reserve the escape lane");
            Assert.That(RaceBotMath.PassLaneRearReservationDistance(0, 10), Is.EqualTo(15));
            Assert.That(RaceBotMath.IsInsidePassLaneReservation(-1, 4, 12,
                stoppedObstacle: true), Is.False,
                "the nearest racer owns the stopped-car escape corridor ahead of trailing cars");
            Assert.That(RaceBotMath.IsInsidePassLaneReservation(-1, 4, 12,
                stoppedObstacle: false), Is.True);
            Assert.That(RaceBotMath.IsInsidePassLaneReservation(13, 4, 12,
                stoppedObstacle: true), Is.True);
            Assert.That(RaceBotMath.CommittedPassApproachSpeed(0, 3), Is.EqualTo(4));
            Assert.That(RaceBotMath.CommittedPassApproachSpeed(0, 4), Is.EqualTo(4.55f).Within(1e-6f));
            Assert.That(RaceBotMath.CommittedPassApproachSpeed(0, 23), Is.EqualTo(14));
            Assert.That(RaceBotMath.CommittedPassApproachSpeed(8, 7), Is.EqualTo(8));
            Assert.That(RaceBotMath.HasPassAccelerationClearance(2.74f), Is.False);
            Assert.That(RaceBotMath.HasPassAccelerationClearance(2.75f), Is.True);
            Assert.That(RaceBotMath.ShouldResetPassAccelerationClearance(2.54f), Is.True);
            Assert.That(RaceBotMath.ShouldResetPassAccelerationClearance(2.55f), Is.False);
            Assert.That(RaceBotMath.HasSustainedPassAccelerationClearance(2.75f, 1_000, 2_999), Is.False);
            Assert.That(RaceBotMath.HasSustainedPassAccelerationClearance(2.75f, 1_000, 3_000), Is.True);
            Assert.That(RaceBotMath.FollowingDecisionDistance(20, 15, 0.1f),
                Is.LessThan(RaceBotMath.FollowingDecisionDistance(20, 0, 0.1f)));
            Assert.That(RaceBotMath.PassAttemptDistance(20, 0, 0.1f),
                Is.GreaterThan(RaceBotMath.PassAttemptDistance(20, 19, 0.1f)));
            Assert.That(RaceBotMath.PredictivePassHorizonSeconds(50, 0, 1),
                Is.EqualTo(4).Within(1e-6f));
            Assert.That(RaceBotMath.ShouldUsePredictiveCorridorPlanner(18, 7), Is.False,
                "a moving-car pass retains the stable racing selector");
            Assert.That(RaceBotMath.ShouldUsePredictiveCorridorPlanner(10, 9), Is.False,
                "ordinary moving-car passes retain the stable racing selector");
            Assert.That(RaceBotMath.ShouldUsePredictiveCorridorPlanner(50, 0), Is.True,
                "a stopped car must always be detected predictively at closing speed");
            Assert.That(RaceBotMath.PassAttemptDistance(50, 0, 1),
                Is.EqualTo(RaceBotMath.MaximumPredictivePassPlanningDistanceMeters),
                "a GT-speed bot must see a stopped car several seconds before impact");
            Assert.That(RaceBotMath.PassAttemptDistance(40, 20, 0.5f),
                Is.EqualTo(35),
                "ordinary moving-car passes retain the proven trigger distance");
            var predictiveCorridors = RaceBotMath.BuildPredictivePassCorridors(0,
                5, 5, 1, 0.5f, -2.5f, 2.5f, 0);
            Assert.That(predictiveCorridors.Length, Is.GreaterThanOrEqualTo(4));
            Assert.That(predictiveCorridors.All(offset => offset <= -2.5f
                                                           || offset >= 2.5f), Is.True);
            Assert.That(predictiveCorridors.All(offset => offset >= -3.5f
                                                           && offset <= 3.5f), Is.True,
                "candidate centres must keep the complete collider inside the track");
            Assert.That(RaceBotMath.PredictiveCorridorInteractionCost(50,
                    20, 0, 0, 1.5f, 0, 0, 4, 4, 2.5f, 3),
                Is.EqualTo(float.PositiveInfinity),
                "a corridor that still overlaps the stopped car at interception is blocked");
            Assert.That(RaceBotMath.PredictiveCorridorInteractionCost(50,
                    20, 0, 0, 3.2f, 0, 0, 4, 4, 2.5f, 3),
                Is.LessThan(float.PositiveInfinity),
                "a corridor that clears laterally before interception remains usable");
            Assert.That(RaceBotMath.PredictiveCorridorInteractionCost(-5,
                    20, 30, 3, 3, 3, 3, 4, 4, 2.5f, 3),
                Is.EqualTo(float.PositiveInfinity),
                "a faster car approaching from behind reserves the predicted corridor");
            Assert.That(RaceBotMath.CanAttemptPass(SessionType.Race, 4_999, 1_000), Is.False);
            Assert.That(RaceBotMath.CanAttemptPass(SessionType.Race, 5_000, 1_000), Is.True);
            Assert.That(RaceBotMath.CanAttemptPass(SessionType.Practice, 3_999, 0), Is.False,
                "practice bots must settle before treating the starting field as stopped obstacles");
            Assert.That(RaceBotMath.CanAttemptPass(SessionType.Practice, 4_000, 0), Is.True);
            var stoppedQueueTargets = RaceBotMath.ChooseStoppedObstaclePassTargets(0,
                -1, 1, 5, 5, 1, false, false, 0);
            Assert.That(stoppedQueueTargets.Primary, Is.EqualTo(-2.6f).Within(1e-6f));
            Assert.That(stoppedQueueTargets.Alternate, Is.EqualTo(2.6f).Within(1e-6f));
            var constrainedQueueTargets = RaceBotMath.ChooseStoppedObstaclePassTargets(0,
                -1, 1, 3.9f, 3.9f, 1, false, false, 0);
            Assert.That(constrainedQueueTargets.Primary, Is.EqualTo(-2.6f).Within(1e-6f),
                "a narrow but usable corridor should retain a bounded collision buffer");
            var narrowQueueTargets = RaceBotMath.ChooseStoppedObstaclePassTargets(0,
                -1.2f, 1.2f, 3, 3, 1.4f, false, false, 0);
            Assert.That(narrowQueueTargets.Primary, Is.Null,
                "a queue envelope that fills a narrow road must not produce an off-track pass");
            var offRoadQueueTargets = RaceBotMath.ChooseStoppedObstaclePassTargets(0,
                10, 13, 1.5f, 6.75f, 1, false, false, 0);
            Assert.That(offRoadQueueTargets.Primary, Is.Null,
                "an off-road obstacle must not pull its pursuer beyond the usable corridor");
            Assert.That(RaceBotMath.AdvanceStoppedPassLaneOffset(0, 2, 0, 1),
                Is.GreaterThan(0), "the planned path must still move aside after a bot has braked");
            Assert.That(RaceBotMath.CanAttemptPassPair(2, 2, 89_999, 90_000), Is.False);
            Assert.That(RaceBotMath.CanAttemptPassPair(2, 2, 90_000, 90_000), Is.True);
            Assert.That(RaceBotMath.CanAttemptPassPair(2, 1, 1, 60_000), Is.True,
                "pair cooldown must not block a different opponent");
            Assert.That(RaceBotMath.OvertakeCommitMilliseconds(0), Is.GreaterThan(
                RaceBotMath.OvertakeCommitMilliseconds(1)));
            Assert.That(RaceBotMath.OvertakeCommitMilliseconds(0.5f, 30), Is.GreaterThan(
                RaceBotMath.OvertakeCommitMilliseconds(0.5f, 5)));
            Assert.That(RaceBotMath.ShouldExtendPass(5, 15, 10, 0.5f, 0), Is.True);
            Assert.That(RaceBotMath.ShouldExtendPass(5, 10, 15, 0.5f, 0), Is.True,
                "a safe pass must survive a temporary corner-speed disadvantage");
            Assert.That(RaceBotMath.ShouldExtendPass(50, 15, 10, 0.5f, 0), Is.True);
            Assert.That(RaceBotMath.ShouldExtendPass(65, 15, 10, 0.5f, 0), Is.False);
            Assert.That(RaceBotMath.ShouldExtendPass(5, 15, 10, 0.5f,
                RaceBotMath.MaximumPassExtensions), Is.False);
            Assert.That(RaceBotMath.HasCompletedPass(false, 18, -17, 3), Is.False,
                "contact or ordering alone must not count as a pass");
            Assert.That(RaceBotMath.HasCompletedPass(true, 18, -17, 3), Is.True);
            Assert.That(RaceBotMath.HasCompletedPass(true, 18, -17, 7), Is.False);
            Assert.That(RaceBotMath.HasCompletedPass(true, 25, -17, 3), Is.False);
            Assert.That(RaceBotMath.HasCompletedStoppedPass(true, -20.1f, 2.5f, 2.4f), Is.True,
                "a stopped-car pass must not time out merely because the target is now over 20 m behind");
            Assert.That(RaceBotMath.HasCompletedStoppedPass(false, -20.1f, 2.3f, 2.4f), Is.True);
            Assert.That(RaceBotMath.HasCompletedStoppedPass(false, -20.1f, 1.5f, 2.4f), Is.False);
            Assert.That(RaceBotMath.ShouldStopAfterReportedCollision(AiBehaviorMode.Traffic), Is.True);
            Assert.That(RaceBotMath.ShouldStopAfterReportedCollision(AiBehaviorMode.Race), Is.False,
                "a human collision packet must not stop a race bot");
            Assert.That(RaceBotMath.CongestionCrawlTargetSpeed(0, 0),
                Is.EqualTo(RaceBotMath.CongestionCrawlSpeedMetersPerSecond),
                "a blocked race queue must retain bounded forward drive instead of commanding zero");
            Assert.That(RaceBotMath.CongestionCrawlTargetSpeed(4, 20), Is.EqualTo(5));
            Assert.That(RaceBotMath.CongestionCrawlTargetSpeed(0, 0, 8),
                Is.GreaterThan(RaceBotMath.CongestionCrawlTargetSpeed(0, 0, 1)),
                "a dense race pack must apply bounded forward pressure instead of settling into a traffic queue");
            Assert.That(RaceBotMath.ShouldAbandonBlockedPass(1), Is.False);
            Assert.That(RaceBotMath.ShouldAbandonBlockedPass(2), Is.True,
                "a stopped-car pass gets one alternate route and one reverse attempt");
            Assert.That(RaceBotMath.CanUseFieldDeadlockRecovery(true, AiBehaviorMode.Race,
                RaceControlBotControlMode.Automatic), Is.True);
            Assert.That(RaceBotMath.CanUseFieldDeadlockRecovery(true, AiBehaviorMode.Race,
                RaceControlBotControlMode.Stopped), Is.False,
                "the field watchdog must never override an explicit STOP command");
            Assert.That(RaceBotMath.CanUseFieldDeadlockRecovery(true, AiBehaviorMode.Race,
                RaceControlBotControlMode.Manual), Is.False,
                "the field watchdog must never take control from a manual takeover");
            Assert.That(RaceBotMath.IsReciprocalPass(7, 7), Is.True);
            Assert.That(RaceBotMath.IsReciprocalPass(7, 12), Is.False);
            Assert.That(RaceBotMath.StoppedPassReservationsConflict(8, [8, 9], true, -3,
                9, [8, 9], true, -2.8f, 2.5f), Is.True,
                "two racers must not reserve the same side of one stopped cluster");
            Assert.That(RaceBotMath.StoppedPassReservationsConflict(8, [8, 9], true, -3,
                9, [8, 9], false, 3, 2.5f), Is.False,
                "opposite, separated escape corridors can be used concurrently");
            Assert.That(RaceBotMath.StoppedPassReservationsConflict(8, [8], true, -3,
                12, [12], true, -3, 2.5f), Is.False,
                "independent stopped clusters must not reserve each other's track");
            Assert.That(RaceBotMath.IsFieldStalled(3, 3, 0), Is.False,
                "a small local incident must not invoke field-wide teleport recovery");
            Assert.That(RaceBotMath.IsFieldStalled(8, 6, 0.5f), Is.True);
            Assert.That(RaceBotMath.IsFieldStalled(8, 6, 1), Is.False);
            Assert.That(RaceBotMath.IsFieldDeadlocked(8, 8, 0.1f, 5_999), Is.False);
            Assert.That(RaceBotMath.IsFieldDeadlocked(8, 8, 0.1f, 6_000), Is.True);
            Assert.That(RaceBotMath.IsRaceBotImmobilized(0.2f, 7_999), Is.False);
            Assert.That(RaceBotMath.IsRaceBotImmobilized(0.2f, 8_000), Is.True);
            Assert.That(RaceBotMath.IsRaceBotImmobilized(0.3f, 12_000), Is.False);
            Assert.That(RaceBotMath.YieldingTargetSpeed(20, 0, 5, 0.5f),
                Is.GreaterThanOrEqualTo(2.4f),
                "race yielding must not preserve a near-zero speed and deadlock both cars");
        });
    }

    [Test]
    public void VehicleProfilesProduceDifferentAccelerationAndBoundedTopSpeeds()
    {
        var cityCar = Profile("city", 715, 33.6f, 135, 19.5f, 6300);
        var sportsCar = Profile("sports", 1200, 177.5f, 248, 7.4f, 7250);

        float citySpeed = SimulateAcceleration(cityCar, 10);
        float sportsSpeed = SimulateAcceleration(sportsCar, 10);
        float cityLongRunSpeed = SimulateAcceleration(cityCar, 120);

        Assert.Multiple(() =>
        {
            Assert.That(sportsSpeed, Is.GreaterThan(citySpeed + 8), "per-model profiles must change bot pace");
            Assert.That(cityLongRunSpeed, Is.LessThanOrEqualTo(cityCar.TopSpeedMs + 0.01f));
            Assert.That(cityLongRunSpeed, Is.GreaterThan(cityCar.TopSpeedMs * 0.9f));
        });
    }

    [Test]
    public void VehicleDynamicsBrakesWithoutOvershootAndReportsChangingGears()
    {
        var profile = Profile("test", 1200, 150, 240, 7, 7000);
        var step = RaceBotVehicleDynamics.Step(30, 10, 5, profile);
        var lowSpeed = RaceBotVehicleDynamics.GetTelemetry(5, profile);
        var highSpeed = RaceBotVehicleDynamics.GetTelemetry(60, profile);

        Assert.Multiple(() =>
        {
            Assert.That(step.SpeedMetersPerSecond, Is.EqualTo(10));
            Assert.That(step.AccelerationMetersPerSecondSquared, Is.Zero);
            Assert.That(highSpeed.ProtocolGear, Is.GreaterThan(lowSpeed.ProtocolGear));
            Assert.That(lowSpeed.EngineRpm, Is.InRange((ushort)profile.EngineIdleRpm, (ushort)profile.EngineMaxRpm));
            Assert.That(highSpeed.EngineRpm, Is.InRange((ushort)profile.EngineIdleRpm, (ushort)profile.EngineMaxRpm));
        });
    }

    [Test]
    public void GridLaunchBuildsAndHoldsRevsBeforeTheClutchTakesLoad()
    {
        var profile = new RaceBotVehicleProfile
        {
            EngineIdleRpm = 7800, EngineMaxRpm = 18000, UpshiftRpm = 17900, ZeroToHundredSeconds = 1.873f
        };
        int At(long milliseconds) => RaceBotVehicleDynamics.GetLaunchRpm(profile, milliseconds, 42);
        int held = At(0);
        Assert.Multiple(() =>
        {
            Assert.That(At(-3000), Is.EqualTo(7800));
            Assert.That(At(-2000), Is.InRange(7801, held - 1));
            Assert.That(held, Is.InRange(13000, 14000));
            Assert.That(At(-1000), Is.EqualTo(held));
            Assert.That(At(250), Is.EqualTo(held));
            Assert.That(At(1000), Is.InRange(7801, held - 1));
            Assert.That(At(2500), Is.InRange(7801, At(1000) - 1));
            Assert.That(At(3000), Is.EqualTo(7800), "a blocked car must not rev indefinitely");
            Assert.That(RaceBotVehicleDynamics.GetLaunchRpm(profile, 0, 200), Is.Not.EqualTo(held));
        });
    }

    [TestCase(150, 875, 500)]
    [TestCase(900, 7000, null)]
    [TestCase(4000, 13000, 11500)]
    public void GridLaunchUsesEachCarsUsableRevRange(int idle, int limiter, int? shift)
    {
        var profile = new RaceBotVehicleProfile
        {
            EngineIdleRpm = idle, EngineMaxRpm = limiter, UpshiftRpm = shift
        };
        int range = (shift ?? limiter) - idle;
        int launch = RaceBotVehicleDynamics.GetLaunchRpm(profile, 0, 0);
        Assert.That(launch, Is.EqualTo(idle + range * 0.54f).Within(0.5f));
    }

    [Test]
    public void FormulaCarTelemetryUsesRatiosAndAiShiftPointWithoutChangingPace()
    {
        var original = Profile("formula", 642, 574, 340, 1.873f, 7000);
        var profile = original with
        {
            EngineIdleRpm = 7800, EngineMaxRpm = 18000, UpshiftRpm = 17900, GearCount = 7,
            GearRpmPerKph = [147.24243f, 112.51771f, 93.32266f, 78.37175f, 69.49766f, 62.842083f, 57.874523f]
        };
        RaceBotVehicleTelemetry At(float kph, byte previous = 1) =>
            RaceBotVehicleDynamics.GetTelemetry(kph / 3.6f, profile, previous);

        Assert.Multiple(() =>
        {
            Assert.That(At(0, 8), Is.EqualTo(new RaceBotVehicleTelemetry(2, 7800)));
            Assert.That(At(100), Is.EqualTo(new RaceBotVehicleTelemetry(2, 14724)));
            Assert.That(At(121.5f).ProtocolGear, Is.EqualTo(2));
            Assert.That(At(121.6f), Is.EqualTo(new RaceBotVehicleTelemetry(3, 13682)));
            Assert.That(At(121.5f, 3).ProtocolGear, Is.EqualTo(3), "avoid hunting near the shift point");
            Assert.That(At(110, 3).ProtocolGear, Is.EqualTo(2));
            Assert.That(At(300).ProtocolGear, Is.EqualTo(8));
            Assert.That(At(340).EngineRpm, Is.EqualTo(18000));
            Assert.That(SimulateAcceleration(profile, 20), Is.EqualTo(SimulateAcceleration(original, 20)));
        });
    }

    [Test]
    public void VehicleDynamicsUsesPowerToWeightAboveLaunchSpeeds()
    {
        var lowPower = Profile("low-power", 1400, 80, 250, 7, 7000);
        var highPower = Profile("high-power", 1000, 300, 250, 7, 7000);

        var lowPowerStep = RaceBotVehicleDynamics.Step(40, lowPower.TopSpeedMs, 1, lowPower);
        var highPowerStep = RaceBotVehicleDynamics.Step(40, highPower.TopSpeedMs, 1, highPower);

        Assert.That(highPowerStep.SpeedMetersPerSecond,
            Is.GreaterThan(lowPowerStep.SpeedMetersPerSecond + 1));
    }

    [Test]
    public void VehicleDynamicsTracksReportedZeroToHundredTime()
    {
        var profile = Profile("reported-acceleration", 715, 33.6f, 135, 19.5f, 6300);
        float measuredSeconds = SimulateTimeToSpeed(profile, 100 / 3.6f);

        Assert.That(measuredSeconds, Is.EqualTo(profile.ZeroToHundredSeconds).Within(0.1f));
    }

    [Test]
    public void ClassificationPacketIncludesBotLapAndPositionsForEveryClient()
    {
        var results = new Dictionary<byte, EntryCarResult>
        {
            [0] = Result("Human", 1, 101_000),
            [1] = Result("Bot 1", 2, 199_000)
        };
        results[0].RacePos = 1;
        results[1].RacePos = 0;

        var packetRows = SessionManager.BuildClassificationLaps(results, SessionType.Race);

        Assert.Multiple(() =>
        {
            Assert.That(packetRows.Select(row => row.SessionId), Is.EqualTo(new byte[] { 1, 0 }));
            Assert.That(packetRows[0].NumLaps, Is.EqualTo(2));
            Assert.That(packetRows[0].LapTime, Is.EqualTo(199_000));
            Assert.That(packetRows[0].RacePos, Is.Zero);
        });
    }

    private static EntryCarResult Result(string name, uint laps, uint total, bool dnf = false)
        => new(1, name) { NumLaps = laps, TotalTime = total, IsDnf = dnf };

    private static RaceBotVehicleProfile Profile(string model, float massKg, float powerKw, float topSpeedKph,
        float zeroToHundredSeconds, int engineMaxRpm)
        => new()
        {
            Model = model,
            Source = "test",
            MassKg = massKg,
            PowerKw = powerKw,
            TopSpeedKph = topSpeedKph,
            ZeroToHundredSeconds = zeroToHundredSeconds,
            EngineMaxRpm = engineMaxRpm
        };

    private static float SimulateAcceleration(RaceBotVehicleProfile profile, float seconds)
    {
        float speed = 0;
        const float deltaSeconds = 1f / 60;
        for (int i = 0; i < seconds / deltaSeconds; i++)
        {
            speed = RaceBotVehicleDynamics.Step(speed, profile.TopSpeedMs, deltaSeconds, profile)
                .SpeedMetersPerSecond;
        }
        return speed;
    }

    private static float SimulateTimeToSpeed(RaceBotVehicleProfile profile, float targetSpeed)
    {
        float speed = 0;
        float elapsed = 0;
        const float deltaSeconds = 1f / 60;
        while (speed < targetSpeed && elapsed < 120)
        {
            speed = RaceBotVehicleDynamics.Step(speed, profile.TopSpeedMs, deltaSeconds, profile)
                .SpeedMetersPerSecond;
            elapsed += deltaSeconds;
        }
        return elapsed;
    }

    private static SplinePoint[] CreateClosedSpline(int count, float segmentLength)
    {
        var points = new SplinePoint[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = new SplinePoint
            {
                Id = i,
                Length = segmentLength,
                PreviousId = i == 0 ? count - 1 : i - 1,
                NextId = i == count - 1 ? 0 : i + 1
            };
        }
        return points;
    }
}
