using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Die Firewall der Demo (ab 0.81.0): eine OPNsense mit dem kleinen Agent. Sie meldet nur, was der dort auch kann.</summary>
internal static class DemoFirewall
{
    public const string Version = "26.7.5", LastChange = "Regel „Lager zu Druckern“ geändert";
    private const string Newer = "26.7.6", LastTunnel = "WireGuard: Gegenstelle DO-NB-02 angelegt";

    private static readonly SmallAgentDto Small = new("opnsense", "freebsd",
        [AgentActions.AgentRestart, AgentActions.Check, AgentActions.Flow, AgentActions.Folders, AgentActions.GuardPause, AgentActions.InventorySection, AgentActions.Log, AgentActions.LogVerbose, AgentActions.Message, AgentActions.NetCheck, AgentActions.NetControl, AgentActions.NetDevice, AgentActions.NetPorts, AgentActions.NetScan,
            AgentActions.FirewallConfig, AgentActions.OpnCall, AgentActions.OpnChange, AgentActions.OpnGuard, AgentActions.OpnRead, AgentActions.ProcessKill, AgentActions.Processes, AgentActions.Restart, AgentActions.Shutdown, AgentActions.ServiceControl, AgentActions.Services, AgentActions.SnmpTraps, AgentActions.SnmpWalk, AgentActions.Software, AgentActions.SoftwareUninstall,
            AgentActions.SpeedTest, AgentActions.Ssh, AgentActions.SystemList, AgentActions.UpdateAction, AgentActions.Updates, AgentActions.LocalUsers, AgentActions.WakeOnLan],
        [RemoteChannelKinds.Files, RemoteChannelKinds.Net, RemoteChannelKinds.Shell, RemoteChannelKinds.Tunnel]);

    private static readonly (string Name, string Version, string Text)[] Packages =
    [
        ("opnsense", Version, "OPNsense Core"), ("os-acme-client", "4.10", "ACME Client"), ("os-wol", "2.5_2", "Wake on LAN Service"), ("unbound", "1.24.2", "Validating, recursive, and caching DNS resolver"),
        ("dnsmasq", "2.91_1", "Lightweight DNS forwarder, DHCP, and TFTP server"), ("openvpn", "2.6.16", "Secure IP/Ethernet tunnel daemon"), ("strongswan", "6.0.3", "Open Source IKEv2 IPsec-based VPN solution"),
        ("wireguard-tools", "1.0.20250521", "Fast, modern and secure VPN Tunnel"), ("suricata", "8.0.2", "High Performance Network IDS, IPS and Security Monitoring engine"), ("syslog-ng", "4.10.2", "Powerful syslogd replacement"),
    ];

    private static readonly (string Name, string Text, bool On)[] Services =
    [
        ("openssh", "Secure Shell Daemon", true), ("configd", "System Configuration Daemon", true), ("cron", "Cron", true), ("dhcpd", "DHCPv4 Server", true), ("dpinger", "Gateway-Überwachung", true), ("ntpd", "Network Time Daemon", true),
        ("pf", "Packet Filter", true), ("suricata", "Intrusion Detection", false), ("syslog-ng", "Lokale Protokolle", true), ("unbound", "Unbound DNS", true), ("webgui", "Web GUI", true), ("wireguard", "WireGuard", true), ("bastion_agent", "Bastion Agent", true),
    ];

    /// <summary>Beispiel ohne echte Geheimnisse. Der Text ändert sich nur mit den Einstellungen, sonst legte jede Abfrage eine neue Sicherung an.</summary>
    private static byte[] Config(DemoMachine m, string? title = null, string? account = null, params string[] without)
    {
        var (parts, text, by, at) = DemoOpnSense.Config(m, without);
        if (title is not null) (text, by, at) = (title, account!, null);
        XElement Port(string name, string device, string title, params XElement[] more) => new(name, new XElement("if", device), new XElement("descr", title), new XElement("enable", 1), more);
        var root = new XElement("opnsense",
            new XElement("system", new XElement("hostname", m.Name.ToLowerInvariant()), new XElement("domain", DemoData.DomainOf(m.Site)), new XElement("timezone", "Europe/Berlin")),
            new XElement("interfaces", Port("wan", "igc0", "WAN", new XElement("ipaddr", "dhcp")), Port("lan", "igc1", "LAN", new XElement("ipaddr", m.Ip), new XElement("subnet", 24))),
            new XElement("OPNsense", parts), new XElement("revision", new XElement("username", by), new XElement("description", text), at is { } t ? new XElement("time", t.ToUnixTimeSeconds()) : null));
        return Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?>\n" + root + "\n");
    }

