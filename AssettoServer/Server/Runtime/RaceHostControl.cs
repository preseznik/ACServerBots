using System;
using System.Threading;
using AssettoServer.Network.ClientMessages;
using AssettoServer.Server.Ai;
using AssettoServer.Server.Configuration.Extra;
using Serilog;

namespace AssettoServer.Server.Runtime;

internal sealed class RaceHostControl(ACExtraConfiguration config, SessionManager sessions, EntryCarManager cars)
{
    private readonly bool _bots = config.EnableAi && config.AiParams.Behavior == AiBehaviorMode.Race;
    private RacecraftSettings _settings = RacecraftSettings.From(config.AiParams.Race);
    private SessionState? _session;
    private uint _revision;
    private long _nextCheck, _nextBroadcast;

    // Run alongside launcher commands, never on a socket callback or in a physics step.
    public void Update(long now)
    {
        if (now < _nextCheck) return;
        _nextCheck = now + 100;
        bool broadcast = now >= _nextBroadcast;
        if (broadcast) _nextBroadcast = now + 1000;

        foreach (var car in cars.ConnectedCars.Values)
        {
            var client = car.Client;
            if (client == null) continue;
            var command = Interlocked.Exchange(ref client.PendingRaceCommand, null);
            if ((!broadcast && command == null) || !client.CanControlRace) continue;

            SyncSession();
            byte reply = 0;
            if (command != null)
            {
                bool accepted = Apply(command);
                reply = accepted ? command.Action : byte.MaxValue;
                Log.Information("Race Control admin slot {Slot} requested action {Action}, accepted {Accepted}",
                    client.SessionId, command.Action, accepted);
                SyncSession();
            }
            client.SendPacket(new RaceHostStatePacket
            {
                Revision = _revision,
                Session = (byte)_session!.Configuration.Type,
                Waiting = (byte)(sessions.IsWaitingForRacePlayers ? 1 : 0),
                Bots = (byte)(_bots ? 1 : 0),
                Reply = reply,
                Skill = (byte)MathF.Round(_settings.Skill * 100),
                SkillVariance = (byte)MathF.Round(_settings.SkillVariance),
                Aggression = (byte)MathF.Round(_settings.Aggression * 100),
                AggressionVariance = (byte)MathF.Round(_settings.AggressionVariance)
            });
        }
    }

    private void SyncSession()
    {
        if (_session == sessions.CurrentSession) return;
        _session = sessions.CurrentSession;
        _revision++;
    }

    private bool Apply(RaceHostCommandPacket command)
    {
        // A delayed click must not skip the following session or restart the new race twice.
        if (command.Revision != _revision || _session == null) return false;
        switch (command.Action)
        {
            case RaceHostCommandPacket.Apply when _bots:
                if (command.Skill > 100 || command.SkillVariance > 100
                    || command.Aggression > 100 || command.AggressionVariance > 100) return false;
                _settings = new(command.Skill / 100f, command.SkillVariance,
                    command.Aggression / 100f, command.AggressionVariance);
                foreach (var car in cars.EntryCars)
                    if (car.AiMode != AiMode.None)
                        car.ConfigureRacecraft(_settings);
                _revision++;
                return true;
            case RaceHostCommandPacket.Skip:
            case RaceHostCommandPacket.Restart:
                return sessions.TryHostTransition(_session, command.Action == RaceHostCommandPacket.Restart);
            default:
                return false;
        }
    }
}
