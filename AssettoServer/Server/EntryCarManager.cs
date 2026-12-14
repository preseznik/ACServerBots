using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Network.Tcp;
using AssettoServer.Server.Admin;
using AssettoServer.Server.Ai;
using AssettoServer.Server.Blacklist;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Configuration.Extra;
using AssettoServer.Server.Configuration.Kunos;
using AssettoServer.Server.OpenSlotFilters;
using AssettoServer.Shared.Network.Packets.Incoming;
using AssettoServer.Shared.Network.Packets.Outgoing;
using AssettoServer.Shared.Network.Packets.Shared;
using Serilog;

namespace AssettoServer.Server;

public class EntryCarManager
{
    public EntryCar[] EntryCars { get; private set; } = [];
    public ConcurrentDictionary<int, EntryCar> ConnectedCars { get; } = new();

    // CM capacity is for human drivers. Keep all physical entries for simulation and /JSON.
    internal int AdvertisedCapacity => _configuration.Extra.RaceControlInternet
        ? DriverCapacity(EntryCars, _configuration.Extra.AiParams.MaxPlayerCount)
        : _configuration.Server.MaxClients;
    internal int AdvertisedClients => _configuration.Extra.RaceControlInternet
        ? ConnectedCars.Values.Count(car => !car.IsSpectator) : ConnectedCars.Count;

    internal bool CanBypassSlotFilter(EntryCar car) =>
        !_sessionManager.Value.IsMidRaceBotTakeoverSession
        && !(_configuration.Extra.RaceControlInternet && car.AiMode == AiMode.Fixed)
        && !(_configuration.Extra.Fps.Enabled && car.FpsRole == FpsSlotRole.Bot);

    internal static int DriverCapacity(EntryCar[] entries, int limit)
    {
        int drivers = entries.Count(car => !car.IsSpectator && car.AiMode != AiMode.Fixed);
        return limit > 0 ? Math.Min(limit, drivers) : drivers;
    }

    private readonly ACServerConfiguration _configuration;
    private readonly IBlacklistService _blacklist;
    private readonly EntryCar.Factory _entryCarFactory;
    private readonly IAdminService _adminService;
    private readonly SemaphoreSlim _connectSemaphore = new(1, 1);
    private readonly Lazy<OpenSlotFilterChain> _openSlotFilterChain;
    private readonly Lazy<SessionManager> _sessionManager;

    /// <summary>
    /// Fires when a client has secured a slot and established a TCP connection.
    /// </summary>
    public event EventHandler<ACTcpClient, EventArgs>? ClientConnected;
    
    /// <summary>
    /// Fires when a client has been kicked.
    /// </summary>
    public event EventHandler<ACTcpClient, ClientAuditEventArgs>? ClientKicked;
        
    /// <summary>
    /// Fires when a client has been banned.
    /// </summary>
    public event EventHandler<ACTcpClient, ClientAuditEventArgs>? ClientBanned;
    
    /// <summary>
    /// Fires when a player has disconnected.
    /// </summary>
    public event EventHandler<ACTcpClient, EventArgs>? ClientDisconnected;

    public EntryCarManager(ACServerConfiguration configuration, EntryCar.Factory entryCarFactory, IBlacklistService blacklist,
        IAdminService adminService, Lazy<OpenSlotFilterChain> openSlotFilterChain, Lazy<SessionManager> sessionManager)
    {
        _configuration = configuration;
        _entryCarFactory = entryCarFactory;
        _blacklist = blacklist;
        _adminService = adminService;
        _openSlotFilterChain = openSlotFilterChain;
        _sessionManager = sessionManager;
    }

    public async Task KickAsync(ACTcpClient? client, string? reason = null, ACTcpClient? admin = null)
    {
        if (client == null) return;
        
        string? clientReason = reason != null ? $"You have been kicked for {reason}" : null;
        string broadcastReason = reason != null ? $"{client.Name} has been kicked from the server for {reason}." : $"{client.Name} has been kicked from the server.";

        await KickAsync(client, KickReason.Kicked, reason, clientReason, broadcastReason, admin);
    }
    
    public async Task BanAsync(ACTcpClient? client, string? reason = null, ACTcpClient? admin = null)
    {
        if (client == null) return;
        
        string clientReason = reason != null ? $"You have been banned for {reason}" : "You have been banned from the server";
        string broadcastReason = reason != null ? $"{client.Name} has been banned from the server for {reason}." : $"{client.Name} has been banned from the server.";

        await KickAsync(client, KickReason.VoteBlacklisted, reason, clientReason, broadcastReason, admin);
        await _blacklist.AddAsync(client.Guid);
        if (client.OwnerGuid.HasValue && client.Guid != client.OwnerGuid)
        {
            await _blacklist.AddAsync(client.OwnerGuid.Value);
        }
    }

