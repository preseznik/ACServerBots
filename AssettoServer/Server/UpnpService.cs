using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Runtime;
using Microsoft.Extensions.Hosting;
using Open.Nat;
using Serilog;

namespace AssettoServer.Server;

public class UpnpService : IHostedService
{
    private readonly List<Mapping> _mappings;
    private readonly bool _isEnabled;
    private readonly bool _logErrors;
    private NatDevice? _natDevice;
    private readonly RaceControlNetwork _network;
    private readonly List<Mapping> _created = [];
    
    public UpnpService(ACServerConfiguration configuration, RaceControlNetwork network)
    {
        _network = network;
        _logErrors = configuration.Extra.EnableUPnP == true;
        _isEnabled = _logErrors || (!configuration.Extra.EnableUPnP.HasValue &&
                                    configuration.Server.RegisterToLobby &&
                                    RuntimeInformation.IsOSPlatform(OSPlatform.Windows));

        Mapping Forward(Protocol protocol, int port) => network.Internet
            ? new Mapping(protocol, IPAddress.Parse(configuration.Extra.NetworkBindAddress), port, port, 0, "Race Control")
            : new Mapping(protocol, port, port, "AssettoServer");
        _mappings =
        [
            Forward(Protocol.Tcp, configuration.Server.TcpPort),
            Forward(Protocol.Udp, configuration.Server.UdpPort),
            Forward(Protocol.Tcp, configuration.Server.HttpPort)
        ];
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_isEnabled) return;
        
        try
        {
            var discoverer = new NatDiscoverer();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            _natDevice = _network.Internet
                ? await discoverer.DiscoverDeviceAsync(PortMapper.Upnp, timeout)
                : await discoverer.DiscoverDeviceAsync();
            // Never replace an unrelated mapping or delete a pre-existing forward on shutdown.
            var existing = _network.Internet ? (await _natDevice.GetAllMappingsAsync()).ToArray() : [];
            foreach (var mapping in _mappings)
            {
                var previous = existing.FirstOrDefault(m => m.Protocol == mapping.Protocol && m.PublicPort == mapping.PublicPort);
                if (previous != null)
                {
                    if (!previous.PrivateIP.Equals(mapping.PrivateIP) || previous.PrivatePort != mapping.PrivatePort)
                        throw new InvalidOperationException($"Router port {mapping.PublicPort}/{mapping.Protocol} is in use.");
                    continue;
                }
                await _natDevice.CreatePortMapAsync(mapping);
                _created.Add(mapping);
            }
            _network.Mapping = "Mapped";
            Log.Information("Successfully created UPnP port mappings");
        }
        catch (Exception ex)
        {
            _network.Mapping = "Failed · check router or forward manually";
            await StopAsync(cancellationToken);
            const string message = "Failed to create UPnP port mappings";
            if (_logErrors)
            {
                Log.Error(ex, message);
            }
            else
            {
                Log.Warning(message);
            }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_natDevice == null) return;

        foreach (var mapping in _created.ToArray())
        {
            try
            {
                await _natDevice.DeletePortMapAsync(mapping);
                _created.Remove(mapping);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to remove {Port}/{Protocol} mapping. Check the router.", mapping.PublicPort, mapping.Protocol);
            }
        }
    }
}
