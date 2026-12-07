using AssettoServer.Server;
using NUnit.Framework;

namespace AssettoServer.Tests;

public sealed class ExpectedRacePlayersTests
{
    [Test]
    public void ManualCountUsesDistinctReadyDriversInRacingSlots()
    {
        (ulong Guid, bool Spectator, bool Ready)[] players =
            [(1, false, true), (1, false, true), (2, false, false), (3, true, true), (0, false, true)];

        Assert.That(SessionManager.CountReadyRacePlayers(players, new HashSet<ulong>()), Is.EqualTo(1));
    }

    [Test]
    public void AReadyGuestCannotFillARegisteredDriversPlace()
    {
        var roster = new HashSet<ulong> { 1, 2 };
        (ulong Guid, bool Spectator, bool Ready)[] players = [(1, false, true), (2, false, false), (3, false, true)];

        Assert.That(SessionManager.CountReadyRacePlayers(players, roster), Is.EqualTo(1));
        players[1] = (2, false, true);
        Assert.That(SessionManager.CountReadyRacePlayers(players, roster), Is.EqualTo(2));
    }
}
