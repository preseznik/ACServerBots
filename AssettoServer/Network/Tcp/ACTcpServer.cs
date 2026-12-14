using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using AssettoServer.Server.Configuration;
using AssettoServer.Server.Runtime;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace AssettoServer.Network.Tcp;

public class ACTcpServer : BackgroundService
{
    private readonly ACServerConfiguration _configuration;
    private readonly RaceControlNetwork _network;
    private readonly Func<TcpClient, ACTcpClient> _acTcpClientFactory;

    public ACTcpServer(Func<TcpClient, ACTcpClient> acTcpClientFactory, ACServerConfiguration configuration,
        RaceControlNetwork network)
    {
        _network = network;
        _acTcpClientFactory = acTcpClientFactory;
        _configuration = configuration;
    }
    
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Log.Information("Starting TCP server on port {TcpPort}", _configuration.Server.TcpPort);
        using var listener = new TcpListener(IPAddress.Parse(_configuration.Extra.NetworkBindAddress), _configuration.Server.TcpPort);
        listener.Start();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                TcpClient tcpClient = await listener.AcceptTcpClientAsync(stoppingToken);
                if (!RaceControlNetwork.Local((tcpClient.Client.RemoteEndPoint as IPEndPoint)?.Address))
                {
                    if (_network.LanOnly)
                    {
                        tcpClient.Dispose();
                        continue;
                    }
                    _network.ExternalTcp = true;
                }

                ACTcpClient acClient = _acTcpClientFactory(tcpClient);
                await acClient.StartAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error(ex, "Something went wrong while trying to accept TCP connection");
            }
        }
    }
}
