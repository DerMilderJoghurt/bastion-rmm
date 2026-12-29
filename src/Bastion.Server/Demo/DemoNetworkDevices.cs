using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Router, Switches, Drucker und alles andere ohne Agent. Die Messwerte entstehen aus einer Formel, deshalb passen Verlauf, Zähler und spätere Abfragen zusammen.</summary>
internal static class DemoNetworkDevices
{
    /// <param name="Ports">Name, Bit pro Sekunde und wie viel im Schnitt hindurchgeht (0 = nichts angeschlossen).</param>
    private sealed record Spec(string Name, int Site, string Kind, int Host, string Model, (string Name, long Speed, long Mean)[] Ports, bool Router = false, bool Online = true, int Web = 443, string Notes = "", bool Ping = true, bool Ssh = false, bool MikroTik = false, bool Vmware = false)
    {
        public Guid Id { get; } = DemoData.Id("network:" + Name);
        public string Ip => $"10.{20 + Site}.10.{Host}";
        public string Mac => $"02:00:5E:{Site:X2}:01:{Host:X2}";
        public bool Firebox => Kind == "firewall";
        public bool Snmp => !Router && !Ssh && !MikroTik && !Vmware && Kind is not ("camera" or "phone");
    }

    private const long G = 1_000_000_000, M = 1_000_000;
    private static (string, long, long)[] Switch(int used) => [.. Enumerable.Range(1, 24).Select(i => ($"Port {i}", G, i <= used ? (3 + i * 7 % 40) * M : 0)), ("Uplink 1", 10 * G, 320 * M), ("Uplink 2", 10 * G, 0)];

    private static readonly Spec[] All =
    [
        new("Firewall Hannover", 0, "firewall", 1, "WatchGuard Firebox M290", [("WAN", G, 84 * M), ("LAN", 10 * G, 160 * M), ("Gäste", G, 9 * M), ("VPN", G, 12 * M)]),
        new("Switch Serverraum", 0, "switch", 2, "Beispiel Switch 24G", Switch(19)), new("Switch Halle", 0, "switch", 3, "Beispiel Switch 24G", Switch(8), Notes: "Hängt über der Schaltwarte, Leiter nötig."),
        new("WLAN Büro", 0, "accesspoint", 5, "Beispiel Access Point 6E", [("eth0", 2 * G + 500 * M, 42 * M), ("wifi0", G, 31 * M), ("wifi1", G, 11 * M)]),
        new("USV Serverraum", 0, "ups", 7, "Beispiel USV 3000", [("eth0", 100 * M, 2000)]), new("Drucker Verwaltung", 0, "printer", 40, "Beispiel Farbdrucker 4500", [("eth0", G, 300_000)], Web: 80),
        new("NAS Archiv", 0, "nas", 8, "Beispiel NAS 8-Bay", [("bond0", 2 * G, 210 * M)]),
        new("HAN-VC-01", 0, "hypervisor", 20, "VMware vCenter Server", [], Vmware: true), new("HAN-ESX-01", 0, "hypervisor", 21, "Beispiel Systems Rack Server R2 G10", [], Vmware: true), new("DO-ESX-01", 5, "hypervisor", 23, "Beispiel Systems Tower Server T1", [], Vmware: true, Notes: "Einzelner Host ohne vCenter."),
        new("Firewall Kanzlei", 2, "firewall", 1, "WatchGuard Firebox T45", [("WAN", G, 22 * M), ("LAN", G, 35 * M)]), new("Switch Kanzlei", 2, "switch", 2, "Beispiel Switch 24G", Switch(14)),
        new("NAS Kanzlei", 2, "nas", 8, "Beispiel NAS 4-Bay", [("eth0", G, 38 * M), ("eth1", G, 4 * M)], Ssh: true, Notes: "Hat kein SNMP, Bastion liest es per SSH."),
        new("Drucker Empfang", 2, "printer", 40, "Beispiel Farbdrucker 4500", [("eth0", G, 210_000)], Web: 80),
        new("Router Lager", 1, "router", 1, "MikroTik RB4011iGS+", [], MikroTik: true, Notes: "Älteres RouterOS, hier geht nur SSH."), new("Router Hotel", 3, "router", 1, "MikroTik hAP ax³", [], MikroTik: true), new("WLAN Lobby", 3, "accesspoint", 5, "Beispiel Access Point 6E", [("eth0", G, 66 * M), ("wifi0", G, 64 * M)]),
        new("WLAN Etage 2", 3, "accesspoint", 6, "Beispiel Access Point 6E", [("eth0", G, 0), ("wifi0", G, 0)], Online: false, Notes: "Netzteil getauscht, meldet sich gelegentlich ab."), new("Kamera Parkplatz", 3, "camera", 60, "Beispiel Kamera 4K", []),
        new("Anzeige Rezeption", 3, "display", 61, "Beispiel Display 55", [("eth0", 100 * M, 0)], Online: false, Web: 80, Ping: false, Notes: "Lässt sich nicht anpingen, Bastion fragt es über SNMP ab."),
        new("Router Praxis", 4, "router", 1, "Beispiel-Box 7690", [], Router: true), new("Drucker Praxis", 4, "printer", 40, "Beispiel Laserdrucker 2400", [("eth0", 100 * M, 90_000)], Web: 80),
        new("Firewall Dortmund", 5, "firewall", 1, "WatchGuard Firebox M390", [("WAN1", 10 * G, 380 * M), ("WAN2", G, 0), ("LAN", 10 * G, 910 * M), ("DMZ", 10 * G, 140 * M)]), new("Core-Switch", 5, "switch", 2, "Beispiel Switch 48X", Switch(22)),
        new("DO-PVE-01 Fernwartung", 5, "bmc", 9, "Beispiel Fernwartungskarte", [("eth0", G, 40_000)]), new("Telefonanlage", 5, "pbx", 12, "Beispiel PBX", [("eth0", G, 3 * M)]),
        new("Router Kassel", 6, "router", 1, "Beispiel-Box 7690", [], Router: true), new("Router München", 7, "router", 1, "Beispiel-Box 5690", [], Router: true),
        new("Router Backstube", 8, "router", 1, "Beispiel-Box 7590", [], Router: true), new("Router Berlin", 9, "router", 1, "Beispiel-Box 5690", [], Router: true), new("Drucker Pläne A1", 9, "printer", 41, "Beispiel Plotter A1", [("eth0", G, 120_000)], Web: 80),
    ];