    public async Task KickAsync(ACTcpClient? client, KickReason reason, string? auditReason = null, string? clientReason = null, string? broadcastReason = null, ACTcpClient? admin = null)
    {
        if (client != null && !client.IsDisconnectRequested)
        {
            if (broadcastReason != null)
            {
                BroadcastChat(broadcastReason);
            }

            if (clientReason != null)
            {
                client.SendPacket(new CSPKickBanMessageOverride { Message = clientReason });
            }
            
            client.SendPacket(new KickCar { SessionId = client.SessionId, Reason = reason });
            
            var args = new ClientAuditEventArgs
            {
                Reason = reason,
                ReasonStr = broadcastReason,
                Admin = admin
            };
            if (reason is KickReason.Kicked or KickReason.VoteKicked)
            {
                client.Logger.Information("{ClientName} was kicked. Reason: {Reason}", client.Name, auditReason ?? "No reason given.");
                ClientKicked?.Invoke(client, args);
            }
            else if (reason is KickReason.VoteBanned or KickReason.VoteBlacklisted)
            {
                client.Logger.Information("{ClientName} was banned. Reason: {Reason}", client.Name, auditReason ?? "No reason given.");
                ClientBanned?.Invoke(client, args);
            }

            await client.DisconnectAsync();
        }
    }

