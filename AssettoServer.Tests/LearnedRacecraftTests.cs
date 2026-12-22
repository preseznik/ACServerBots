using AssettoServer.Server.Ai;
using AssettoServer.Server.Ai.Physics;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.RaceSimulation;
using AssettoServer.Shared.Model;
using Car = AssettoServer.Server.RaceSimulation.RacecraftMetrics.Car;

namespace AssettoServer.Tests;

public sealed class LearnedRacecraftTests
{
    [Test]
    public void ClassicIsTheServerDefault() =>
        Assert.That(new RaceAiParams().DriverModel, Is.EqualTo(RaceDriverModel.Classic));

    [TestCase(0f, 30, -0.9f, true)]
    [TestCase(0f, 30, -1, false)]
    [TestCase(0.25f, 20.1f, -2, false)]
    [TestCase(0.25f, 20, -2, true)]
    [TestCase(0.35f, 10.5f, 4, true)]
    [TestCase(0.35f, 10.6f, 4, false)]
    [TestCase(0.35f, 10, -5, false)]
    [TestCase(0.35f, 4, 0, true)]
    public void TightBendsRequireReachableOverlapOnEitherSide(float turn, float gap, float closing, bool allowed)
    {
        Assert.That(AiState.HasAttackWindow(turn, gap, closing), Is.EqualTo(allowed));
        Assert.That(AiState.HasAttackWindow(-turn, gap, closing), Is.EqualTo(allowed));
    }

    [TestCase(-15, true, -6)]
    [TestCase(10, true, 6.5f)]
    [TestCase(36, true, 12)]
    [TestCase(90, true, 30)]
    [TestCase(90, false, 12)]
    public void OnlyPredictableTrafficAllowsFasterClosingAtLongRange(float space, bool predictable, float expected) =>
        Assert.That(AiState.ClosingLimit(space, predictable), Is.EqualTo(expected).Within(1e-5f));

    [TestCase(0.83f, 8.43f, 3.97f, 4.23f, true)]  // Monza, 4.02 seconds after the start
    [TestCase(1.57f, 6.67f, 4.38f, 3.95f, false)] // The preceding decision
    [TestCase(4.5f, 8, 3.5f, 4, false)]
    [TestCase(0.5f, 8, 3.5f, -4, false)]
    [TestCase(0.5f, 8, 3.5f, 0, false)]
    [TestCase(0.5f, 0, 3.5f, 4, false)]
    public void GridMergeNeedsBothLongitudinalAndLateralConvergence(
        float clearance, float closing, float side, float across, bool expected)
    {
        const float brake = 17.65f;
        const float separation = RaceBotMath.MinimumPassingSeparationMeters;
        Assert.That(AiState.GridPathsConverge(clearance, closing, side, separation, across, brake), Is.EqualTo(expected));
        Assert.That(AiState.GridPathsConverge(clearance, closing, -side, separation, -across, brake), Is.EqualTo(expected));
    }

    [TestCase(4, -0.5f, -1, -1.5f)]
    [TestCase(1, -0.5f, -1, -2)]
    [TestCase(1, 0, 0, -1.5f)]
    [TestCase(1, 3.24f, 8, -2)]
    [TestCase(1, 3.25f, 8, -1.5f)]
    [TestCase(-0.47f, 12.69f, 7.6f, -1.5f)]
    public void AnUnpavedMergeKeepsSpaceForActualAndImminentOverlap(
        float center, float clearance, float closingSpeed, float expected)
    {
        Assert.That(AiState.LimitMergeReservation(-3, center, 3, clearance, closingSpeed), Is.EqualTo(expected));
        Assert.That(AiState.LimitMergeReservation(3, -center, -3, clearance, closingSpeed), Is.EqualTo(-expected));
    }

    [TestCase(6, 8, -1.3f, -1.3f)] // Still braking in the current lane
    [TestCase(6, 8, -2f, -1.5f)]   // Can move back towards the line
    [TestCase(6, 8, 1f, -1.5f)]    // On the other side
    [TestCase(6, -1, -1f, -1.5f)]  // No longer closing
    [TestCase(3, 8, -1.3f, -2.75f)]
    [TestCase(-1, -1, -1.3f, -2.75f)]
    public void BrakingBesideAnUnpavedLanePreservesMandatoryClearance(
        float clearance, float closing, float offset, float expected)
    {
        Assert.That(AiState.LimitMergeReservation(-3, 0, 2.75f, clearance, closing, offset), Is.EqualTo(expected));
        Assert.That(AiState.LimitMergeReservation(3, 0, -2.75f, clearance, closing, -offset), Is.EqualTo(-expected));
    }