    public static string Checksum(DemoMachine m) => Convert.ToHexStringLower(SHA256.HashData(Config(m)));

    /// <summary>Schnittstellen mit ihrem mittleren Verkehr in Bit pro Sekunde (ab 0.83.0).</summary>
    private static readonly (string Name, string Label, int Type, long Speed, long Mean, long Errors)[] Ports =
    [
        ("igc0", "WAN", 6, 1_000_000_000, 38_000_000, 0), ("igc1", "LAN", 6, 2_500_000_000, 61_000_000, 214), ("igc2", "Mobilfunk", 6, 0, 0, 0), ("vlan040", "Gäste-WLAN", 135, 1_000_000_000, 7_400_000, 0), ("wg0", "Außendienst", 131, 0, 2_100_000, 0), ("lo0", "", 24, 0, 40_000, 0),
    ];

    public static AgentPortsDto ReadPorts(DemoMachine m, DateTimeOffset now) => new(now, (long)TimeSpan.FromDays(41).TotalSeconds, [.. Ports.Select((p, i) => new SnmpInterfaceDto(i + 1, p.Name, p.Label.Length > 0 ? p.Label : null, p.Type, p.Speed,
        p.Type is 6 or 135 ? $"02:00:5E:{m.Site:X2}:FF:{(p.Type == 135 ? 2 : i + 1):X2}" : null, true, p.Mean > 0 ? "up" : "down", DemoNetworkDevices.Bytes(p.Mean, i, now), DemoNetworkDevices.Bytes(p.Mean / 3, i + 5, now), true, p.Errors, 0, 0, 0, p.Speed > 0 ? true : null))],
        new(18 + now.Minute % 9, 2_900_000_000, 8_400_000_000, 52, [new("/", 118_000_000_000, 96_000_000_000)], [new("fan", "Lüfter 1", "2.150 U/min", "ok")], 0), null, Talkers(m, now));

    /// <summary>Die Geräte mit dem meisten Verkehr ins Internet.</summary>
    private static List<TalkerDto> Talkers(DemoMachine m, DateTimeOffset now)
    {
        var lan = m.Ip[..m.Ip.LastIndexOf('.')];
        return [.. new[] { (12, 22_000_000.0, 3_100_000.0), (40, 9_400_000, 800_000), (21, 4_100_000, 1_900_000), (61, 1_200_000, 240_000) }.Select((t, i) => new TalkerDto($"{lan}.{t.Item1}", (long)DemoNetworkDevices.Rate((long)t.Item2, i, now), (long)DemoNetworkDevices.Rate((long)t.Item3, i + 3, now)))];
    }

    /// <summary>Verkehr der letzten drei Tage und der aktuelle Stand.</summary>
    public static void AddPorts(Data.BastionDbContext db, DemoMachine m, DateTimeOffset now)
    {
        for (var at = now.AddDays(-3); at <= now; at = at.AddMinutes(10))
            db.AgentTraffic.Add(new() { AgentId = m.Id, AtUtc = at, RatesJson = NetworkDevices.NetworkTraffic.Serialize(Ports.Select((p, i) => new NetworkDevices.TrafficRate(i + 1, (long)DemoNetworkDevices.Rate(p.Mean, i, at), (long)DemoNetworkDevices.Rate(p.Mean / 3, i + 5, at)))) });
        var ports = ReadPorts(m, now);
        db.AgentPorts.Add(new() { AgentId = m.Id, DataUtc = now, DataJson = JsonSerializer.Serialize(new NetworkDevices.NetworkDeviceData(new(null, null, ports.UptimeSeconds, null, null, null, now), ports.Interfaces!, null, ports.Load, ports.Talkers)) });
    }

    public static AgentActionResult Backup(DemoMachine m, DateTimeOffset now)
    {
        var (_, text, by, at) = DemoOpnSense.Config(m);
        return Answer(Config(m), text, by, at ?? now.AddDays(-2));
    }

