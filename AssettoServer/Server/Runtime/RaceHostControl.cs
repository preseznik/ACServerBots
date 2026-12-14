using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Network.ClientMessages;
using AssettoServer.Network.Tcp;
using AssettoServer.Server.Ai;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Shared.Model;
using Serilog;

namespace AssettoServer.Server.Runtime;

internal sealed class RaceHostControl(ACServerConfiguration config, SessionManager sessions, EntryCarManager cars,
    bool hillclimb)
{
    private readonly bool _bots = config.Extra.EnableAi && config.Extra.AiParams.Behavior == AiBehaviorMode.Race;
    private readonly RaceTimingBoard _board = new(sessions, cars);
    private readonly Dictionary<byte, (float Skill, float Aggression)> _overrides = [];
    private RacecraftSettings _settings = RacecraftSettings.From(config.Extra.AiParams.Race);
    private SessionState? _session;
    private bool _waiting;
    private uint _revision;
    private long _nextCheck, _nextBroadcast;

    // Run alongside launcher commands, never on a socket callback or in a physics step.
    public void Update(long now)
    {
        if (now < _nextCheck || cars.ConnectedCars.IsEmpty) return;
        _nextCheck = now + 100;
        SyncSession();
        foreach (var car in cars.ConnectedCars.Values)
        {
            var client = car.Client;
            if (client == null) continue;
            var command = Interlocked.Exchange(ref client.PendingRaceCommand, null);
            if (command == null || !client.CanControlRace) continue;

            SyncSession();
            bool accepted = Apply(client, command);
            Log.Information("Race Control admin slot {Slot} requested action {Action}, accepted {Accepted}",
                client.SessionId, command.Action, accepted);
            if (accepted)
            {
                _revision++;
                _nextBroadcast = now;
            }
            SyncSession();
            if (client.CanControlRace) SendState(client, accepted ? command.Action : byte.MaxValue);
        }

        if (now < _nextBroadcast) return;
        _nextBroadcast = now + 1000;
        var viewers = cars.ConnectedCars.Values.Select(c => c.Client)
            .OfType<ACTcpClient>().Where(c => c.CanViewRace).ToArray();
        if (viewers.Length == 0) return;
        _board.Broadcast(_session!, viewers, AdminFlags);
        foreach (var client in viewers)
            if (client.CanControlRace) SendState(client, 0);
    }

    private void SyncSession()
    {
        if (_session == sessions.CurrentSession && _waiting == sessions.IsWaitingForRacePlayers) return;
        _session = sessions.CurrentSession;
        _waiting = sessions.IsWaitingForRacePlayers;
        if (_bots) _session.Pace ??= new RacePaceAdvisor();
        _revision++;
    }

    private byte AdminFlags(EntryCar car)
    {
        if (!car.AiControlled) return 0;
        var entry = config.EntryList.Cars[car.SessionId];
        byte flags = car.GetRaceControlMode() switch
        {
            RaceControlBotControlMode.Stopped => RaceRosterPacket.Stopped,
            RaceControlBotControlMode.Manual => RaceRosterPacket.Manual,
            _ => 0
        };
        if (entry.AiDifficulty is >= 0 and <= 1 || entry.AiAggression is >= 0 and <= 1)
            flags |= RaceRosterPacket.GridOverride;
        if (_overrides.ContainsKey(car.SessionId)) flags |= RaceRosterPacket.Tuned;
        return flags;
    }

    private void SendState(ACTcpClient client, byte reply)
    {
        var state = new RaceHostStatePacket
        {
            Revision = _revision,
            Session = (byte)_session!.Configuration.Type,
            Waiting = (byte)(_waiting ? 1 : 0),
            Bots = (byte)(_bots ? 1 : 0),
            Reply = reply,
            Skill = (byte)MathF.Round(_settings.Skill * 100),
            SkillVariance = (byte)MathF.Round(_settings.SkillVariance),
            Aggression = (byte)MathF.Round(_settings.Aggression * 100),
            AggressionVariance = (byte)MathF.Round(_settings.AggressionVariance),
            CanSkip = (byte)(sessions.CurrentSessionIndex + 1 < config.Sessions.Count ? 1 : 0),
            CanExtend = (byte)(_session.Configuration.CanExtend(hillclimb) && !_session.SessionOverFlag ? 1 : 0)
        };
        if (_session.Pace is { } pace && !client.EntryCar.IsSpectator)
        {
            state.OwnPace = pace.Pace(client.SessionId, client.RaceTicket);
            var bots = cars.EntryCars.Where(c => c.AiControlled && !c.IsSpectator && c.Client == null
                && c.GetRaceControlMode() == RaceControlBotControlMode.Automatic && !_overrides.ContainsKey(c.SessionId)
                && config.EntryList.Cars[c.SessionId].AiDifficulty is not (>= 0 and <= 1))
                .Select(c => (c.Model, Time: pace.Pace(c.SessionId, 0))).Where(c => c.Time > 0).ToArray();
            var matches = bots.Where(b => b.Model == client.EntryCar.Model).ToArray();
            state.SameModel = (byte)(matches.Length > 0 ? 1 : 0);
            var sample = matches.Length > 0 ? matches : bots;
            state.SampleBots = (byte)sample.Length;
            state.BotPace = RacePaceAdvisor.Median(sample.Select(b => b.Time).ToArray());
            state.Suggested = RacePaceAdvisor.Suggest(state.Skill, state.OwnPace, state.BotPace);
        }
        client.SendPacket(state);
    }

    internal static bool ValidMessage(string text) => !string.IsNullOrWhiteSpace(text)
        && Encoding.UTF8.GetByteCount(text) < 96 && !text.Any(char.IsControl);

    private bool Apply(ACTcpClient admin, RaceHostCommandPacket command)
    {
        if (command.Revision != _revision || _session == null || sessions.CurrentSession != _session) return false;
        switch (command.Action)
        {
            case RaceHostCommandPacket.Apply when _bots:
            case RaceHostCommandPacket.Reset when _bots:
                if (command.Skill > 100 || command.SkillVariance > 100
                    || command.Aggression > 100 || command.AggressionVariance > 100) return false;
                if (command.Action == RaceHostCommandPacket.Reset)
                {
                    _settings = RacecraftSettings.From(config.Extra.AiParams.Race);
                    _overrides.Clear();
                }
                else
                    _settings = new(command.Skill / 100f, command.SkillVariance,
                        command.Aggression / 100f, command.AggressionVariance);
                foreach (var car in cars.EntryCars)
                {
                    if (car.AiMode == AiMode.None || _overrides.ContainsKey(car.SessionId)) continue;
                    car.ConfigureRacecraft(_settings);
                    if (car.AiControlled) _session.Pace?.Reset(car.SessionId);
                }
                return true;
            case RaceHostCommandPacket.Skip or RaceHostCommandPacket.Restart or RaceHostCommandPacket.Extend
                or RaceHostCommandPacket.ForceStart:
                return sessions.TryHostTransition(_session, command.Action, hillclimb);
            case RaceHostCommandPacket.Announce when ValidMessage(command.Message):
                cars.BroadcastChat($"[Race Control] {command.Message.Trim()}");
                return true;
        }

        if (command.Target >= cars.EntryCars.Length) return false;
        var target = cars.EntryCars[command.Target];
        if (target.Client is { } driver)
        {
            if (driver == admin || driver.IsAdministrator || !driver.CanViewRace
                || driver.RaceTicket != command.Ticket) return false;
            switch (command.Action)
            {
                case RaceHostCommandPacket.Warn when ValidMessage(command.Message):
                    driver.SendChatMessage($"[Race Control] Warning: {command.Message.Trim()}");
                    return true;
                case RaceHostCommandPacket.Pit when !target.IsSpectator:
                    sessions.SendCurrentSession(driver);
                    driver.SendChatMessage("[Race Control] Returned to pits by an admin.");
                    _session.Pace?.Reset(target.SessionId);
                    return true;
                case RaceHostCommandPacket.Kick or RaceHostCommandPacket.Ban:
                    _ = RemoveDriver(admin, driver, command.Action == RaceHostCommandPacket.Ban);
                    return true;
            }
            return false;
        }

        if (!_bots || command.Ticket != 0 || !target.AiControlled || target.IsSpectator
            || target.GetRaceControlMode() == RaceControlBotControlMode.Manual
            || _session.Results?.GetValueOrDefault(target.SessionId)?.HasCompletedLastLap == true) return false;
        if (!ControlBot(target, command)) return false;
        _session.Pace?.Reset(target.SessionId);
        return true;
    }

    private bool ControlBot(EntryCar car, RaceHostCommandPacket command)
    {
        switch (command.Action)
        {
            case RaceHostCommandPacket.Tune when command.Skill <= 100 && command.Aggression <= 100:
                var tune = (command.Skill / 100f, command.Aggression / 100f);
                _overrides[car.SessionId] = tune;
                car.ConfigureRacecraft(_settings, tune);
                return true;
            case RaceHostCommandPacket.ClearTune:
                if (!_overrides.Remove(car.SessionId)) return false;
                car.ConfigureRacecraft(_settings);
                return true;
            case RaceHostCommandPacket.Stop:
                return car.TrySetRaceControlMode(RaceControlBotControlMode.Stopped);
            case RaceHostCommandPacket.Resume:
                return car.TrySetRaceControlMode(RaceControlBotControlMode.Automatic);
            case RaceHostCommandPacket.Recover:
                return car.GetRaceAiStateSnapshot() is { } state && state.Velocity.LengthSquared() < 9
                    && car.TryRecoverRaceDeadlock();
            case RaceHostCommandPacket.Retire when _session!.Configuration.Type == SessionType.Race
                && _session.SessionTimeMilliseconds > 0 && !_waiting:
                sessions.MarkParticipantDnf(car, car.AiName ?? "Bot");
                car.SetAiControl(false);
                return true;
            default:
                return false;
        }
    }

    private async Task RemoveDriver(ACTcpClient admin, ACTcpClient driver, bool ban)
    {
        try
        {
            if (ban) await cars.BanAsync(driver, admin: admin);
            else await cars.KickAsync(driver, admin: admin);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Race Control could not remove slot {Slot}", driver.SessionId);
            if (admin.CanControlRace) admin.SendChatMessage("[Race Control] Driver removal failed. Check server log.");
        }
    }
}
