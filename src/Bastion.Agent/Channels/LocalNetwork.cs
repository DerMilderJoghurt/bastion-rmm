using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>Netze des Geräts samt DNS-Servern, für VPN und Netzwerkscan.</summary>
/// <param name="Address">Eigene Adresse, die mit Gateway zuerst.</param>
public sealed record LocalNetwork(IPAddress? Address, IReadOnlyList<NetPrefix> Networks, IReadOnlyList<IPAddress> Dns, IReadOnlyList<string> Domains)
{
    public const int MinBits = 16, MaxNetworks = 16, MaxDns = 4, MaxDomains = 16;

    internal readonly record struct Found(IPAddress Ip, int Bits, bool Gateway);

    /// <summary>Virtuelle Netze auf dem Gerät selbst (Container, VMs mit NAT, andere VPNs) gehören nicht zum Kundennetz.</summary>
    private static readonly string[] Virtual = ["docker", "br-", "veth", "virbr", "vethernet (default switch)", "vethernet (wsl", "vethernet (nat", "cni", "flannel", "lxc", "tun", "tap", "wg", "tailscale", "zt", "bastion"];

    private const string ResolvFile = "/etc/resolv.conf", ResolvedFile = "/run/systemd/resolve/resolv.conf";
    /// <summary>systemd-resolved trägt sich selbst als Server ein. Die echten stehen in <see cref="ResolvedFile"/>.</summary>
    private static readonly IPAddress Resolved = new([127, 0, 0, 53]);

    /// <summary>Karten, die am Netz des Kunden hängen.</summary>
    private static IEnumerable<(IPInterfaceProperties Props, bool Gateway)> Cards()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (Virtual.Any(v => nic.Name.StartsWith(v, StringComparison.OrdinalIgnoreCase))) continue;
            var props = nic.GetIPProperties();
            yield return (props, props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)));
        }
    }

    internal static List<Found> Addresses()
        => Cards().SelectMany(c => c.Props.UnicastAddresses
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) && a.Address.GetAddressBytes() is not [169, 254, ..])
            .Select(a => new Found(a.Address, a.PrefixLength, c.Gateway))).ToList();

    public static LocalNetwork Read()
    {
        var dns = new List<(IPAddress Ip, bool Gateway)>();
        var domains = new List<string>();
        if (!OperatingSystem.IsLinux()) // Dort gibt .NET je Karte nur wieder, was in resolv.conf steht.
            foreach (var (props, gateway) in Cards())
                try
                {
                    dns.AddRange(props.DnsAddresses.Select(d => (d, gateway)));
                    domains.Add(props.DnsSuffix);
                }
                catch (PlatformNotSupportedException) { }
        if (!OperatingSystem.IsWindows() && ReadResolvConf() is var (servers, search))
        {
            dns.AddRange(servers.Select(s => (s, true)));
            domains.AddRange(search);
        }
        try { domains.Insert(0, IPGlobalProperties.GetIPGlobalProperties().DomainName); }
        catch (NetworkInformationException) { }
        var (address, networks) = Choose(Addresses());
        return new(address, networks, ChooseDns(dns), ChooseDomains(domains));
    }

    private static (IReadOnlyList<IPAddress> Servers, IReadOnlyList<string> Search) ReadResolvConf()
    {
        var own = Read(ResolvFile);
        return own.Servers.Contains(Resolved) && Read(ResolvedFile) is { Servers.Count: > 0 } real ? real : own;

        static (IReadOnlyList<IPAddress> Servers, IReadOnlyList<string> Search) Read(string file)
        {
            try { return ParseResolvConf(File.ReadAllLines(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ([], []); }
        }
    }

    internal static (IReadOnlyList<IPAddress> Servers, IReadOnlyList<string> Search) ParseResolvConf(IEnumerable<string> lines)
    {
        var servers = new List<IPAddress>();
        var search = new List<string>();
        foreach (var line in lines)
            switch (line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                case ["nameserver", var ip, ..] when IPAddress.TryParse(ip, out var a): servers.Add(a); break;
                case ["search" or "domain", .. var names]: search.AddRange(names); break;
            }
        return (servers, search);
    }

    /// <summary>Nur IPv4, der Tunnel kann nichts anderes. ::1 ist ein DNS-Server auf dem Gerät selbst (Domänencontroller).</summary>
    internal static IReadOnlyList<IPAddress> ChooseDns(IEnumerable<(IPAddress Ip, bool Gateway)> found)
        => found.OrderByDescending(f => f.Gateway).Select(f => f.Ip.Equals(IPAddress.IPv6Loopback) ? IPAddress.Loopback : f.Ip.IsIPv4MappedToIPv6 ? f.Ip.MapToIPv4() : f.Ip)
            .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && !ip.Equals(IPAddress.Any)).Distinct().Take(MaxDns).ToList();

    internal static IReadOnlyList<string> ChooseDomains(IEnumerable<string?> found)
        => found.Select(d => d?.Trim().Trim('.').ToLowerInvariant()).OfType<string>().Where(d => d.Length is > 0 and <= 253 && d != "(none)").Distinct().Take(MaxDomains).ToList();

    /// <summary>Adresse mit Gateway zuerst. Zu große Netze werden auf das /16 um die eigene Adresse begrenzt.</summary>
    internal static (IPAddress? Address, IReadOnlyList<NetPrefix> Networks) Choose(IEnumerable<Found> found)
    {
        var ordered = found.OrderByDescending(f => f.Gateway).ToList();
        return (ordered.Select(f => f.Ip).FirstOrDefault(),
            ordered.Where(f => f.Bits is > 0 and <= 30).Select(f => NetPrefix.Of(f.Ip, Math.Max(f.Bits, MinBits))).Distinct().Take(MaxNetworks).ToList());
    }
}