    /// <summary>Zwei frühere Stände: vor dem zweiten Notebook im VPN und vor der Kamera.</summary>
    private static (string Title, string Account, int Days, string[] Without)[] History => [(LastTunnel, "root", 9, [LastChange.Split('„', '“')[1]]), ("Unbound DNS: Eintrag geändert", "technik", 31, [LastChange.Split('„', '“')[1], "DO-NB-02", "Kamera Rampe 2"])];
    public static IEnumerable<(AgentActionResult State, DateTimeOffset At)> Older(DemoMachine m, DateTimeOffset now) => History.Select(h => (Answer(Config(m, h.Title, h.Account, h.Without), h.Title, h.Account, now.AddDays(-h.Days)), now.AddDays(-h.Days)));

    private static object?[][] States(DemoMachine m, DateTimeOffset now)
    {
        var rows = new List<object?[]> { new object?[] { LastChange, "root", now.AddDays(-2), "Aktuell", "ok", Config(m).Length, Checksum(m) } };
        foreach (var h in History)
        {
            var text = Config(m, h.Title, h.Account, h.Without);
            rows.Add([h.Title, h.Account, now.AddDays(-h.Days), "Früherer Stand", "", text.Length, Convert.ToHexStringLower(SHA256.HashData(text))]);
        }
        return [.. rows];
    }

