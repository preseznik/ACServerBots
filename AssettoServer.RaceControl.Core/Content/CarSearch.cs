using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Core.Content;

public static class CarSearch
{
    public static IReadOnlyList<AcCar> Filter(IReadOnlyList<AcCar> cars, string search)
    {
        var terms = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
            return cars.ToArray();

        return cars.Where(car =>
        {
            var label = car.PickerLabel;
            return terms.All(term => label.Contains(term, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
    }
}
