using AssettoServer.RaceControl.Core.Content;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class AcContentCatalogCacheTests
{
    [Test]
    public void SaveAndLoad_RoundTripsCatalogForInstallation()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(8, true, "car_one", "car_two");
        string cars = Path.Combine(factory.AcRoot, "content", "cars");
        File.WriteAllText(Path.Combine(cars, "car_one", "ui", "ui_car.json"), """{"name":"Test GT","VERSION":"v1.2"}""");
        File.WriteAllText(Path.Combine(cars, "car_two", "ui", "ui_car.json"), """{"name":"Test GT","version":2.0}""");
        var expected = factory.Scan();
        var cache = new AcContentCatalogCache(Path.Combine(factory.DataRoot, "Cache", "Content"));

        cache.Save(factory.AcRoot, expected);
        var actual = cache.TryLoad(factory.AcRoot);

        Assert.That(actual, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(actual!.Cars.Select(car => car.Id), Is.EqualTo(expected.Cars.Select(car => car.Id)));
            Assert.That(actual.Cars.Select(car => car.PickerLabel),
                Is.EqualTo(new[] { "Test GT · v1.2 · car_one", "Test GT · 2.0 · car_two" }));
            Assert.That(actual.Tracks.Select(track => track.Key), Is.EqualTo(expected.Tracks.Select(track => track.Key)));
            Assert.That(actual.Tracks.Single().PitBoxes, Is.EqualTo(8));
            Assert.That(actual.Weather.Select(weather => weather.Id), Is.EqualTo(expected.Weather.Select(weather => weather.Id)));
            Assert.That(actual.ScannedAt, Is.EqualTo(expected.ScannedAt));
        });
    }

    [Test]
    public void Cache_IsScopedToAssettoCorsaRoot()
    {
        using var first = new TestContentFactory();
        using var second = new TestContentFactory();
        first.CreateInstallation(carIds: ["first_car"]);
        second.CreateInstallation(carIds: ["second_car"]);
        var cacheDirectory = Path.Combine(first.DataRoot, "Cache", "Content");
        var cache = new AcContentCatalogCache(cacheDirectory);

        cache.Save(first.AcRoot, first.Scan());

        Assert.That(cache.TryLoad(second.AcRoot), Is.Null);
        Assert.That(cache.GetCachePath(first.AcRoot), Is.Not.EqualTo(cache.GetCachePath(second.AcRoot)));
    }

    [Test]
    public void SaveAndLoad_FailedTrackPreflightUsesJsonNullForUnknownDistance()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(fastLane: false);
        var expected = factory.Scan();
        var cache = new AcContentCatalogCache(Path.Combine(factory.DataRoot, "Cache", "Content"));

        Assert.That(expected.Tracks.Single().RaceBotPreflight!.ClosureDistanceMeters, Is.Null);
        Assert.DoesNotThrow(() => cache.Save(factory.AcRoot, expected));

        var actual = cache.TryLoad(factory.AcRoot);
        Assert.Multiple(() =>
        {
            Assert.That(actual, Is.Not.Null);
            Assert.That(actual!.Tracks.Single().RaceBotPreflight!.ClosureDistanceMeters, Is.Null);
            Assert.That(actual.Tracks.Single().RaceBotPreflight!.Failure, Does.Contain("fast_lane.ai"));
        });
    }

    [Test]
    public void TryLoad_CorruptCacheFallsBackToScan()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation();
        var cache = new AcContentCatalogCache(Path.Combine(factory.DataRoot, "Cache", "Content"));
        Directory.CreateDirectory(Path.GetDirectoryName(cache.GetCachePath(factory.AcRoot))!);
        File.WriteAllText(cache.GetCachePath(factory.AcRoot), "not json");

        Assert.That(cache.TryLoad(factory.AcRoot), Is.Null);
    }
}
