using System;
using System.Collections.Generic;
using System.Linq;
using AssettoServer.Network.ClientMessages;
using AssettoServer.Network.Tcp;
using AssettoServer.Shared.Model;

namespace AssettoServer.Server.Runtime;

internal sealed class RaceTimingBoard(SessionManager sessions, EntryCarManager cars)
{
    private readonly HashSet<byte> _behindStart = [];
    private SessionState? _session;
    private uint _frame;

    private record Row(EntryCar Car, EntryCarResult Result, double Progress);

    private Row[] Standings(SessionState session, bool countdown)
    {
        if (_session != session || countdown) _behindStart.Clear();
        _session = session;
        var rows = new List<Row>();
        foreach (var car in cars.EntryCars)
        {
            var result = session.Results?.GetValueOrDefault(car.SessionId);
            if (car.Client == null && !car.AiControlled && result?.IsDnf != true) continue;
            double progress = car.GetRaceAiStateSnapshot()?.LapProgress ?? car.Status.NormalizedPosition;
            // Keep the rear of a standing grid behind the line until each car crosses it.
            if (countdown && progress > 0.5) _behindStart.Add(car.SessionId);
            if (progress <= 0.5 || result?.NumLaps > 0) _behindStart.Remove(car.SessionId);
            rows.Add(new(car, result ?? new EntryCarResult(null), progress - (_behindStart.Contains(car.SessionId) ? 1 : 0)));
        }

        var ordered = rows.OrderBy(r => r.Car.IsSpectator || r.Car.Client is { HasSentFirstUpdate: false });
        if (session.Configuration.Type != SessionType.Race)
            return ordered.ThenBy(r => r.Result.BestLap is 0 or >= 999999999 ? uint.MaxValue : r.Result.BestLap).ToArray();
        if (countdown && session.Grid != null)
        {
            var grid = session.Grid.Select((c, i) => (c.SessionId, i)).ToDictionary(c => c.SessionId, c => c.i);
            return ordered.ThenBy(r => grid.GetValueOrDefault(r.Car.SessionId, int.MaxValue)).ToArray();
        }
        return ordered.ThenBy(r => r.Result.IsDnf).ThenByDescending(r => r.Result.NumLaps)
            .ThenByDescending(r => r.Result.HasCompletedLastLap)
            .ThenByDescending(r => r.Result.HasCompletedLastLap ? 0 : r.Progress)
            .ThenBy(r => r.Result.RacePos).ToArray();
    }

    // One snapshot shared by all viewers. Administrative fields never enter a public packet.
    public void Broadcast(SessionState session, ACTcpClient[] viewers, Func<EntryCar, byte> adminFlags)
    {
        var config = session.Configuration;
        long time = session.SessionTimeMilliseconds;
        byte phase = sessions.IsWaitingForRacePlayers ? RaceTimingPacket.Waiting
            : session.HasSentRaceOverPacket || session.IsStoppedByRaceControl || session.EndTimeMilliseconds != 0
                ? RaceTimingPacket.Over
            : time < 0 ? RaceTimingPacket.Countdown
            : config.Infinite ? RaceTimingPacket.Unlimited : RaceTimingPacket.Running;
        var rows = Standings(session, phase == RaceTimingPacket.Countdown);
        var ready = sessions.RequiredRacePlayers > 0 ? sessions.CountReadyRacePlayers()
            : viewers.Count(c => !c.EntryCar.IsSpectator);
        bool hasAdmin = viewers.Any(c => c.CanControlRace);
        _frame++;
        for (int offset = 0; offset < Math.Max(1, rows.Length); offset += RaceTimingPacket.Capacity)
        {
            var page = new RaceTimingPacket
            {
                Frame = _frame, Offset = (byte)offset, Total = (byte)rows.Length,
                Count = (byte)Math.Min(rows.Length - offset, RaceTimingPacket.Capacity),
                Phase = phase, Session = (byte)config.Type, LapLimit = (ushort)config.Laps,
                LeaderLap = (ushort)session.LeaderLapCount,
                Seconds = (uint)(((time < 0 ? -time : session.TimeLeftMilliseconds) + 999) / 1000),
                Connected = (byte)cars.ConnectedCars.Count, Ready = (byte)ready, Required = (byte)sessions.RequiredRacePlayers
            };
            var roster = hasAdmin ? new RaceRosterPacket { Frame = _frame, Offset = page.Offset, Count = page.Count } : null;
            for (int i = 0; i < page.Count; i++)
            {
                var (car, result, _) = rows[offset + i];
                var client = car.Client;
                page.Slots[i] = car.SessionId;
                if (car.AiControlled) page.Flags[i] |= RaceTimingPacket.Bot;
                if (result.IsDnf) page.Flags[i] |= RaceTimingPacket.Dnf;
                else if (result.HasCompletedLastLap) page.Flags[i] |= RaceTimingPacket.Finished;
                if (car.IsSpectator) page.Flags[i] |= RaceTimingPacket.Spectator;
                if (client is { HasSentFirstUpdate: false }) page.Flags[i] |= RaceTimingPacket.Loading;
                page.Laps[i] = (ushort)result.NumLaps;
                page.Last[i] = result.LastLap;
                page.Best[i] = result.BestLap;
                page.Elapsed[i] = result.TotalTime;
                if (roster == null) continue;
                roster.Tickets[i] = client?.RaceTicket ?? 0;
                roster.Flags[i] = adminFlags(car);
                if (client?.IsAdministrator == true) roster.Flags[i] |= RaceRosterPacket.Protected;
                roster.Skill[i] = (byte)MathF.Round(car.RaceDifficulty * 100);
                roster.Aggression[i] = (byte)MathF.Round(car.RaceAggression * 100);
                roster.Ping[i] = car.Ping;
            }
            foreach (var viewer in viewers)
            {
                if (!viewer.CanViewRace) continue;
                viewer.SendPacket(page);
                if (roster != null && viewer.CanControlRace) viewer.SendPacket(roster);
            }
        }
    }
}
