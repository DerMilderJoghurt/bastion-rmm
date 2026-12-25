using System.Net;
using System.Net.Sockets;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Topology;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>
/// Angaben für die Blöcke „Allgemeine Informationen“, „Netzwerk“ und „Hardware“ der Geräteübersicht (ab 0.50.0).
/// Was der Agent nicht direkt meldet, wird hier aus den gespeicherten Daten abgeleitet. null = unbekannt.
/// </summary>
public sealed record DeviceOverview(
    string? Type, string? Domain, string? DnsName, string? PrivateIp, string? PublicIp, string? Mac, string? Gateway, string? DnsServers,
    string? FormFactor, string? Virtualization, string? Cpu, int? LogicalCores, int? PhysicalCores, int? Sockets, string? Gpu, string? SystemType)
{
    private const string WorkgroupSuffix = " (Arbeitsgruppe)";

    public static DeviceOverview From(AgentEntity a, HardwareDto? hardware, IReadOnlyList<NetworkAdapterDto> network)
    {
        // Die Karte mit der Standardroute ist maßgeblich, sonst die erste aktive mit Adresse.
        var nic = hardware?.Adapters?.Where(n => n.Type != "loopback")
            .OrderByDescending(n => n.Primary).ThenByDescending(n => n.Up && n.Gateways.Count > 0).ThenByDescending(n => n.Up && n.Addresses.Any(IsUsableV4))
            .FirstOrDefault();
        // Ins Internet geht es bei einer Firewall über das WAN. Ihre private Adresse und die Karte dazu sind die im LAN.
        var lan = LanCard(hardware?.Adapters, a.DeviceType is DeviceTypes.Firewall or DeviceTypes.Router) ?? nic;
        var old = network.OrderByDescending(n => n.Up && n.IPv4.Any(IsPrivateV4)).FirstOrDefault();
        var fw = hardware?.Firmware;
        var laptop = a.IsLaptop ?? (fw?.ChassisType is { } c ? IsLaptopChassis(c) : null);
        // Das Gehäuse, das ein NAS oder eine Firewall meldet, stimmt oft nicht. Was erkannt ist, gilt auch, wenn jemand den Gerätetyp ändert.
        var known = DeviceTypes.IsNetwork(a.DeviceType) ? a.DeviceType : a.EffectiveDeviceType == NetworkDeviceKinds.AgentClass ? NetworkDeviceKinds.Class : null;
        return new DeviceOverview(
            Type: TypeLabel(a.OsPlatform, a.EffectiveDeviceType),
            Domain: Text(a.Domain),
            DnsName: DnsNameOf(a.ComputerName, a.Domain),
            PrivateIp: lan?.Addresses.FirstOrDefault(IsPrivateV4) ?? (nic is null ? old?.IPv4.FirstOrDefault(IsPrivateV4) : null),
            PublicIp: PublicIpOf(a),
            Mac: Text(lan?.Mac) ?? Text(old?.Mac),
            Gateway: nic?.Gateways.FirstOrDefault(IsV4) ?? nic?.Gateways.FirstOrDefault(),
            DnsServers: nic is { Dns.Count: > 0 } ? string.Join(", ", nic.Dns.Distinct()) : null,
            FormFactor: known ?? laptop switch { true => "Notebook", false => "Desktop / Server", null => null },
            Virtualization: Virtual.MachineKind.Of(a).Text,
            Cpu: Text(a.CpuModel) ?? Text(fw?.Cpu),
            LogicalCores: Positive(fw?.LogicalCores) ?? Positive(a.CpuCores),
            PhysicalCores: Positive(fw?.PhysicalCores),
            Sockets: Positive(fw?.Sockets),
            Gpu: hardware?.Gpus is { Count: > 0 } gpus ? string.Join(", ", gpus.Select(g => GpuName(g.Name)).Distinct()) : null,
            SystemType: known ?? SystemTypeOf(fw?.ChassisType, laptop, a.EffectiveDeviceType));
    }

    /// <summary>Die Karte mit der privaten Adresse (ab 0.82.1), null = keine hat eine.</summary>
    /// <param name="router">Firewall oder Router: Dort zählt die Karte nach innen, sonst die, über die das Gerät ins Netz geht.</param>
    internal static NicDto? LanCard(IReadOnlyList<NicDto>? cards, bool router)
    {
        var found = (cards ?? []).Where(n => n.Up && n.Type != "loopback" && n.Addresses.Any(IsPrivateV4));
        return router
            ? found.Where(n => n.Type is not ("tunnel" or "VPN" or "PPP")).OrderBy(n => n.Primary || n.Gateways.Count > 0).ThenByDescending(IsNamedLan).ThenBy(n => n.Type == "VLAN").FirstOrDefault()
            : found.Where(n => n.Primary || !TopologyBuilder.IsVirtual(n)).OrderByDescending(n => n.Primary).ThenByDescending(n => n.Gateways.Count > 0).FirstOrDefault();
    }

    /// <summary>OPNsense und pfSense nennen die Schnittstelle „LAN“, OpenWrt „br-lan“.</summary>
    private static bool IsNamedLan(NicDto n) => n.Name.Equals("br-lan", StringComparison.OrdinalIgnoreCase) || n.Description?.Equals("LAN", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Stellt die Karte im LAN nach vorn. Listen zeigen die erste Adresse, und auf einer Firewall kommt das WAN oft zuerst.</summary>
    internal static IEnumerable<NetworkAdapterDto> LanFirst(IReadOnlyList<NetworkAdapterDto> network, IReadOnlyList<NicDto>? cards)
        => LanCard(cards, true) is { } lan ? network.OrderByDescending(n => n.Name == lan.Name) : network;

    /// <summary>
    /// Die Standard-Grafikkarte virtueller Maschinen unter QEMU und Bochs hat die PCI-Kennung 1234:1111 und fehlt in manchen Namenslisten,
    /// dann meldet lspci nur Nummern (ab 0.70.1).
    /// </summary>
    internal static string GpuName(string name)
        => name.Contains("1234", StringComparison.Ordinal) && name.Contains("1111", StringComparison.Ordinal) && !name.Contains("QEMU", StringComparison.OrdinalIgnoreCase)
            ? "Virtuelle Grafikkarte von QEMU/Bochs (1234:1111)" : name;

    internal static string? TypeLabel(string? platform, string? type)
    {
        var os = platform switch { "windows" => "Windows", "linux" => "Linux", "freebsd" => "FreeBSD", "macos" or "osx" => "macOS", _ => null };
        var parts = new[] { os, Text(type) }.Where(p => p is not null).ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Voller Name im DNS. Arbeitsgruppen und kurze Domänennamen sind kein DNS-Suffix, dann bleibt der Rechnername.</summary>
    public static string? DnsNameOf(string? hostname, string? domain)
    {
        var host = Text(hostname)?.ToLowerInvariant();
        var suffix = Text(domain)?.Trim('.').ToLowerInvariant();
        if (host is null || host.Contains('.') || suffix is null || !suffix.Contains('.') || suffix.EndsWith(WorkgroupSuffix, StringComparison.OrdinalIgnoreCase))
            return host;
        return $"{host}.{suffix}";
    }

    /// <summary>Router der Karte mit der Standardroute, null = nicht bekannt.</summary>
    public static string? GatewayOf(AgentEntity a)
    {
        try { return string.IsNullOrEmpty(a.HardwareJson) ? null : From(a, System.Text.Json.JsonSerializer.Deserialize<HardwareDto>(a.HardwareJson, System.Text.Json.JsonSerializerOptions.Web), []).Gateway; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Die Adresse, die Bastion sieht, sonst die vom Agent erfragte.</summary>
    public static string? PublicIpOf(AgentEntity a) => PublicIpOf(a.LastRemoteIp) ?? a.PublicIp;

    /// <summary>Adresse, von der aus sich der Agent meldet, aber nur, wenn sie wirklich öffentlich ist (sonst steht das Gerät im selben Netz wie Bastion).</summary>
    internal static string? PublicIpOf(string? remote)
    {
        if (!IPAddress.TryParse(remote, out var ip)) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return null;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.Equals(IPAddress.IPv6Any) ? null : ip.ToString();
        var b = ip.GetAddressBytes();
        var local = b[0] is 0 or 10 or 127
            || (b[0] == 100 && b[1] is >= 64 and <= 127)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168);
        return local ? null : ip.ToString();
    }

    /// <summary>Systemtyp nach der SMBIOS-Bauform. Meldet das Gerät keine brauchbare, entscheidet der Gerätetyp.</summary>
    internal static string? SystemTypeOf(int? chassis, bool? laptop, string? deviceType) => chassis switch
    {
        3 or 4 or 5 or 6 or 7 or 13 or 15 or 16 or 24 or 35 or 36 => "Desktop",
        17 or 23 or 25 or 28 or 29 => "Server",
        _ when laptop == true => "Notebook",
        _ => deviceType switch { "Server" => "Server", "Workstation" => "Desktop", _ => null },
    };

    private static bool IsLaptopChassis(int c) => c is 8 or 9 or 10 or 14 or 30 or 31 or 32;
    private static bool IsV4(string ip) => IPAddress.TryParse(ip, out var x) && x.AddressFamily == AddressFamily.InterNetwork;
    private static bool IsUsableV4(string ip) => IsV4(ip) && !ip.StartsWith("169.254.", StringComparison.Ordinal) && !ip.StartsWith("127.", StringComparison.Ordinal);
    /// <summary>Brauchbar und nicht öffentlich.</summary>
    internal static bool IsPrivateV4(string ip) => IsUsableV4(ip) && PublicIpOf(ip) is null;
    private static int? Positive(int? n) => n > 0 ? n : null;
    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
