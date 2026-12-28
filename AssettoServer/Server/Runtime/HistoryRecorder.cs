using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using AssettoServer.Network.Tcp;
using AssettoServer.RaceControl.Core.History;
using AssettoServer.Shared.Model;
using Serilog;

namespace AssettoServer.Server.Runtime;

// Track stints against the actual result object. Replacing a bot starts a new result,
// whereas a team handover continues the same result with a different driver.
internal sealed class HistorySession(string season, string title, string track, string layout,
    double metres, SessionType kind, HistoryOptions options)
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly Dictionary<EntryCarResult, Car> _cars = new();
    private sealed record Car(int Slot, string Model, int Grid)
    {
        internal readonly Dictionary<string, Driver> Drivers = new();
    }
    private sealed class Driver(string key, string name, bool bot)
    {
        internal readonly List<uint> Times = new();
        internal int Completed;
        internal bool Disconnected;
        internal bool IsBot => bot;
        internal HistoryDriver Copy() => new(key, name, bot, Disconnected, Completed, Times.ToArray());
    }

    internal void Drive(EntryCarResult result, int slot, string model, int grid, string key, string name,
        bool bot, uint lap = 0, bool clean = true)
    {
        if (result.IsSpectator) return;
        if (!_cars.TryGetValue(result, out var car)) _cars[result] = car = new(slot, model, grid);
        if (!car.Drivers.TryGetValue(key, out var driver))
            car.Drivers[key] = driver = new Driver(key, name, bot);
        if (lap == 0 || lap >= 999999999) return;
        driver.Completed++;
        if ((clean || !options.CleanOnly) && (kind switch
            {
                SessionType.Practice => options.Practice,
                SessionType.Qualifying => options.Qualifying,
                SessionType.Race => options.Race,
                _ => false
            }))
            driver.Times.Add(lap);
    }

    internal void Disconnected(int slot, string key)
    {
        foreach (var (result, car) in _cars)
        {
            if (result.HasCompletedLastLap && !result.IsDnf) continue;
            if (car.Slot == slot && car.Drivers.TryGetValue(key, out var driver)) driver.Disconnected = true;
        }
    }

    internal HistoryRun? Capture(string status, Func<int, EntryCarResult, bool> current)
    {
        if (!options.Enabled || _cars.Count == 0) return null;
        var humans = _cars.Values.SelectMany(c => c.Drivers).Where(d => !d.Value.IsBot).Select(d => d.Key).Distinct().Count();
        if (options.HumanOnly && humans < options.MinimumHumans) return null;
        var entries = new List<HistoryEntry>();
        foreach (var (r, car) in _cars)
        {
            bool replaced = !current(car.Slot, r);
            bool finished = !replaced && r.HasCompletedLastLap && !r.IsDnf;
            var drivers = car.Drivers.Values.Select(d => d.Copy()).ToArray();
            if (replaced && r.NumLaps == 0 && drivers.All(d => d.Bot)) continue;
            if (kind != SessionType.Race && drivers.All(d => d.Times.Length == 0)) continue;
            entries.Add(new(car.Slot, car.Model, r.Team, car.Grid, replaced ? 0 : (int)r.RacePos + 1,
                r.NumLaps, r.TotalTime, finished, r.IsDnf || replaced || (!finished && status == "finished"), drivers));
        }
        if (!entries.Any(e => e.Laps > 0 || e.Drivers.Any(d => d.Times.Length > 0))) return null;
        return new(_id, season, _started, title, track, layout, kind.ToString(), status, metres, entries.ToArray());
    }
}

internal sealed class HistoryRecorder
{
    private readonly HistoryConfig _config;
    private readonly string _track, _layout, _title;
    private readonly double _metres;
    private readonly object _gate = new();
    private SessionState? _session;
    private long _start;
    private Dictionary<int, int> _grid = new();
    private HistorySession? _run;
    private string? _published;
    private readonly Channel<object> _queue = Channel.CreateBounded<object>(4096);
    private readonly Task _writer;

    internal static HistoryRecorder? Open(string title, string track, string layout, double metres)
    {
        string? path = Environment.GetEnvironmentVariable(HistoryDatabase.Variable);
        if (!File.Exists(path)) return null;
        try
        {
            using var db = new HistoryDatabase(path);
            var config = db.Config;
            db.Prune(config.Options.RetentionDays);
            return config.Options.Enabled || config.Options.Chat ? new(path, config, title, track, layout, metres) : null;
        }
        catch (Exception e) { Log.Warning(e, "Could not open optional history"); return null; }
    }

