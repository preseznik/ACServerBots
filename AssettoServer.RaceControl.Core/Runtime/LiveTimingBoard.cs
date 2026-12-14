using System.Collections.ObjectModel;
using System.ComponentModel;

namespace AssettoServer.RaceControl.Core.Runtime;

public sealed class LiveTimingRow(int position, LiveRaceCar car) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Position => position;
    public int SessionId => car.SessionId;
    public string Driver => car.Name;
    public bool IsBot => car.IsBot;
    public uint Laps => car.Lap;
    public string Last => RaceResultsReport.FormatLapTime(car.LastLapMilliseconds);
    public string Best => RaceResultsReport.FormatLapTime(car.BestLapMilliseconds);
    public string Current => car.IsDnf ? "DNF" : car.HasFinished ? "FIN"
        : RaceResultsReport.FormatLapTime(car.CurrentLapMilliseconds);

    internal void Update(LiveRaceCar next)
    {
        // Most frames only advance the clock. Keep each row and its mouse target in place.
        bool sameLap = car.SessionId == next.SessionId && car.Name == next.Name && car.IsBot == next.IsBot
            && car.Lap == next.Lap && car.LastLapMilliseconds == next.LastLapMilliseconds
            && car.BestLapMilliseconds == next.BestLapMilliseconds;
        bool clockChanged = car.CurrentLapMilliseconds != next.CurrentLapMilliseconds ||
            car.IsDnf != next.IsDnf || car.HasFinished != next.HasFinished;
        car = next;
        if (!sameLap || clockChanged)
            PropertyChanged?.Invoke(this, new(sameLap ? nameof(Current) : string.Empty));
    }
}

public sealed class LiveTimingBoard
{
    public ObservableCollection<LiveTimingRow> Rows { get; } = [];
    private readonly HashSet<int> _behindStart = [];
    private long? _startTime;

    public void Update(LiveRaceSnapshot? snapshot)
    {
        if (snapshot == null || snapshot.IsFps)
        {
            if (Rows.Count != 0) Rows.Clear();
            _behindStart.Clear();
            _startTime = null;
            return;
        }

        var session = snapshot.Session;
        bool race = session.Type.Equals("Race", StringComparison.OrdinalIgnoreCase);
        var active = snapshot.Cars.Where(car => car.IsActive).ToArray();
        if (_startTime != session.StartTimeMilliseconds || session.Phase == "countdown")
        {
            _startTime = session.StartTimeMilliseconds;
            _behindStart.Clear();
            // The rear of a standing grid sits near 100% of the previous lap.
            if (race && session.Phase == "countdown")
                foreach (var car in active.Where(car => car.NormalizedPosition > 0.5f))
                    _behindStart.Add(car.SessionId);
        }

        foreach (var car in active)
            if (car.Lap > 0 || car.NormalizedPosition <= 0.5f)
                _behindStart.Remove(car.SessionId);

        var order = !race
            ? active.OrderBy(car => car.BestLapMilliseconds is 0 or >= 999_999_999 ? uint.MaxValue : car.BestLapMilliseconds)
            : session.Phase == "countdown"
                ? active.OrderBy(car => car.GridPosition)
                : active.OrderBy(car => car.IsDnf).ThenByDescending(car => car.Lap)
                    .ThenByDescending(car => car.HasFinished)
                    .ThenByDescending(car => car.HasFinished || car.IsDnf ? 0
                        : car.NormalizedPosition - (_behindStart.Contains(car.SessionId) ? 1 : 0))
                    .ThenBy(car => car.RacePosition);

        int index = 0;
        foreach (var car in order.ThenBy(car => car.SessionId))
        {
            // Keep the map label and the selected-car panel in sync with the timing tower.
            car.RacePosition = index + 1;
            if (index == Rows.Count) Rows.Add(new(index + 1, car));
            else Rows[index].Update(car);
            index++;
        }
        while (Rows.Count > index) Rows.RemoveAt(Rows.Count - 1);
    }
}
