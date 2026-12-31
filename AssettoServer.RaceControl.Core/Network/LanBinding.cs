using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AssettoServer.RaceControl.Core.Validation;

namespace AssettoServer.RaceControl.Core.Network;

// Keep the operator's original address as the subnet anchor. Never pick the first available NIC.
public sealed record LanBinding(string AdapterId, string Mac, int PrefixLength)
{
    public sealed record Lease(LanBinding Adapter, string Address);

    public static IEnumerable<Lease> Current()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                continue;
            string mac = nic.GetPhysicalAddress().ToString();
            if (mac.Length == 0) continue;
            foreach (var ip in nic.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork || ip.PrefixLength == 0) continue;
                if (OperatingSystem.IsWindows() && ip.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred)
                    continue;
                string address = ip.Address.ToString();
                if (RaceControlValidator.TryPrivateAddress(address, out bool loopback) && !loopback)
                    yield return new Lease(new(nic.Id, mac, ip.PrefixLength), address);
            }
        }
    }

    public string? Resolve(string anchor, IEnumerable<Lease> leases)
    {
        if (PrefixLength is < 1 or > 32 || !RaceControlValidator.TryPrivateAddress(anchor, out var loopback) || loopback)
            return null;
        var subnet = IPNetwork.Parse($"{anchor}/{PrefixLength}");
        var candidates = leases.Where(l => l.Adapter == this &&
            RaceControlValidator.TryPrivateAddress(l.Address, out var local) && !local &&
            subnet.Contains(IPAddress.Parse(l.Address))).Select(l => l.Address).Distinct().ToArray();
        if (candidates.Contains(anchor)) return anchor;
        return candidates.Length == 1 ? candidates[0] : null;
    }
}
