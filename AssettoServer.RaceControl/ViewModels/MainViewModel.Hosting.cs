using System.Windows;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Validation;
using AssettoServer.RaceControl.Infrastructure;

namespace AssettoServer.RaceControl.ViewModels;

public sealed partial class MainViewModel
{
    private LocalPortCheck? _localPorts;
    public AsyncRelayCommand TestConnectivityCommand { get; }
    public IReadOnlyList<HostingModeOption> HostingModes { get; } =
    [
        new(HostingMode.Lan, "LAN / VPN"),
        new(HostingMode.Unlisted, "Internet — Unlisted"),
        new(HostingMode.Public, "Internet — Public"),
    ];

    public HostingMode SelectedHosting
    {
        get => IsFpsMode ? HostingMode.Lan : Preset.Network.Hosting;
        set
        {
            if (IsFpsMode || SelectedHosting == value) return;
            Preset.Network.Hosting = value;
            if (value == HostingMode.Lan)
                Preset.Network.EnableUpnp = false;
            NotifyHosting();
        }
    }

    public bool MapRouterPorts
    {
        get => Preset.Network.EnableUpnp;
        set => Preset.Network.EnableUpnp = value;
    }

    public bool InternetSelected => !IsFpsMode && Preset.Network.IsInternet;
    public bool CanChooseHosting => !IsFpsMode && !IsBusy;
    private ServerHosting? ActiveHosting => HasJoinInfo ? _lastInstance?.Hosting : null;
    private LiveNetworkStatus? NetworkState => ActiveHosting?.Internet == true && LiveSnapshot?.ServerRunning == true
        ? LiveSnapshot.Network : null;
    private ServerJoinInfo? Invite => ActiveHosting is { Internet: true } host
        ? host.Invite(NetworkState?.PublicAddress) : JoinInfo;

    public string HostingHint => SelectedHosting switch
    {
        HostingMode.Public => "Lists your server and public IP in Content Manager. A join password can restrict entry.",
        HostingMode.Unlisted => "Share a direct invite. Anyone with the address can try to join. Use a password for private races.",
        _ => "For this PC, your local network or a private VPN. No public listing or automatic port forwarding.",
    };

    public string JoiningHint => ActiveHosting?.Internet switch
    {
        true when Invite == null => "Waiting for a public IPv4 address. The local address is only for joining from this network.",
        true => "Copy a public invite for this race. Join from this PC uses the local address. Passwords stay out of invite links.",
        null when InternetSelected => "Start the server to copy a public invite. Passwords stay out of invite links.",
        _ => "Share a LAN or VPN address. Players on your network can also find the server under Drive → Online → LAN.",
    };

    public string HostingFooter => _processController.IsSimulation ? "LOCAL SIMULATION"
        : (ActiveHosting?.Mode ?? SelectedHosting) switch
        {
            HostingMode.Public => $"INTERNET  •  PUBLIC  •  {NetworkState?.Lobby ?? "NOT LISTED"}",
            HostingMode.Unlisted => "INTERNET  •  UNLISTED",
            _ => "LAN / VPN  •  NO LOBBY  •  NO GAME FILE CHANGES",
        };

    public string NetworkSummary
    {
        get
        {
            if (ActiveHosting is not { } host)
                return "Start a live server to check its ports.";
            string downloads = _lastInstance?.DownloadSummary is { } summary ? $"\n{summary}" : "";
            if (!host.Internet) return $"LAN / VPN   ·   {host.Address}{downloads}";
            if (NetworkState is not { } status) return $"{host.Label}   ·   Waiting for server telemetry…{downloads}";
            return $"{host.Label}   ·   {Invite?.Address ?? "Public IPv4 unavailable"}\n"
                + $"Steam   {status.Steam}     /     Kunos   {status.Lobby}\n"
                + $"Port forwarding   {status.Mapping}{downloads}";
        }
    }

    public string PortSummary
    {
        get
        {
            if (ActiveHosting is not { } host) return "";
            var live = NetworkState;
            string Port(string name, int number, bool? local, bool? external)
            {
                string result = local switch { true => "Local OK", false => "Local check failed", _ => "Unchecked" };
                if (host.Internet) result += external == true ? "   ·   Outside traffic seen" : "   ·   Internet unverified";
                return $"{name,-5} {number,-5}  {result}";
            }
            return string.Join("\n", Port("TCP", host.TcpPort, _localPorts?.Tcp, live?.ExternalTcp),
                Port("UDP", host.UdpPort, _localPorts?.Udp, live?.ExternalUdp),
                Port("HTTP", host.HttpPort, _localPorts?.Http, live?.ExternalHttp));
        }
    }

    private void NotifyHosting()
    {
        OnPropertyChanged(nameof(SelectedHosting));
        OnPropertyChanged(nameof(InternetSelected));
        OnPropertyChanged(nameof(CanChooseHosting));
        OnPropertyChanged(nameof(MapRouterPorts));
        OnPropertyChanged(nameof(HostingHint));
        OnPropertyChanged(nameof(JoiningHint));
        OnPropertyChanged(nameof(HostingFooter));
        OnPropertyChanged(nameof(JoinSummary));
        OnPropertyChanged(nameof(NetworkSummary));
        OnPropertyChanged(nameof(PortSummary));
        TestConnectivityCommand.RaiseCanExecuteChanged();
    }

    private async Task TestConnectivityAsync()
    {
        if (ActiveHosting is not { } host) return;
        StatusText = "Checking local game ports and Content Manager discovery…";
        var check = await host.CheckLocalAsync();
        if (!ReferenceEquals(host, ActiveHosting)) return;
        _localPorts = check;
        OnPropertyChanged(nameof(PortSummary));
        StatusText = check is not { Tcp: true, Udp: true, Http: true }
            ? "A local check failed. Check the server log and port settings."
            : host.Internet ? "Local checks passed. Only a join from another network confirms internet access."
            : "Local TCP, UDP and HTTP checks passed.";
    }

    private bool ConfirmHosting(ServerHosting? host)
    {
        if (host is not { Internet: true }) return true;
        if (!RaceControlValidator.TryPrivateAddress(host.Address, out var loopback) || loopback
            || !NetworkAddressService.GetPrivateIpv4Addresses().Contains(host.Address))
        {
            StatusText = "Choose this PC's LAN address on the Network tab before hosting an internet race.";
            SelectedPageIndex = 4;
            return false;
        }
        if (Application.Current is App app && (host.HttpPort == app.Settings.WebUiPort || host.TcpPort == app.Settings.WebUiPort))
        {
            StatusText = "Choose game ports that differ from the private Web GUI port.";
            return false;
        }
        string visibility = host.Mode == HostingMode.Public
            ? "Kunos will publish your server name, public IP and event details in Content Manager."
            : "The server will stay off the public list. Anyone who knows your address can attempt to connect.";
        string forwarding = host.Upnp ? "Race Control will request these ports using UPnP."
            : "Configure these forwards manually if needed.";
        string access = host.Locked ? "Players need the join password." : "Anyone with an eligible car slot can join without a password.";
        if (MessageBox.Show($"{visibility}\n\nSteam authentication is required. {access}\n\n"
            + $"Forward only TCP {host.TcpPort}, UDP {host.UdpPort} and HTTP (TCP) {host.HttpPort} to {host.Address}.\n"
            + $"{forwarding} Keep the Web GUI private.\n\nStart this internet server?",
            host.Label, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            return true;
        StatusText = "Internet launch cancelled.";
        return false;
    }
}

public sealed record HostingModeOption(HostingMode Value, string Label);
