using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Server.Configuration;
using AssettoServer.Shared.Network.Packets;
using Serilog;

namespace AssettoServer.Network.Udp;

// Linux doesn't deliver subnet broadcasts to a socket bound to a specific unicast IP.
// Only handle discovery here. Game traffic stays on the selected address.
internal static class LanDiscovery
{
    internal static IPAddress? Broadcast(IPAddress local, int prefix)
    {
        if (prefix is < 1 or > 30 || IPAddress.IsLoopback(local)
            || !PrivateNetworkAddress.IsPrivateIpv4(local.ToString())) return null;

        var bytes = local.GetAddressBytes();
        var address = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes, address | (uint.MaxValue >> prefix));
        var broadcast = new IPAddress(bytes);
        return broadcast.Equals(local) ? null : broadcast;
    }

    internal static bool IsProbe(ReadOnlySpan<byte> data, IPAddress source, IPAddress broadcast, int prefix) =>
        data is [(byte)ACServerProtocol.LobbyCheck] or [(byte)ACServerProtocol.LobbyCheck, 0, 0, 0]
        && broadcast.Equals(Broadcast(source, prefix));

    internal static async Task ListenAsync(IPAddress local, int port, Socket game, byte[] response, CancellationToken token)
    {
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
            {
                if (!entry.Address.Equals(local) || Broadcast(local, entry.PrefixLength) is not { } broadcast)
                    continue;

                int index = adapter.GetIPProperties().GetIPv4Properties().Index;
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Bind(new IPEndPoint(broadcast, port));
                Log.Information("Listening for LAN discovery on {Broadcast}:{Port}", broadcast, port);
                var buffer = new byte[5];
                var any = new IPEndPoint(IPAddress.Any, 0);
                while (!token.IsCancellationRequested)
                {
                    var packet = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, any, token);
                    if (packet.PacketInformation.Interface != index || packet.RemoteEndPoint is not IPEndPoint source
                        || !IsProbe(buffer.AsSpan(0, packet.ReceivedBytes), source.Address, broadcast, entry.PrefixLength))
                        continue;

                    try { game.SendTo(response, source); }
                    catch (SocketException ex) { Log.Debug(ex, "Failed to reply to LAN discovery probe"); }
                }
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or NetworkInformationException)
        {
            Log.Warning(ex, "LAN discovery unavailable on {Address}. Direct joins are still available", local);
        }
    }
}