    private static AgentActionResult Answer(byte[] plain, string title, string account, DateTimeOffset changed)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true)) gzip.Write(plain);
        return new(true, "", JsonSerializer.Serialize(new
        {
            title, account, changed, version = "OPNsense " + Version, sha256 = Convert.ToHexStringLower(SHA256.HashData(plain)), data = Convert.ToBase64String(packed.ToArray()),
        }));
    }

    public static InventoryDto Build(DemoMachine m, DateTimeOffset now)
    {
        var lan = m.Ip[..m.Ip.LastIndexOf('.')];
        var guest = lan[..lan.LastIndexOf('.')] + ".40";
        var outside = DemoOpnSense.Outside(m);
        string Card(int n) => $"02:00:5E:{m.Site:X2}:FF:{n:X2}";
        var updates = new UpdateStateDto(now.AddHours(-3), "opnsense",
            [new("opnsense:opnsense", "opnsense", null, null, null, null, "available", null, false, "OPNsense", Version, Newer), new("opnsense:os-acme-client", "os-acme-client", null, null, null, null, "available", null, false, "OPNsense", "4.10", "4.11"), new("opnsense:kernel", "kernel", null, null, null, null, "available", null, true, "OPNsense", Version, Newer)],
            [], null, 0, null, null, false, true);
        var snapshots = new Dictionary<string, object>
        {
            [AgentActions.Updates] = updates,
            [AgentActions.SystemNetwork] = new SystemNetworkDto(["127.0.0.1"], [DemoData.DomainOf(m.Site)], null, [new("0.0.0.0/0", "198.51.100.1", "igc0", null), new(lan + ".0/24", null, "igc1", null), new(guest + ".0/24", null, "vlan040", null), new("10.99.0.0/24", null, "wg0", null)], []),
            [AgentActions.SystemPorts] = new List<OpenPortDto> { new("TCP", 22, "Alle", false, "sshd"), new("TCP", 53, "Alle", false, "unbound"), new("UDP", 53, "Alle", false, "unbound"), new("TCP", 443, "Alle", false, "lighttpd"), new("UDP", 51820, "Alle", false, "Kernel"), new("UDP", 123, "Alle", false, "ntpd") },
            ["opn.system"] = DemoAreas.Rows("title value state tone", ["Version", "OPNsense " + Version], ["Name der Reihe", "Beispielhafter Biber"], ["Reihe", "26.7"], ["Edition", "Community"], ["Updates", "3 verfügbar", "Verfügbar", "warn"],
                ["Zuletzt gesucht", now.AddHours(-3).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture)], ["Update braucht Neustart", "Ja"], ["FreeBSD", "15.1-RELEASE-p1"], ["Name", $"{m.Name.ToLowerInvariant()}.{DemoData.DomainOf(m.Site)}"], ["Firewall-Regeln", "10"]),
            ["opn.interfaces"] = DemoAreas.Rows("title device state tone ipv4 kind speed mac mtu key",
                ["WAN", "igc0", "Verbunden", "ok", outside + "/24", "DHCP", "1 Gbit/s", Card(1), 1500, "wan"], ["LAN", "igc1", "Verbunden", "ok", m.Ip + "/24", "Fest", "2,5 Gbit/s", Card(2), 1500, "lan"], ["Gäste-WLAN", "vlan040", "Verbunden", "ok", guest + ".1/24", "Fest", "2,5 Gbit/s", Card(2), 1500, "opt1"],
                ["Mobilfunk", "igc2", "Getrennt", "warn", null, "DHCP", null, Card(3), 1500, "opt2"], ["Außendienst", "wg0", "Verbunden", "ok", "10.99.0.1/24", "Fest", null, null, 1420, "opt3"]),
            ["opn.gateways"] = DemoAreas.Rows("title address interface state tone delay jitter loss default about", ["WAN_DHCP", "198.51.100.1", "WAN", "Erreichbar", "ok", "8,4 ms", "0,9 ms", "0 %", "Ja", "Glasfaser"], ["MOBIL_DHCP", null, "Mobilfunk", "Ausgefallen", "bad", null, null, "100 %", "Nein", "Ersatzleitung"]),
            ["opn.vpn"] = DemoAreas.Rows("title kind tunnel state tone remote last received sent",
                ["DO-NB-01", "WireGuard", "Außendienst", "Verbunden", "ok", "203.0.113.48:51820", now.AddMinutes(-1), 482L << 20, 1900L << 20], ["DO-NB-02", "WireGuard", "Außendienst", "Getrennt", "", null, now.AddDays(-26), 96L << 20, 310L << 20], ["Kassel", "IPsec", "con1", "Verbunden", "ok", "203.0.113.90", null, 7400L << 20, 5200L << 20]),
            ["opn.plugins"] = DemoAreas.Rows("title version newer state tone about source ident", ["acme-client", "4.10", "4.11", "Update auf 4.11", "warn", "ACME Client", "OPNsense", "os-acme-client"], ["wol", "2.5_2", null, "Aktuell", "ok", "Wake on LAN Service", "OPNsense", "os-wol"]),
            [SystemAreas.FirewallHistory] = DemoAreas.Rows("title account changed state tone size sha256", States(m, now)),
        }.ToDictionary(s => s.Key, s => JsonSerializer.Serialize(s.Value, JsonSerializerOptions.Web));
        long total = m.Ram * DemoInventory.GB, disk = m.Disk * 1_000_000_000L;
        return new(m.Name, m.Platform, "OPNsense " + Version, Version, "x64", m.Cpu, m.Cores, total, DemoInventory.AgentVersion, "go-freebsd-x64",
            new(m.Maker, m.Model, "DEMO" + (40000 + m.Index * 73), DemoData.DomainOf(m.Site), "Server", "root", now.AddDays(-34), "FreeBSD 15.1-RELEASE-p1", Version, "Europe/Berlin", false, null, VirtualKinds.None),
            [new("/", null, "zfs", disk, (long)(disk * (1 - m.Used)), true, true)],
            [new("igc0", Card(1), [outside], true), new("igc1", Card(2), [m.Ip], true)],
            new(null, false, [], [], OsUpdates: 3, OsUpdateList: updates.Available),
            [.. Packages.Select((p, i) => new SoftwareDto("pkg:" + p.Name, p.Name, p.Version, null, null, "pkg", "machine", null, DateOnly.FromDateTime(now.AddDays(-34 - i).DateTime), (2 + i * 3) * DemoInventory.MB, p.Name.StartsWith("os-", StringComparison.Ordinal), Detail: p.Text))],
            [.. Services.Select((s, i) => new ServiceDto(s.Name, s.Text, s.On ? "running" : "stopped", s.On ? "auto" : "manual", s.On ? 700 + i * 311 : 0, null, null))],
            new(new(m.Cpu, m.Cores, m.Cores, 1, "x64", "Beispiel Systems", "1.21.1", "2026-05-12", m.Maker, m.Model, null),
                [new("igc0", "Beispiel 2.5-Gigabit Ethernet", "ethernet", true, Card(1), [outside], ["198.51.100.1"], ["127.0.0.1"], 1_000_000_000, true, null, true, [24]), new("igc1", "Beispiel 2.5-Gigabit Ethernet", "ethernet", true, Card(2), [m.Ip], [], [], 2_500_000_000, false, null, false, [24])],
                [new("DIMM 1", total, "DDR5", 4800, "Beispiel Memory", "BX-8G")], [], []),
            new("local", null, [new("root", "System Administrator", true, true, true, now.AddDays(-300), now.AddDays(-2), null), new("technik", "Technik", true, true, false, now.AddDays(-90), now.AddDays(-31), null)]),
            Snapshots: snapshots, Small: Small);
    }
}