    [TestCase(0.9f, 0.9f, false)]
    [TestCase(1.14f, 1f, false)]
    [TestCase(1.15f, 1f, true)]
    [TestCase(1.15f, 1.1f, false)]
    public void AttackLeavesRoomForTheCarOnTheRacingLine(float narrowSide, float halfWidth, bool allowed)
    {
        Assert.That(AiState.HasRoomToAttack(narrowSide, 8, halfWidth), Is.EqualTo(allowed));
        Assert.That(AiState.HasRoomToAttack(8, narrowSide, halfWidth), Is.EqualTo(allowed));
    }

    [TestCase(0f, 3.1f, 3.1f)]
    [TestCase(1f, 2.8f, 2.8f)]
    [TestCase(3.65f, 0.6f, 3.65f)]
    [TestCase(0f, 0f, 0f)]
    public void SurfaceChecksCoverThePassAndTheReturnToLine(float planned, float physical, float expected)
    {
        Assert.That(AiState.PassSurfaceOffset(planned, physical), Is.EqualTo(expected));
        Assert.That(AiState.PassSurfaceOffset(-planned, -physical), Is.EqualTo(-expected));
    }

    [TestCase(-85.3f, -85.3f, true)]
    [TestCase(188f, 188.25f, true)]
    [TestCase(188f, 188.44f, false)]
    [TestCase(188f, 187.7f, false)]
    [TestCase(188f, float.NaN, false)]
    public void PassingLaneRejectsBanksAndDropsRelativeToTheRoad(float line, float edge, bool allowed) =>
        Assert.That(RaceBotPhysicsWorld.HasSafePassElevation(line, edge), Is.EqualTo(allowed));

    [TestCase(0.1f, 0, true)]
    [TestCase(2, 0, false)]
    [TestCase(0, 0.1f, false)]
    public void StoppedGridCarIsVisibleBeforeItsFirstSuspensionUpdate(float height, float cooldown, bool visible)
    {
        Assert.That(RaceBotPhysicsWorld.IsRaceObstacleEligible(0, height, cooldown, stoppedByHost: true),
            Is.EqualTo(visible));
    }

    private sealed class InvalidPolicy : IRacecraftPolicy
    {
        public int Calls;
        public int Decide(ReadOnlySpan<float> input, int legalActions)
        {
            Calls++;
            return 9;
        }
    }

    [Test]
    public void IllegalActionDisablesTheSharedDriverForAllBots()
    {
        var policy = new InvalidPolicy();
        var driver = new RacecraftDriver(policy);
        var input = new float[RacecraftDriver.Inputs];
        Assert.That(driver.TryDecide(input, 1, out _), Is.False);
        Assert.That(driver.Failure, Does.Contain("masked"));
        Assert.That(driver.TryDecide(input, 1 << 9, out _), Is.False);
        Assert.That(policy.Calls, Is.EqualTo(1));
    }

    [Test]
    public void InvalidStateCannotReachTheActor()
    {
        var policy = new InvalidPolicy();
        var driver = new RacecraftDriver(policy);
        var input = new float[RacecraftDriver.Inputs];
        input[15] = float.NaN;
        Assert.That(driver.TryDecide(input, 1, out _), Is.False);
        Assert.That(policy.Calls, Is.Zero);
    }

