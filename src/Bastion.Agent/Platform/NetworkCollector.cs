using System.Net.NetworkInformation;
using System.Net.Sockets;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>Physische Netzwerkkarten mit MAC-Adresse (für Wake-on-LAN) und IPv4-Adressen.</summary>
public static class NetworkCollector
{
    public static IReadOnlyList<NetworkAdapterDto> Collect()
        => NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211
                         or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
            .Select(n => (Nic: n, Mac: FormatMac(n.GetPhysicalAddress())))
            .Where(x => x.Mac is not null)
            .Select(x => new NetworkAdapterDto(
                x.Nic.Name,
                x.Mac!,
                x.Nic.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.Address.ToString()).ToList(),
                x.Nic.OperationalStatus == OperationalStatus.Up))
            .OrderByDescending(n => n.Up)
            .Take(16)
            .ToList();

    /// <summary>"AA:BB:CC:DD:EE:FF" oder null für leere bzw. virtuelle Nullen.</summary>
    public static string? FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length != 6 || bytes.All(b => b == 0)) return null;
        return string.Join(':', bytes.Select(b => b.ToString("X2")));
    }
}