    internal async Task DisconnectClientAsync(ACTcpClient client)
    {
        try
        {
            await _connectSemaphore.WaitAsync();
            if (client.IsConnected && client.EntryCar.Client == client && ConnectedCars.TryRemove(client.SessionId, out _))
            {
                client.Logger.Information("{ClientName} has disconnected", client.Name);
                client.EntryCar.Client = null;
                client.IsConnected = false;

                if (client.ChecksumStatus == ChecksumStatus.Succeeded)
                    BroadcastPacket(new CarDisconnected { SessionId = client.SessionId });

                client.EntryCar.Reset();
                ClientDisconnected?.Invoke(client, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            client.Logger.Error(ex, "Error disconnecting {ClientName}", client.Name);
        }
        finally
        {
            _connectSemaphore.Release();
        }
    }

    public void BroadcastPacket<TPacket>(TPacket packet, ACTcpClient? sender = null) where TPacket : IOutgoingNetworkPacket
    {
        foreach (var car in EntryCars)
        {
            if (car.Client is { HasSentFirstUpdate: true } && car.Client != sender)
            {
                car.Client?.SendPacket(packet);
            }
        }
    }

    internal event Action<string?, string>? PublicChat;

    internal void RecordPublicChat(string? sender, string message) => PublicChat?.Invoke(sender, message);

    public void BroadcastChat(string message, byte senderId = 255)
    {
        BroadcastPacket(new ChatMessage { SessionId = senderId, Message = message });
        string? name = senderId < EntryCars.Length ? EntryCars[senderId].Client?.Name : null;
        RecordPublicChat(senderId == 255 ? null : name ?? $"Driver {senderId}", message);
    }
        
    public void BroadcastPacketUdp<TPacket>(in TPacket packet, ACTcpClient? sender = null, float? range = null, bool skipSender = true) where TPacket : IOutgoingNetworkPacket
    {
        foreach (var car in EntryCars)
        {
            if (car.Client is { HasSentFirstUpdate: true, UdpEndpoint: not null } 
                && (!skipSender || car.Client != sender)
                && (!range.HasValue || (sender != null && sender.EntryCar.IsInRange(car, range.Value))))
            {
                car.Client?.SendPacketUdp(in packet);
            }
        }
    }

    internal async Task<bool> TrySecureSlotAsync(ACTcpClient client, HandshakeRequest handshakeRequest)
    {
        try
        {
            await _connectSemaphore.WaitAsync();

            if (ConnectedCars.Count >= _configuration.Server.MaxClients)
                return false;

            IEnumerable<EntryCar> candidates;
            bool explicitSlotRequest = false;

            // Support for SLOT_INDEX CSP feature. CSP sends "car_model:n" where n is the specific slot index the user wants to connect to.
            var slotIndexSeparator = handshakeRequest.RequestedCar.IndexOf(':');
            if (slotIndexSeparator >= 0)
            {
                explicitSlotRequest = true;
                var requestedSlotIndex = int.Parse(handshakeRequest.RequestedCar.AsSpan(slotIndexSeparator + 1));
                var requestedCarName = handshakeRequest.RequestedCar[..slotIndexSeparator];
                var candidate = EntryCars.Where(c => c.Model == requestedCarName).ElementAtOrDefault(requestedSlotIndex);

                if (candidate == null)
                {
                    return false;
                }
                
                candidates = [candidate];
            }
            else
            {
                candidates = EntryCars.Where(c => c.Model == handshakeRequest.RequestedCar);
            }

            var isAdmin = await _adminService.IsAdminAsync(handshakeRequest.Guid);
            var selection = _configuration.Extra.AiParams.Behavior == AiBehaviorMode.Race
                ? _configuration.Extra.AiParams.Race.JoinSlotSelection
                : RaceJoinSlotSelection.First;
            Func<EntryCar, int>? connectionPriority = _configuration.Extra.Fps.Enabled
                ? car => car.FpsRole switch
                {
                    FpsSlotRole.Human => 0,
                    FpsSlotRole.Auto => 1,
                    FpsSlotRole.Bot => 2,
                    _ => 3,
                }
                : null;
            var orderedCandidates = SlotSelectionPolicy.OrderForConnection(candidates, selection,
                car => car.IsSpectator, client.SupportsCSPSpectating, explicitSlotRequest,
                car => car.AllowedGuids.Count, car => car.SessionId,
                connectionPriority: connectionPriority);
            foreach (var entryCar in orderedCandidates)
            {
                if (entryCar.IsSpectator && !client.SupportsCSPSpectating)
                    continue;
                var slotOpen = await _openSlotFilterChain.Value.IsSlotOpen(entryCar, handshakeRequest.Guid);
                var adminBypassAllowed = isAdmin && CanBypassSlotFilter(entryCar);
                if (entryCar.Client == null && (slotOpen || adminBypassAllowed))
                {
                    if (entryCar.AiControlled)
                    {
                        client.Logger.Information("{ClientName} is replacing AI in slot {SessionId} ({CarModel}-{CarSkin})",
                            client.Name, entryCar.SessionId, entryCar.Model, entryCar.Skin);
                        entryCar.SetAiControl(false);
                        entryCar.SetAiOverbooking(0);
                    }

                    entryCar.Reset();
                    entryCar.Client = client;
                    client.EntryCar = entryCar;
                    client.SessionId = entryCar.SessionId;
                    client.IsConnected = true;
                    client.IsAdministrator = isAdmin;
                    client.Guid = handshakeRequest.Guid;

                    if (entryCar.IsSpectator)
                    {
                        entryCar.TargetCar = EntryCars.FirstOrDefault(car => !car.IsSpectator
                            && (car.Client != null || car.AiControlled))
                            ?? EntryCars.FirstOrDefault(car => !car.IsSpectator);
                    }

                    ConnectedCars[client.SessionId] = entryCar;

                    ClientConnected?.Invoke(client, EventArgs.Empty);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            client.Logger.Error(ex, "Error securing slot for {ClientName}", client.Name);
        }
        finally
        {
            _connectSemaphore.Release();
        }

        return false;
    }

    internal bool IsExplicitSpectatorRequest(HandshakeRequest handshakeRequest, bool supportsSpectating)
    {
        if (!supportsSpectating)
            return false;
        var separator = handshakeRequest.RequestedCar.IndexOf(':');
        if (separator < 0
            || !int.TryParse(handshakeRequest.RequestedCar.AsSpan(separator + 1), out var modelSlotIndex))
            return false;
        var model = handshakeRequest.RequestedCar[..separator];
        return EntryCars.Where(car => car.Model == model).ElementAtOrDefault(modelSlotIndex)?.IsSpectator == true;
    }

    internal void Initialize()
    {
        EntryCars = new EntryCar[Math.Min(_configuration.Server.MaxClients, _configuration.EntryList.Cars.Count)];
        Log.Information("Loaded {Count} cars", EntryCars.Length);
        for (int i = 0; i < EntryCars.Length; i++)
        {
            var entry = _configuration.EntryList.Cars[i];
            var driverOptions = CSPDriverOptions.Parse(entry.Skin);
            var aiMode = _configuration.Extra.EnableAi ? entry.AiMode : AiMode.None;

            var car = _entryCarFactory(entry.Model, entry.Skin, (byte)i);
            car.ConfigureSpectatorMode(entry.SpectatorMode);
            car.Ballast = entry.Ballast;
            car.Restrictor = entry.Restrictor;
            car.ConfigureRacecraft(RacecraftSettings.From(_configuration.Extra.AiParams.Race));
            car.FixedSetup = entry.FixedSetup;
            car.DriverOptionsFlags = driverOptions;
            car.AiMode = car.IsSpectator ? AiMode.None : aiMode;
            car.AiEnableColorChanges = driverOptions.HasFlag(DriverOptionsFlags.AllowColorChange);
            car.AiControlled = !car.IsSpectator && aiMode != AiMode.None;
            car.NetworkDistanceSquared = MathF.Pow(_configuration.Extra.NetworkBubbleDistance, 2);
            car.OutsideNetworkBubbleUpdateRateMs = 1000 / _configuration.Extra.OutsideNetworkBubbleRefreshRateHz;
            car.LegalTyres = entry.LegalTyres ?? _configuration.Server.LegalTyres;
            car.FpsRole = entry.FpsRole;
            if (!string.IsNullOrWhiteSpace(entry.Guid))
            {
                car.AllowedGuids = entry.Guid.Split(';').Select(ulong.Parse).ToList();
            }

            EntryCars[i] = car;
        }
    }
}