    [TestCase(-0.4f, 15)]
    [TestCase(0.4f, 18)]
    public void DefenceRespondsToTheChallengerOnAnOpenStraight(float rearOffset, int expected)
    {
        // Same 22 m gap and 5 m/s closing speed. Only the challenger's side changes.
        float[] input =
        [
            0.5f, 0.9f, 0.5f, 0.73f, 0, 0, 0.9f, 1,
            0, 0.6f, 0.6f, 0, 0, 0.6f, 0.6f, 0, 0, 0.6f, 0.6f, 0,
            1, 0, 0, 0, 0.22f, 0.2f, rearOffset, 0.4f, -0.6f, 0.6f, 0, 0,
            1, 0, 0, 0, 0, 0, 0, 0
        ];
        var actor = RacecraftNetwork.LoadEmbedded();
        int mask = 1 | (1 << 15) | (1 << 18);
        Assert.That(actor.Decide(input, mask), Is.EqualTo(expected));
        Assert.That(actor.Decide(input, mask & ~(1 << expected)), Is.Not.EqualTo(expected));
    }

    // Independent PyTorch forward pass over the frozen actor on torch.linspace(-1, 1, 40).
    [Test]
    public void EmbeddedActorMatchesTorchLogits()
    {
        using var resource = typeof(RacecraftNetwork).Assembly.GetManifestResourceStream("racecraft.magione.v2")!;
        Assert.That(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(resource)),
            Is.EqualTo("6B26FC1F1C66CED95F3BB997CE73FED9BCA9D8B0646020D978D63ED46AB3B3CF"));
        var input = Enumerable.Range(0, RacecraftDriver.Inputs)
            .Select(i => -1f + 2f * i / (RacecraftDriver.Inputs - 1)).ToArray();
        float[] expected =
        [
            -2.35380936f, -0.270274878f, -0.149077952f, 0.282291085f,
            -0.000137587762f, 0.00202415138f, -2.14584517f, -0.0116461618f,
            -0.00495216809f, -2.73244214f, 0.453431129f, 0.667779922f,
            -1.52391279f, 1.08332300f, -0.0439027920f, -1.814681053f,
            0.2688535452f, 0.3900504708f, -1.158009171f, 0.9255253673f,
            1.046722174f, 4.86836529f, -0.898883164f, 2.93179345f,
        ];
        var actual = new float[RacecraftDriver.Actions];
        RacecraftNetwork.LoadEmbedded().Evaluate(input, actual);
        Assert.That(actual, Is.EqualTo(expected).Within(0.0001f));
    }

    [Test]
    public void ActorHonoursEveryIndividualMaskAndRejectsDamage()
    {
        var actor = RacecraftNetwork.LoadEmbedded();
        var input = new float[RacecraftDriver.Inputs];
        for (int action = 0; action < RacecraftDriver.Actions; action++)
        {
            Assert.That(actor.Decide(input, 1 << action), Is.EqualTo(action));
            Assert.That(RacecraftDriver.Allowed(RacecraftDriver.NormalBraking, action),
                Is.EqualTo(action % RacecraftDriver.BrakeOptions == 0));
        }
        using var resource = typeof(RacecraftNetwork).Assembly.GetManifestResourceStream("racecraft.magione.v2")!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        var corrupt = bytes.ToArray();
        corrupt[70] ^= 1;
        Assert.Throws<InvalidDataException>(() => new RacecraftNetwork(new MemoryStream(corrupt)));
        Assert.Throws<InvalidDataException>(() => new RacecraftNetwork(new MemoryStream(corrupt[..87])));
    }

    [Test]
    public void PairIncidentsDebouncePersistentManifoldsAndCountBothDrivers()
    {
        var metrics = new RacecraftMetrics();
        Car[] field = [new(0, 0, 0, 15, 0), new(1, 2, 1, 16, 0), new(2, 8, 0, 15, 0)];
        foreach (var now in new[] { 0, 50, 80, 200, 709 })
            metrics.Observe(now, 300, field, (a, b) => a == 0 && b == 1 ? now : 0);
        Assert.Multiple(() =>
        {
            Assert.That(metrics.Incidents, Is.EqualTo(2));
            Assert.That(metrics.For(0).Contacts, Is.EqualTo(2));
            Assert.That(metrics.For(1).Contacts, Is.EqualTo(2));
            Assert.That(metrics.For(2).Contacts, Is.Zero);
        });
    }

    [TestCase("clean", 1)]
    [TestCase("recovery", 0)]
    [TestCase("contact", 0)]
    [TestCase("third car", 0)]
    [TestCase("squeeze", 0)]
    [TestCase("shortcut", 0)]
    [TestCase("teleport", 0)]
    [TestCase("brief", 0)]
    public void CleanPassRequiresAnUninterruptedExchangeAcrossTheStartLine(string condition, int expected)
    {
        var metrics = new RacecraftMetrics();
        for (int tick = 0; tick <= 40; tick++)
        {
            var leader = new Car(0, (295 + tick * 2) % 300, 0, 20, condition == "recovery" && tick >= 7 ? 1 : 0);
            float progress = 285 + tick * 2 + Math.Min(tick, 26);
            if (condition == "brief" && tick == 34) progress--;
            if (condition == "teleport" && tick >= 7) progress += 18;
            var challenger = new Car(1, progress % 300, condition == "squeeze" ? 2 : 3.5f, 30, 0,
                condition == "shortcut" && tick == 13);
            metrics.Observe(tick * 100, 300, [leader, challenger, new Car(2, 120, 0, 0, 0)],
                (a, b) => tick >= 15 && (condition == "contact" && b == 1
                    || condition == "third car" && a == 1 && b == 2) ? 5 : 0);
            if (tick < 36) Assert.That(metrics.For(1).CleanPasses, Is.Zero);
        }
        Assert.That(metrics.For(1).CleanPasses, Is.EqualTo(expected));
    }

    [Test]
    public void LappingASlowerCarIsNotAPositionExchange()
    {
        var metrics = new RacecraftMetrics();
        for (int tick = 0; tick <= 360; tick++)
            metrics.Observe(tick * 100, 300, [new Car(0, (12 + tick * 3) % 300, 0, 30, 0),
                new Car(1, tick * 2 % 300, 3.5f, 20, 0)], (_, _) => 0);
        Assert.That(metrics.For(0).CleanPasses, Is.Zero);
        Assert.That(metrics.For(0).Meters, Is.EqualTo(1080));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public void ClosingAtTwelveSecondsKeepsTheSameAttackAndItsContactHistory(bool collision, int passes)
    {
        var metrics = new RacecraftMetrics();
        for (int tick = 0; tick <= 181; tick++)
        {
            // Accelerate at 11.5 s, draw level at 13.9 s, hold 16 m from 17.1 s.
            int closing = Math.Max(0, tick - 115);
            metrics.Observe(tick * 100, 900, [new Car(0, 12 + tick * 2, 0, 20, 0),
                new Car(1, tick * 2 + closing * 0.5f, 3, closing > 0 ? 25 : 20, 0)],
                (_, _) => collision && tick >= 100 ? 1 : 0);
            if (tick < 181) Assert.That(metrics.For(1).CleanPasses, Is.Zero);
        }
        Assert.That(metrics.For(0).LegalDefences, Is.Zero);
        Assert.That(metrics.For(1).Attacks, Is.EqualTo(1));
        Assert.That(metrics.For(1).CleanPasses, Is.EqualTo(passes));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public void DefenceRequiresARealChallengeAndHoldingPositionCleanly(bool collision, int expected)
    {
        var metrics = new RacecraftMetrics();
        for (int tick = 0; tick <= 125; tick++)
            metrics.Observe(tick * 100, 900, [new Car(0, 12 + tick * 2, 0, 20, 0),
                new Car(1, tick * 2, 0, 20, 0)], (_, _) => collision && tick >= 55 ? 1 : 0);
        Assert.That(metrics.For(0).Challenges, Is.EqualTo(1));
        Assert.That(metrics.For(0).LegalDefences, Is.EqualTo(expected));
        Assert.That(metrics.For(1).CleanPasses, Is.Zero);
    }

    [Test]
    public void MomentaryClearanceWhileRacingSideBySideDoesNotEndABattle()
    {
        var metrics = new RacecraftMetrics();
        for (int tick = 0; tick <= 130; tick++)
        {
            float gap = tick < 120 ? 4.9f : 5.1f;
            metrics.Observe(tick * 100, 900, [new Car(0, gap + tick * 2, 0, 20, 0),
                new Car(1, tick * 2, 3, 20, 0)], (_, _) => 0);
            if (tick < 130) Assert.That(metrics.For(0).LegalDefences, Is.Zero);
        }
        Assert.That(metrics.For(0).LegalDefences, Is.EqualTo(1));
    }
}
