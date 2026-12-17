using AssettoServer.RaceControl.Core.Content;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

public sealed class CarSearchTests
{
    [Test]
    public void Filter_MatchesAllTermsAcrossTheCarLabel()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(carIds: ["gt_base", "gt_race"]);
        var cars = factory.Scan().Cars.Select(car => car with
        {
            Name = "Supreme", Brand = "Team Racing", Version = car.Id == "gt_base" ? "v1" : "v2"
        }).ToArray();

        Assert.That(CarSearch.Filter(cars, "  V2  team\tSUPREME gt_").Single().Id, Is.EqualTo("gt_race"));
        Assert.That(CarSearch.Filter(cars, "supreme gt_base v2"), Is.Empty);
    }

    [Test]
    public void Filter_ClearingSearchRestoresTheEntireCatalogInOrder()
    {
        using var factory = new TestContentFactory();
        factory.CreateInstallation(carIds: ["car_one", "car_two", "car_three"]);
        var cars = factory.Scan().Cars;
        var original = cars.ToArray();

        Assert.That(CarSearch.Filter(cars, "two").Single().Id, Is.EqualTo("car_two"));
        Assert.That(CarSearch.Filter(cars, "   "), Is.EqualTo(original));
    }
}