    internal HistoryRecorder(string path, HistoryConfig config, string title, string track, string layout, double metres)
    {
        _config = config;
        _title = title;
        _track = track;
        _layout = layout;
        _metres = metres;
        _writer = Task.Run(async () =>
        {
            using var db = new HistoryDatabase(path);
            var nextPrune = DateTimeOffset.UtcNow.AddHours(1);
            await foreach (var record in _queue.Reader.ReadAllAsync())
            {
                try
                {
                    if (record is HistoryRun run) db.Save(run);
                    else db.Save((HistoryChat)record);
                    if (DateTimeOffset.UtcNow >= nextPrune)
                    {
                        db.Prune(config.Options.RetentionDays);
                        nextPrune = DateTimeOffset.UtcNow.AddHours(1);
                    }
                }
                catch (Exception e) { Log.Warning(e, "Could not save history record"); }
            }
        });
    }

    internal void Chat(string? sender, string text)
    {
        if (!_config.Options.Chat || string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('/')) return;
        _queue.Writer.TryWrite(new HistoryChat(DateTimeOffset.UtcNow, _config.Season, _track, sender ?? "Server", text));
    }

    private static string Key(ACTcpClient client) => (client.SteamVerified ? "steam:" : "lan:") + client.Guid;

    internal void Disconnect(ACTcpClient client, EventArgs _)
    {
        lock (_gate) _run?.Disconnected(client.SessionId, Key(client));
    }

    internal void Lap(SessionState session, EntryCar car, uint time, bool clean)
    {
        lock (_gate)
        {
            if (_session != session || _start != session.StartTimeMilliseconds || _run == null) return;
            ObserveCar(session, car, time, clean);
            _published = null;
        }
    }

    private void ObserveCar(SessionState session, EntryCar car, uint lap, bool clean)
    {
        if (car.IsSpectator || session.Results == null || !session.Results.TryGetValue(car.SessionId, out var result)) return;
        int grid = _grid.GetValueOrDefault(car.SessionId);
        if (car.AiControlled)
        {
            if (lap > 0 || result.NumLaps > 0 || session.Configuration.Type == SessionType.Race && (result.Guid >> 63) != 0)
                _run!.Drive(result, car.SessionId, car.Model, grid, $"bot:{car.Model}:{car.SessionId}",
                    car.AiName ?? result.Name, true, lap, clean);
        }
        else if (car.Client is { IsConnected: true, HasSentFirstUpdate: true, ChecksumStatus: ChecksumStatus.Succeeded } driver
            && (lap != 0 || car.Status.Velocity.LengthSquared() > 1))
            _run!.Drive(result, car.SessionId, car.Model, grid, Key(driver), driver.Name ?? result.Name, false, lap, clean);
    }

    internal void Observe(SessionState session, EntryCar[] cars, long now, string phase)
    {
        if (!_config.Options.Enabled) return;
        lock (_gate)
        {
            if (_session != session || _start != session.StartTimeMilliseconds)
            {
                Publish("ended");
                _session = session;
                _start = session.StartTimeMilliseconds;
                _published = null;
                _run = null;
            }
            if (now < _start || session.Configuration.Type == SessionType.Booking || session.Results == null) return;
            if (_run == null)
            {
                _grid = session.Grid?.Select((car, index) => ((int)car.SessionId, index))
                    .ToDictionary(x => x.Item1, x => x.index + 1) ?? new();
                _run = new(_config.Season, _title, _track, _layout, _metres, session.Configuration.Type, _config.Options);
            }
            foreach (var car in cars) ObserveCar(session, car, 0, true);
            if (phase is "finished" or "stopped" && phase != _published) Publish(phase);
        }
    }

    private void Publish(string status)
    {
        if (_run == null || _session == null) return;
        if (_session.HasSentRaceOverPacket) status = "finished";
        else if (_session.IsStoppedByRaceControl) status = "stopped";
        if (_run.Capture(status, (slot, result) => _session.Results?.GetValueOrDefault((byte)slot) == result) is { } run)
            _queue.Writer.TryWrite(run);
        _published = status;
    }

    internal async Task CloseAsync()
    {
        lock (_gate) Publish("server_stopped");
        _queue.Writer.TryComplete();
        try { await _writer; }
        catch (Exception e) { Log.Warning(e, "Could not finish saving history"); }
    }
}