    /// <summary>Antwortet unter dieser Adresse gerade niemand?</summary>
    public static bool Down(string address) => All.Any(s => !s.Online && s.Ip == address);

    public static async Task CreateAsync(IServiceProvider services, BastionDbContext db, DemoData.World w)
    {
        DemoMikroTik.Reset();
        DemoVsphere.Reset(w.Now);
        DemoOpnSense.Reset();
        var secrets = services.GetRequiredService<NetworkDeviceSecrets>();
        foreach (var s in All)
        {
            var site = w.Sites[s.Site];
            var monitor = Monitor(w, s.Site);
            var data = Read(s, w.Now);
            var device = new NetworkDeviceEntity
            {
                Id = s.Id, CustomerId = site.CustomerId, SiteId = site.Id, Name = s.Name, Host = s.Ip, Kind = s.Kind, MonitorId = monitor.Id, WebPort = s.Web, Ping = s.Ping, Snmp = s.Snmp, Tr064 = s.Router, SnmpVersion = "3", SnmpPort = 161,
                SnmpUser = s.Snmp ? "bastion" : "", SnmpLevel = SnmpOptions.AuthPriv, SnmpAuth = "SHA-256", SnmpPrivacy = "AES-256", Tr064User = s.Router ? "bastion" : "", Ssh = s.Ssh, SshUser = s.Ssh ? "bastion" : "", SshHostKey = s.Ssh ? DemoSsh.HostKey : null, AutoRefresh = s.Snmp || s.Ssh || s.MikroTik || s.Vmware, RefreshMinutes = 5, Online = s.Online, CheckedUtc = w.Now,
                LastSeenUtc = s.Online ? w.Now : w.Now.AddHours(-31), PingMs = s.Online ? .6 + s.Host % 7 * .3 : null, Failures = s.Online ? 0 : 40, Problem = s.Online ? null : s.Ping ? "Antwortet nicht auf Ping" : "SNMP: Keine Antwort", Ip = s.Ip, Mac = s.Mac, DataJson = JsonSerializer.Serialize(data),
                DataUtc = w.Now, RefreshedUtc = w.Now, Notes = s.Notes, Tags = s.Kind is "firewall" ? ["Kritisch"] : [], CreatedUtc = w.Now.AddDays(-300),
            };
            if (s.MikroTik)
            {
                // Das ältere Gerät im Lager kennt kein REST.
                (device.Ssh, device.SshUser, device.SshHostKey, device.SshSystem) = (true, DemoMikroTik.User, DemoMikroTik.HostKey, NetworkDevices.MikroTik.RouterOsSystem.Id);
                (device.Rest, device.RestUser, device.RestCertificate) = (s.Ip == DemoMikroTik.HotelHost, DemoMikroTik.User, s.Ip == DemoMikroTik.HotelHost ? DemoMikroTik.Certificate : null);
            }
            if (s.Vmware) (device.Vmware, device.VmwareUser, device.VmwareCertificate) = (true, s.Ip == DemoVsphere.Alone ? "bastion" : DemoVsphere.User, DemoVsphere.Certificate);
            secrets.Write(device, s.Vmware ? new(VmwarePassword: DemoVsphere.Password) : s.MikroTik ? new(SshPassword: DemoMikroTik.Password, RestPassword: device.Rest ? DemoMikroTik.Password : null) : s.Ssh ? DemoSsh.Secrets : new(null, s.Snmp ? "beispiel-auth" : null, s.Snmp ? "beispiel-privat" : null, s.Router ? "beispiel-router" : null));
            db.NetworkDevices.Add(device);
            if (s.Vmware) await DemoVsphere.AddAsync(services, db, device, w.Now);
            if (s.MikroTik) await DemoMikroTik.AddAsync(services, db, device, w.Now, w.Staff[0].Username);
            if (s.Snmp || s.Ssh || s.MikroTik) for (var at = w.Now.AddDays(-3); at < w.Now; at = at.AddMinutes(10)) db.NetworkDeviceSamples.Add(new() { DeviceId = s.Id, AtUtc = at, RatesJson = NetworkTraffic.Serialize(Rates(s, at)) });
            if (s.Snmp)
            {
                var values = Walk(s.Id, w.Now.AddDays(-2));
                db.SnmpWalks.Add(new() { DeviceId = s.Id, AtUtc = w.Now.AddDays(-2), By = w.Staff[0].Username, Count = values.Count, Data = SnmpReading.Pack(values), MacsJson = SwitchPorts.Json(values) });
            }
        }
        DemoMikroTik.AddRuns(db, [.. db.NetworkDevices.Local.Where(d => d.SshSystem == NetworkDevices.MikroTik.RouterOsSystem.Id)], w.Now, w.Staff[0].Username);
        foreach (var m in w.Machines.Where(m => m.Firewall)) DemoFirewall.AddPorts(db, m, w.Now);
        await DemoOpnSense.AddAsync(services.GetRequiredService<ConfigBackups>(), db, [.. w.Machines.Where(m => m.Firewall)], w.Now, w.Staff[0].Username);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>Wer am Standort nachsieht: am liebsten ein Server, der immer an ist.</summary>
    internal static DemoMachine Monitor(DemoData.World w, int site) => w.Machines.Where(m => m.Site == site && m.Online).OrderByDescending(m => m.IsServer).First();

    private const double Day = 86400;
    private static readonly DateTimeOffset Start = new(2026, 1, 5, 0, 0, 0, TimeSpan.Zero);
    /// <summary>Tagsüber viel, nachts wenig.</summary>
    internal static double Rate(long mean, int seed, DateTimeOffset at) => mean * (1 + .7 * Math.Sin(2 * Math.PI * ((at - Start).TotalSeconds / Day - .3)) + .12 * Math.Sin((at - Start).TotalSeconds / (700 + seed * 13)));
    internal static ulong Bytes(long mean, int seed, DateTimeOffset at)
    {
        double t = (at - Start).TotalSeconds, slow = 2 * Math.PI / Day, fast = 1.0 / (700 + seed * 13);
        return (ulong)Math.Max(0, mean / 8.0 * (t - .7 * Math.Cos(slow * t - .6 * Math.PI) / slow - .12 * Math.Cos(fast * t) / fast + Day));
    }

    private static IEnumerable<TrafficRate> Rates(Spec s, DateTimeOffset at) => s.MikroTik ? DemoMikroTik.Rates(s.Ip, at) : s.Ports.Select((p, i) => new TrafficRate(s.Ssh ? SshText.Index(p.Name) : i + 1, (long)Rate(p.Mean, i, at), (long)Rate(p.Mean / 3, i + 5, at)));

    private static NetworkDeviceData Read(Spec s, DateTimeOffset now)
    {
        var system = new SnmpSystemDto(s.Name.Replace(' ', '-'), s.Firebox ? s.Model.Split(' ')[^1] : $"{s.Model}, Firmware 4.{s.Host}.2", (long)(now - Start).TotalSeconds % 11_000_000, "technik@systemhaus.example", DemoData.Places[s.Site].City, (s.Firebox ? "1.3.6.1.4.1.3097.1.5." : "1.3.6.1.4.1.99999.1.") + s.Host, now);
        if (s.Router) return new(null, [], Router(s, now));
        if (s.Ssh || s.MikroTik)
        {
            var read = s.MikroTik ? DemoMikroTik.Read(s.Ip, now) : DemoSsh.Read(Output(s, now), now);
            return new(read.System, read.Interfaces!, null, read.Load, Ssh: read.Facts);
        }
        if (!s.Snmp) return new(null, [], null);
        return new(system, [.. s.Ports.Select((p, i) => new SnmpInterfaceDto(i + 1, p.Name, i == 2 && s.Kind == "switch" ? "Server" : null, 6, p.Speed, s.Mac, true, p.Mean > 0 ? "up" : "down", Bytes(p.Mean, i, now), Bytes(p.Mean / 3, i + 5, now), true, i == 4 && s.Kind == "switch" ? 318 : 0, 0, 0, 0))], null);
    }

    private static string Output(Spec s, DateTimeOffset now) => DemoSsh.Nas(s.Name.ToLowerInvariant().Replace(' ', '-'), s.Model, s.Mac, (long)(now - Start).TotalSeconds % 11_000_000, [.. s.Ports.Select((p, i) => (p.Name, p.Speed, Bytes(p.Mean, i, now), Bytes(p.Mean / 3, i + 5, now)))], now);

    /// <summary>Antwort auf Befehle per SSH, wie sie sonst der überwachende Agent schickt.</summary>
    public static SshAnswer Answer(SshOrder order, DateTimeOffset now) => DemoMikroTik.Answer(order, now) ?? DemoSsh.Answer(order, All.FirstOrDefault(s => s.Ssh && s.Online && s.Ip == order.Host) is { } s ? Output(s, now) : null);

    private static Tr064Dto Router(Spec s, DateTimeOffset now)
    {
        var hosts = DemoMachine.All().Where(m => m.Site == s.Site).Select(m => new Tr064HostDto(m.Name, m.Ip, m.MacAddress, m.Online, m.Laptop ? "802.11" : "Ethernet", false))
            .Concat([new("Fernseher", $"10.{20 + s.Site}.10.70", $"02:00:5E:{s.Site:X2}:02:46", true, "802.11", false), new("Handy", $"10.{20 + s.Site}.10.71", $"02:00:5E:{s.Site:X2}:02:47", false, "802.11", false)]).ToList();
        return new(s.Name, "Beispiel", s.Model, "8.20", "BSP" + (7000 + s.Site), (long)(now - Start).TotalSeconds % 3_000_000, true, DemoData.Places[s.Site].PublicIp, (long)(now - Start).TotalSeconds % 900_000, 250 * M, 40 * M, hosts, null,
            new([Tr064Actions.Reboot, Tr064Actions.Reconnect, Tr064Actions.Wlan, Tr064Actions.Wake, Tr064Actions.Block, Tr064Actions.UpdateSearch, Tr064Actions.UpdateInstall, Tr064Actions.ForwardAdd, Tr064Actions.ForwardRemove, Tr064Actions.Plug],
                [new(0, "Beispielnetz", true, false, "2400", "6"), new(1, "Beispielnetz", true, false, "5000", "44"), new(2, "Gästenetz", s.Site != 8, true, "2400", "6")], new(s.Site == 7, s.Site == 7 ? "8.25" : null, s.Site == 7 ? "UpdateAvailable" : "NoUpdate"),
                [new(null, 8443, "TCP", 8443, $"10.{20 + s.Site}.10.10", true, "Kundenportal")], [new("11657 0" + s.Site, "Kaffeemaschine", true, true, 3.4)]));
    }

    /// <summary>Antwort auf eine Abfrage, wie sie sonst der überwachende Agent schickt.</summary>
    public static NetDeviceResult Answer(NetDeviceTarget target, DateTimeOffset now)
    {
        if (All.FirstOrDefault(s => s.Id == target.Id || s.Ip == target.Host) is not { } s) return new(target.Id, target.Host, null, 1.2, target.Snmp is not null, null, target.Tr064 is not null, null, target.Snmp is null ? null : new("Beispiel", "Beispielgerät", 86400, null, null, null, now), [], null);
        if (!s.Online) return new(target.Id, s.Ip, s.Mac, null, false, target.Snmp is null ? null : "Keine Antwort", false, null);
        var data = target.Full && !s.Ssh && !s.MikroTik && !s.Vmware ? Read(s, now) : null;
        return new(target.Id, s.Ip, s.Mac, Math.Round(.6 + s.Host % 7 * .3 + now.Second % 5 * .1, 1), target.Snmp is not null, null, target.Tr064 is not null, null, data?.System, data?.Interfaces, data?.Tr064);
    }

    /// <summary>Alle SNMP-Werte in der Form der Standard-MIBs.</summary>
    /// <param name="host">Adresse, wenn ein Check das Gerät liest, ohne dass es als Netzwerkgerät gemeint ist.</param>
    public static List<SnmpValueDto> Walk(Guid device, DateTimeOffset now, string? host = null)
    {
        if ((All.FirstOrDefault(s => s.Id == device) ?? All.FirstOrDefault(s => s.Ip == host)) is not { } s) return [];
        var data = Read(s, now);
        if (data.System is not { } sys) return [];
        const string mib = "1.3.6.1.2.1.";
        var list = new List<SnmpValueDto>
        {
            new(mib + "1.1.0", SnmpTypes.Text, sys.Description!), new(mib + "1.2.0", SnmpTypes.Oid, sys.ObjectId!), new(mib + "1.3.0", SnmpTypes.Ticks, (sys.UptimeSeconds * 100).ToString()!), new(mib + "1.4.0", SnmpTypes.Text, sys.Contact!),
            new(mib + "1.5.0", SnmpTypes.Text, sys.Name!), new(mib + "1.6.0", SnmpTypes.Text, sys.Location!), new(mib + "1.7.0", SnmpTypes.Integer, "78"), new(mib + "2.1.0", SnmpTypes.Integer, data.Interfaces.Count.ToString()),
        };
        void Column(string oid, string type, Func<SnmpInterfaceDto, string> value) => list.AddRange(data.Interfaces.Select(i => new SnmpValueDto($"{mib}{oid}.{i.Index}", type, value(i))));
        Column("2.2.1.1", SnmpTypes.Integer, i => i.Index.ToString()); Column("2.2.1.2", SnmpTypes.Text, i => i.Name); Column("2.2.1.3", SnmpTypes.Integer, i => i.Type.ToString()); Column("2.2.1.5", SnmpTypes.Gauge, i => Math.Min(i.Speed, uint.MaxValue).ToString());
        Column("2.2.1.6", SnmpTypes.Hex, i => i.Mac!); Column("2.2.1.7", SnmpTypes.Integer, _ => "1"); Column("2.2.1.8", SnmpTypes.Integer, i => i.Status == "up" ? "1" : "2"); Column("2.2.1.14", SnmpTypes.Counter, i => i.InErrors.ToString());
        Column("31.1.1.1.1", SnmpTypes.Text, i => i.Name); Column("31.1.1.1.6", SnmpTypes.Counter64, i => i.InBytes.ToString()!); Column("31.1.1.1.10", SnmpTypes.Counter64, i => i.OutBytes.ToString()!); Column("31.1.1.1.15", SnmpTypes.Gauge, i => (i.Speed / M).ToString());
        if (s.Kind == "switch")
        {
            // Ein Gerät je Anschluss, der Rest des Standorts hinter dem Uplink.
            var here = DemoMachine.All().Where(m => m.Site == s.Site).Select(m => m.MacAddress).Concat(All.Where(o => o.Site == s.Site && o != s).Select(o => o.Mac)).Distinct().ToList();
            var ports = data.Interfaces.Where(i => i.Status == "up" && i.Speed <= G).Select(i => i.Index).ToList();
            var mine = here.Skip(s.Host % 3).Where((_, i) => i % 2 == s.Host % 2).Take(ports.Count).ToList();
            for (var i = 0; i < here.Count; i++)
            {
                var at = string.Join('.', here[i].Split(':').Select(x => Convert.ToInt32(x, 16)));
                var port = mine.IndexOf(here[i]) is >= 0 and var k ? ports[k] : data.Interfaces.First(x => x.Speed > G).Index;
                list.AddRange([new($"{mib}17.4.3.1.2.{at}", SnmpTypes.Integer, port.ToString()), new($"{mib}17.4.3.1.3.{at}", SnmpTypes.Integer, "3")]);
            }
            list.AddRange(data.Interfaces.Select(i => new SnmpValueDto($"{mib}17.1.4.1.2.{i.Index}", SnmpTypes.Integer, i.Index.ToString())));
        }
        if (s.Kind == "ups")
            list.AddRange([new(mib + "33.1.1.1.0", SnmpTypes.Text, "Beispiel"), .. Enumerable.Range(1, 3).Select(i => new SnmpValueDto($"{mib}33.1.4.4.1.5.{i}", SnmpTypes.Integer, (22 + i * 6 + now.Minute % 5).ToString())), new(mib + "33.1.1.2.0", SnmpTypes.Text, s.Model), new(mib + "33.1.2.1.0", SnmpTypes.Integer, "2"), new(mib + "33.1.2.3.0", SnmpTypes.Integer, "46"), new(mib + "33.1.2.4.0", SnmpTypes.Integer, "100"), new(mib + "33.1.2.7.0", SnmpTypes.Integer, "24")]);
        if (s.Kind == "printer")
            list.AddRange([new(mib + "43.5.1.1.16.1", SnmpTypes.Text, s.Model), new(mib + "43.10.2.1.4.1.1", SnmpTypes.Counter, "48213"), new(mib + "43.11.1.1.6.1.1", SnmpTypes.Text, "Toner Schwarz"), new(mib + "43.11.1.1.8.1.1", SnmpTypes.Integer, "100"), new(mib + "43.11.1.1.9.1.1", SnmpTypes.Integer, "23")]);
        if (s.Firebox) list.AddRange(Firebox(s, sys, now));
        // Werte, für die erst die MIB des Herstellers Namen bringt.
        if (s.Kind == "nas")
            for (var disk = 0; disk < 8; disk++)
                list.AddRange([new($"1.3.6.1.4.1.6574.2.1.1.2.{disk}", SnmpTypes.Text, $"Disk {disk + 1}"), new($"1.3.6.1.4.1.6574.2.1.1.5.{disk}", SnmpTypes.Integer, "1"), new($"1.3.6.1.4.1.6574.2.1.1.6.{disk}", SnmpTypes.Integer, (31 + disk % 4).ToString())]);
        return list;
    }

    /// <summary>Was eine WatchGuard Firebox über sich verrät, siehe WatchGuardFacts. In Dortmund laufen zwei als FireCluster, dort läuft bald die Lizenz ab.</summary>
    private static IEnumerable<SnmpValueDto> Firebox(Spec s, SnmpSystemDto sys, DateTimeOffset now)
    {
        const string root = "1.3.6.1.4.1.3097.";
        static string When(DateTimeOffset t) => t.UtcDateTime.ToString("ddd, MMM dd yyyy hh:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture);
        static string Clock(DateTimeOffset t) => t.UtcDateTime is var u ? $"{u.Year:X4}{u.Month:X2}{u.Day:X2}{u.Hour:X2}{u.Minute:X2}{u.Second:X2}002B0000" : "";
        var (cluster, busy) = (s.Site == 5, Rate(100, s.Site, now) / 100);
        List<SnmpValueDto> list =
        [
            new("1.3.6.1.2.1.25.1.1.0", SnmpTypes.Ticks, (sys.UptimeSeconds * 100).ToString()!), new("1.3.6.1.4.1.2021.4.5.0", SnmpTypes.Integer, "4008000"), new("1.3.6.1.4.1.2021.4.6.0", SnmpTypes.Integer, (1_900_000 - s.Site * 90_000).ToString()),
            new("1.3.6.1.4.1.2021.4.14.0", SnmpTypes.Integer, "120000"), new("1.3.6.1.4.1.2021.4.15.0", SnmpTypes.Integer, "340000"),
            new(root + "6.1.1.0", SnmpTypes.Hex, Clock(now)), new(root + "6.1.3.0", SnmpTypes.Text, $"<gav_version:2026122>({When(now.AddHours(-3))})"), new(root + "6.1.4.0", SnmpTypes.Text, $"<ips_version:18.454>({When(now.AddDays(-5))})"),
            new(root + "6.1.5.0", SnmpTypes.Text, $"<feature key>(SUPPORT: {When(now.Date.AddDays(cluster ? 43 : 520 + s.Site * 40).AddSeconds(-1))})"),
            new(root + "6.3.1.0", SnmpTypes.Text, "<sysa:2026.5.2.B755029>  <sysb:2025.1.1.B723057>"), new(root + "6.3.78.0", SnmpTypes.Counter64, ((int)(1400 * busy) + 300).ToString()), new(root + "6.3.80.0", SnmpTypes.Counter64, ((int)((cluster ? 4100 : 380) * busy) + 60).ToString()),
            new(root + "6.6.1.0", SnmpTypes.Integer, cluster ? "1" : "0"),
            new(root + "6.3.9.0", SnmpTypes.Counter64, Counted(s.Site, 0, cluster ? 21_000_000 : 6_000_000)), new(root + "6.3.8.0", SnmpTypes.Counter64, Counted(s.Site, 1, cluster ? 7_400_000 : 1_900_000)),
            new(root + "6.2.1.1.0", SnmpTypes.Integer, "1"), new(root + "6.2.1.2.0", SnmpTypes.Address, $"10.{20 + s.Site}.20.50"), new(root + "6.2.1.3.0", SnmpTypes.Address, $"10.{20 + s.Site}.20.249"),
            new(root + "6.2.1.4.0", SnmpTypes.Ticks, "2880000"), new(root + "6.2.1.5.0", SnmpTypes.Gauge, (64 + s.Site * 15).ToString()),
            new(root + "6.2.3.1.0", SnmpTypes.Integer, cluster ? "1" : "0"), new(root + "6.2.3.2.0", SnmpTypes.Integer, "5"), new(root + "6.2.3.3.0", SnmpTypes.Address, "203.0.113.9"), new(root + "6.2.3.9.0", SnmpTypes.Ticks, "27360000"),
        ];
        foreach (var ((name, perSecond, active, dropped), i) in new[]
        {
            ("Internet Büro", 14_000_000, 2310, 0.0), ("Webserver", 5_600_000, 904, 0), ("VPN Standorte", 1_900_000, 412, 0), ("Telefonie", 340_000, 88, 0), ("Unhandled External Packet", 0, 0, 0.36),
            ("Gastnetz", 0, 0, 0), ("Fernwartung", 0, 0, 0), ("Drucker Homeoffice", 0, 0, 0), ("WatchGuard Web UI", 0, 0, 0),
        }.Select((p, i) => (p, i)))
            list.AddRange([new($"{root}4.2.2.1.2.{i}", SnmpTypes.Text, name), new($"{root}4.2.2.1.3.{i}", SnmpTypes.Counter64, Counted(s.Site, 2 + i, cluster ? perSecond : perSecond / 4)),
                new($"{root}4.2.2.1.14.{i}", SnmpTypes.Counter64, Counted(s.Site, 20 + i, dropped)), new($"{root}4.2.2.1.18.{i}", SnmpTypes.Gauge, ((int)((cluster ? active : active / 6) * busy)).ToString())]);
        // Wächst immer und je nach Tageszeit verschieden schnell.
        string Counted(int site, int kind, double perSecond)
        {
            var t = (now - new DateTimeOffset(now.Year, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds;
            double Wave(double seconds, double part) => part * seconds / Math.Tau * Math.Sin(Math.Tau * t / seconds + site + kind);
            return ((long)(perSecond * Math.Max(0, t + Wave(86400, 0.4) + Wave(5400, 0.3) + Wave(1300, 0.15)))).ToString();
        }
        foreach (var (peer, i) in new[] { "198.51.100.20", "203.0.113.77", "203.0.113.12" }.Take(cluster ? 3 : 2).Select((p, i) => (p, i)))
            list.AddRange([new($"{root}5.1.1.2.1.3.{i}", SnmpTypes.Address, peer), new($"{root}5.1.1.2.1.6.{i}", SnmpTypes.Counter64, (8_400_000L / (i + 1) * (s.Site + 1)).ToString()), new($"{root}5.1.1.2.1.7.{i}", SnmpTypes.Counter64, (3_100_000L / (i + 1) * (s.Site + 1)).ToString()),
                new($"{root}6.5.1.2.1.28.{i}", SnmpTypes.Counter, Counted(s.Site, 40 + i, 1500.0 / (i + 1))), new($"{root}6.5.1.2.1.29.{i}", SnmpTypes.Counter, Counted(s.Site, 50 + i, 900.0 / (i + 1))), new($"{root}6.5.1.2.1.33.{i}", SnmpTypes.Counter, Counted(s.Site, 60 + i, i == 2 ? 0.001 : 0)),
                new($"{root}6.5.1.2.1.3.{i}", SnmpTypes.Address, peer), new($"{root}6.5.1.2.1.6.{i}", SnmpTypes.Hex, Clock(Begin.AddDays(-9 + 3 * i).AddMinutes(-47 * i)))]);
        if (cluster)
            foreach (var (from, id, role, ports) in new[] { (2, "80DA00000001", 3, 100), (8, "80DA00000002", 2, 50) })
                list.AddRange([new($"{root}6.6.{from}.0", SnmpTypes.Text, id), new($"{root}6.6.{from + 1}.0", SnmpTypes.Integer, role.ToString()), new($"{root}6.6.{from + 2}.0", SnmpTypes.Integer, "100"), new($"{root}6.6.{from + 3}.0", SnmpTypes.Integer, "0"),
                    new($"{root}6.6.{from + 4}.0", SnmpTypes.Integer, ports.ToString()), new($"{root}6.6.{from + 5}.0", SnmpTypes.Integer, "100")]);
        return list;
    }

    /// <summary>Fest, sonst sähe jede Messung aus wie ein neuer Tunnel.</summary>
    private static readonly DateTimeOffset Begin = DateTimeOffset.UtcNow;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> Told = new();
    /// <summary>Meldungen, die eine Firebox von sich aus schickt: zwei gleich am Anfang, danach alle sechs Stunden.</summary>
    public static FlowAnswer Traps(string sources, DateTimeOffset now)
    {
        List<FlowPacket> packets = [];
        foreach (var source in sources.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(h => All.Any(s => s.Ip == h && s.Model.StartsWith("WatchGuard", StringComparison.Ordinal))))
        {
            if (Told.TryGetValue(source, out var last) && now - last is { TotalHours: < 6 and >= 0 }) continue;
            Told[source] = now;
            foreach (var (name, level, text) in new[] { ("Multi-WAN", 4, "Interface WAN2 is up"), ("Intrusion Prevention", 3, "Intrusion blocked, source 203.0.113.200, policy Webserver") })
                packets.Add(new(source, now.ToUnixTimeSeconds(), Convert.ToBase64String(Trap(name, level, text))));
        }
        return new(packets);

        static byte[] Trap(string name, int level, string text)
        {
            const string root = "1.3.6.1.4.1.3097.2.";
            static byte[] Tlv(byte tag, params byte[][] parts)
            {
                byte[] body = [.. parts.SelectMany(p => p)];
                return [tag, 0x82, (byte)(body.Length >> 8), (byte)body.Length, .. body];
            }
            static byte[] Words(string s) => Tlv(0x04, System.Text.Encoding.UTF8.GetBytes(s));
            static byte[] Oid(string oid) => Tlv(0x06, [0x2B, .. oid.Split('.').Skip(2).Select(int.Parse).SelectMany(n => n < 128 ? new[] { (byte)n } : [(byte)(n >> 7 | 0x80), (byte)(n & 0x7F)])]);
            static byte[] Pair(string oid, byte[] value) => Tlv(0x30, Oid(oid), value);
            byte[] zero = Tlv(0x02, [0]);
            return Tlv(0x30, Tlv(0x02, [1]), Words("demo"), Tlv(0xA7, zero, zero, zero, Tlv(0x30, Pair("1.3.6.1.6.3.1.1.4.1.0", Oid(root + "3.0.1")), Pair(root + "4.2.0", Words(name)), Pair(root + "4.4.0", Tlv(0x02, [(byte)level])), Pair(root + "4.6.0", Words(text)))));
        }
    }

    /// <summary>Was der Netzwerkscan am Standort findet: die Geräte mit Agent, die ohne und ein paar unbekannte.</summary>
    public static NetScanDto Scan(DemoMachine from, DateTimeOffset started, DateTimeOffset? finished, string id)
    {
        var hosts = DemoMachine.All().Where(m => m.Site == from.Site && m.Online).Select(m => new NetScanHostDto(m.Ip, m.MacAddress, m.Name.ToLowerInvariant(), m.Windows ? m.IsServer ? [135, 445, 3389] : [135, 445] : [22], m.Id == from.Id))
            .Concat(All.Where(s => s.Site == from.Site && s.Online).Select(s => new NetScanHostDto(s.Ip, s.Mac, s.Name.ToLowerInvariant().Replace(' ', '-'), s.Kind == "printer" ? [80, 443, 9100] : s.Kind == "camera" ? [80, 554] : [22, 80, 443], false, s.Host == 1)))
            .Append(new($"10.{20 + from.Site}.10.83", $"02:00:5E:{from.Site:X2}:02:53", "fernseher-besprechung", [8008])).Append(new($"10.{20 + from.Site}.10.91", $"02:00:5E:{from.Site:X2}:02:5B", null, [80, 1883]));
        return new(id, started, finished, 100, [$"10.{20 + from.Site}.10.0/24"], false, [.. hosts.DistinctBy(h => h.Ip).OrderBy(h => int.Parse(h.Ip.Split('.')[3]))]);
    }
}
