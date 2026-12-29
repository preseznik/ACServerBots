namespace AssettoServer.RaceControl.Core.History;

internal static class Championship
{
    internal sealed record Standing(string Name, bool Bot, int Starts, int Wins, int Podiums, long Points);

    internal static Standing[] Calculate(IEnumerable<HistoryRun> runs, int[] points, bool rankBots)
    {
        // Count each driver once per race, even after a slot change. Shared cars credit each driver.
        return runs.Where(r => r.Kind == "Race" && r.Status == "finished")
            .OrderByDescending(r => r.Started)
            .SelectMany(run => run.Entries.SelectMany(car => car.Drivers
                .Where(driver => rankBots || !driver.Bot)
                .Select(driver => new { driver, place = car.Finished && !car.Dnf && car.Position > 0
                    ? car.Position : int.MaxValue }))
                .OrderBy(x => x.place).DistinctBy(x => x.driver.Key))
            .GroupBy(x => x.driver.Key)
            .Select(group => new Standing(group.First().driver.Name, group.First().driver.Bot,
                group.Count(), group.Count(x => x.place == 1), group.Count(x => x.place <= 3),
                group.Sum(x => x.place <= points.Length ? (long)points[x.place - 1] : 0L)))
            .OrderByDescending(x => x.Points).ThenByDescending(x => x.Wins).ThenByDescending(x => x.Podiums)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
