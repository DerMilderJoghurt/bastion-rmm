using System.Globalization;
using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>
/// Beispiele für alles im Reiter „System“ und für die Reiter mit eigenem Stand (Hyper-V, Docker, Proxmox, Sitzungen, Autostart, Firewall).
/// Ein neuer Bereich in <see cref="SystemAreas"/> braucht hier einen Eintrag, sonst schlägt DemoTests fehl.
/// </summary>
internal static partial class DemoAreas
{
    private const long GB = DemoInventory.GB, MB = DemoInventory.MB;
    /// <summary>Kennung eines Benutzers in Windows, je Gerät und Nummer immer dieselbe.</summary>
    internal static string Sid(DemoMachine m, int n = 0) => $"S-1-5-21-{1000000000 + m.Site * 7919}-{2000000000 + m.Site * 104729L}-{300000000 + m.Site * 1299709}-{1100 + m.Index * 10 + n}";

    /// <summary>Zeilen aus Spaltennamen und Werten. Zeitpunkte werden Millisekunden, leere Werte fehlen.</summary>
    internal static JsonArray Rows(string columns, params object?[][] rows)
    {
        var keys = columns.Split(' ');
        var list = new JsonArray();
        foreach (var row in rows)
        {
            var o = new JsonObject();
            foreach (var (key, value) in keys.Zip(row))
                if (value is not (null or "")) o[key] = value switch { DateTimeOffset d => JsonValue.Create(d.ToUnixTimeMilliseconds()), string s => JsonValue.Create(s), int i => JsonValue.Create(i), long l => JsonValue.Create(l), double x => JsonValue.Create((long)x), _ => throw new ArgumentException($"{key}: {value.GetType().Name}") };
            list.Add(o);
        }
        return list;
    }

    private static object?[][] When(bool there, params object?[][] rows) => there ? rows : [];

    /// <summary>Alle Bereiche, die es auf diesem Gerät gibt.</summary>
    public static Dictionary<string, object> For(DemoMachine m, DateTimeOffset now)
    {
        var d = new Dictionary<string, object>
        {
            [AgentActions.SystemSecurity] = Security(m), [AgentActions.SystemNetwork] = Network(m), [AgentActions.SystemPorts] = Ports(m), [AgentActions.SystemShares] = Shares(m), [AgentActions.SystemPrinters] = Printers(m),
            [AgentActions.SystemCertificates] = Certificates(m, now), [AgentActions.SystemEvents] = Events(m, now),
        };
        if (m.Windows) d[AgentActions.SystemDrivers] = Drivers(m);
        Virtual(m, now, d);
        Everywhere(m, now, d);
        Newer(m, now, d);
        if (m.Windows) OnWindows(m, now, d);
        if (m.Mac) OnMac(m, now, d);
        if (m is { Windows: true, IsServer: true }) OnServer(m, now, d);
        if (!m.Windows) d["sys.cron"] = Cron(m, now);
        if (Backups(m, now) is var (jobs, runs)) (d[BackupAreas.Jobs], d[BackupAreas.Runs]) = (jobs, runs);
        if (VeeamAgent(m)) d[BackupAreas.Space] = m.Index % 10 == 0 ? Space(3, true) : Space(null, false);
        return d;
    }

    // ---- Bereiche mit eigener Form ----
    private static List<SystemFactDto> Security(DemoMachine m)
    {
        if (m.Windows)
        {
            var old = m.Os == "w10";
            return [new("Startart", "UEFI"), m.Behind == 2 ? new("Secure Boot", "Aus", "warn") : new("Secure Boot", "An", "ok"), old ? new("TPM", "Nicht vorhanden oder im BIOS aus", "warn") : new("TPM", "Aktiv, Version 2.0", "ok"),
                new("Windows-Aktivierung", "Aktiviert" + (m.IsServer ? " (MAK)" : " (OEM)"), "ok"), old ? new("Speicherintegrität", "Aus") : new("Speicherintegrität", "An", "ok"), new("Schutz der Anmeldedaten (LSA)", old ? "Aus oder Vorgabe" : "An", old ? null : "ok"),
                new("Benutzerkontensteuerung (UAC)", "An", "ok"), !m.IsServer && !m.Has("pos") ? new("Remotedesktop (RDP)", "Aus", "ok") : m.Has("pos") ? new("Remotedesktop (RDP)", "An, ohne Anmeldung auf Netzwerkebene", "bad") : new("Remotedesktop (RDP)", "An, mit Anmeldung auf Netzwerkebene"),
                old ? new("SMB 1", "An", "bad") : new("SMB 1", "Aus", "ok"), .. m.Has("pos") ? [new SystemFactDto("Automatische Anmeldung", "An", "warn")] : Array.Empty<SystemFactDto>()];
        }
        if (m.Mac) return [new("FileVault", m.Index % 2 == 0 ? "An" : "Aus", m.Index % 2 == 0 ? "ok" : "bad"), new("Systemschutz (SIP)", "An", "ok"), new("Gatekeeper", "An", "ok")];
        return [new("Startart", "UEFI"), new("Secure Boot", m.Virtual ? "Aus" : "An", m.Virtual ? "warn" : "ok"), m.Os == "ubuntu" ? new("AppArmor", "An", "ok") : new("AppArmor", "An", "ok"), new("SSH: Anmeldung als root", m.Has("proxmox") ? "Erlaubt" : "Nur mit Schlüssel", m.Has("proxmox") ? "warn" : null), new("SSH: Anmeldung mit Kennwort", m.Index % 2 == 0 ? "Aus" : "An", m.Index % 2 == 0 ? "ok" : "warn")];
    }

    private static SystemNetworkDto Network(DemoMachine m)
    {
        var card = m.Laptop ? "WLAN" : m.Windows ? "Ethernet" : m.Mac ? "en0" : "eth0";
        var dns = DemoMachine.All().Where(x => x.Site == m.Site && x.Has("dc")).Select(x => x.Ip).DefaultIfEmpty(m.Gateway).ToList();
        return new(dns, [DemoData.DomainOf(m.Site)], m.Site == 2 && !m.IsServer ? "proxy.kanzlei.example:3128" : null, [new("0.0.0.0/0", m.Gateway, card, m.Laptop ? 35 : 25), new(m.Gateway[..m.Gateway.LastIndexOf('.')] + ".0/24", null, card, m.Laptop ? 35 : 25), .. m.Site is 5 or 6 or 7 ? [new RouteDto($"10.{(m.Site == 5 ? 26 : 25)}.10.0/24", m.Gateway, card, 50)] : Array.Empty<RouteDto>()],
            m.Index % 6 == 3 ? [new($"10.{20 + m.Site}.10.10", "warenwirtschaft server")] : []);
    }

    private static List<OpenPortDto> Ports(DemoMachine m)
    {
        var list = new List<OpenPortDto>();
        void Add(int port, string process, bool local = false, string protocol = "TCP") => list.Add(new(protocol, port, local ? "127.0.0.1" : "Alle", local, process));
        if (m.Windows) { Add(135, "svchost"); Add(445, "System"); Add(5040, "svchost"); if (m.IsServer || m.Has("pos")) Add(3389, "svchost"); }
        if (m.Has("dc")) { Add(53, "dns"); Add(53, "dns", protocol: "UDP"); Add(88, "lsass"); Add(389, "lsass"); Add(636, "lsass"); Add(3268, "lsass"); Add(67, "svchost", protocol: "UDP"); }
        if (m.Has("iis")) { Add(80, "System"); Add(443, "System"); }
        if (m.Has("sql")) Add(1433, "sqlservr");
        if (m.Has("exchange")) { Add(25, "MSExchangeFrontendTransport"); Add(587, "MSExchangeFrontendTransport"); }
        if (m.Has("veeam")) { Add(9392, "Veeam.Backup.Service"); Add(9419, "Veeam.Backup.RestAPIService"); }
        if (m.Mac) { Add(5000, "ControlCenter"); Add(7000, "ControlCenter"); }
        if (m is { Windows: false, Mac: false }) { Add(22, "sshd"); if (m.Has("docker")) { Add(80, "nginx"); Add(443, "nginx"); Add(8080, "docker-proxy", true); } if (m.Has("database")) Add(5432, "postgres"); if (m.Has("proxmox")) Add(8006, "pveproxy"); if (m.Has("files")) Add(445, "smbd"); }
        return list;
    }

    internal static List<ShareDto> Shares(DemoMachine m)
    {
        var root = m.Windows ? m.Disk > 500 && m.IsServer ? "D:\\" : "C:\\Daten\\" : "/srv/";
        var list = m.Has("files") ? new List<ShareDto> { new("Daten", root + "Daten", "SMB", "Gemeinsame Ablage", false), new("Verwaltung", root + "Verwaltung", "SMB", "Nur für die Verwaltung", false), new("Scans", root + "Scans", "SMB", "Eingang vom Multifunktionsgerät", false), new("Profile$", root + "Profile", "SMB", "Servergespeicherte Profile", true) } : [];
        if (m.Index % 9 == 4 && !m.IsServer && m.Windows) list.Add(new("Austausch", @"C:\Austausch", "SMB", null, false));
        if (m.Windows) list.AddRange([new("C$", @"C:\", "SMB", "Standardfreigabe", true), new("ADMIN$", @"C:\Windows", "SMB", "Remoteverwaltung", true)]);
        if (m.Has("dc")) list.AddRange([new("NETLOGON", $@"C:\Windows\SYSVOL\sysvol\{DemoData.DomainOf(m.Site)}\SCRIPTS", "SMB", "Ressource für Anmeldeserver", false), new("SYSVOL", @"C:\Windows\SYSVOL\sysvol", "SMB", "Ressource für Anmeldeserver", false)]);
        return list;
    }

    internal static List<PrinterDto> Printers(DemoMachine m)
    {
        if (m.IsServer && !m.Has("files")) return [];
        var net = m.Gateway[..m.Gateway.LastIndexOf('.')];
        var list = new List<PrinterDto> { new("Multifunktionsgerät Büro", "Universal PCL6", $"IP_{net}.20", !m.IsServer, m.IsServer, "Bereit", m.IsServer ? null : $@"{m.Authority}\{m.UserAccount}", m.IsServer ? "Büro" : null, $"{net}.20", "Flur, 1. OG", null, 0, false) };
        if (m.Index % 3 == 0) list.Add(new("Etikettendrucker", "Etikettendrucker 4 Zoll", "USB001", false, false, m.Index % 2 == 0 ? "Offline" : "Kein Papier", null, null, null, "Versand", null, 2, false));
        if (m.Windows) list.Add(new("Microsoft Print to PDF", "Microsoft Print To PDF", "PORTPROMPT:", false, false, "Bereit", Jobs: 0, Paused: false));
        return list;
    }

    private static List<DriverDto> Drivers(DemoMachine m) => m.Virtual ? [new("Virtueller Netzwerkadapter", "Microsoft", m.IsServer ? "10.0.20348.1" : "10.0.26100.1", "21.06.2006", "Netzwerkadapter")] :
    [
        new("Beispiel Gigabit Ethernet", "Beispiel Chips", m.Behind > 0 ? "12.19.2.60" : "14.1.4.0", m.Behind > 0 ? "02.11.2023" : "18.06.2026", "Netzwerkadapter"), new("Grafikkarte", "Beispiel Chips", m.Behind > 0 ? "31.0.101.5333" : "32.0.101.7026", m.Behind > 0 ? "05.03.2024" : "11.08.2026", "Grafikkarten"),
        new("Universal PCL6", "Beispiel Drucksysteme", "3.9.0.0", "14.02.2025", "Drucker"), new("High Definition Audio", "Beispiel Audio", "6.0.9815.1", "09.09.2025", "Audio"), .. m.Laptop ? [new DriverDto("Beispiel Wi-Fi 6E 160 MHz", "Beispiel Chips", "23.160.0.4", "02.07.2026", "Netzwerkadapter")] : Array.Empty<DriverDto>(),
    ];

    private static List<CertificateDto> Certificates(DemoMachine m, DateTimeOffset now)
    {
        var domain = DemoData.DomainOf(m.Site);
        var list = new List<CertificateDto>();
        void Add(string subject, string issuer, double from, double to, string? names = null, bool key = true) => list.Add(new(subject, issuer, now.AddDays(-from), now.AddDays(to), Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(m.Name + subject))), m.Windows ? "Computer, Eigene Zertifikate" : m.Mac ? "System" : "/etc/ssl/certs", key, names));
        if (m.Joined) Add($"{m.Name.ToLowerInvariant()}.{domain}", $"{domain} CA", 120, 245);
        if (m.Has("iis") && !m.Has("exchange")) Add($"intranet.{domain}", $"{domain} CA", 340, m.Index % 2 == 0 ? 21 : 12);
        if (m.Has("exchange")) Add($"mail.{domain}", "Beispiel Trust CA", 380, -3, $"mail.{domain}, autodiscover.{domain}");
        if (m.Has("docker")) Add($"portal.{domain}", "Beispiel Trust CA", 60, 29, $"portal.{domain}");
        if (m.Has("proxmox")) Add($"{m.Name.ToLowerInvariant()}.{domain}", "Proxmox Virtual Environment", 400, 330);
        if (list.Count == 0) Add(m.Name, m.Name, 300, 3300, null, false);
        return list;
    }

    internal static List<SystemEventDto> Events(DemoMachine m, DateTimeOffset now)
    {
        var list = new List<SystemEventDto>();
        if (m.Windows)
        {
            if (m.Index % 4 == 1) list.Add(new(now.AddHours(-2 - m.Index % 7), "error", "System", "Service Control Manager", "7031", "Der Dienst „Druckwarteschlange“ wurde unerwartet beendet. Dies ist bereits 3 Mal vorgekommen.", 3));
            if (m.Index % 5 == 2) list.Add(new(now.AddHours(-30), "critical", "System", "Kernel-Power", "41", "Das System wurde neu gestartet, ohne dass es zuvor ordnungsgemäß heruntergefahren wurde.", 1));
            if (m.Used > .85) list.Add(new(now.AddHours(-1), "warning", "System", "srv", "2013", "Auf dem Datenträger D: ist fast kein freier Speicherplatz mehr vorhanden.", 14));
            if (m.Has("exchange")) list.Add(new(now.AddMinutes(-35), "error", "Application", "MSExchangeTransport", "12014", "Das Zertifikat für den SMTP-Dienst ist abgelaufen.", 22));
            list.Add(new(now.AddHours(-9 - m.Index % 12), "warning", "System", "DNS Client Events", "1014", $"Zeitüberschreitung bei der Namensauflösung für „wpad.{DemoData.DomainOf(m.Site)}“.", 2 + m.Index % 6));
        }
        else if (m.Mac) list.Add(new(now.AddHours(-7), "error", "System", "backupd", null, "Backup failed: The backup disk is not available.", 2));
        else list.Add(new(now.AddHours(-5), "error", "journal", "sshd", null, "error: kex_exchange_identification: Connection closed by remote host", 11));
        return list;
    }

    // ---- Virtualisierung und Sitzungen ----
    private static void Virtual(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        var guests = DemoMachine.All().Where(x => x.Virtual && x.Site == m.Site).ToList();
        if (m.Has("hyperv"))
        {
            var vms = guests.Select((g, i) => (Name: g.Name, On: true, Ram: g.Ram, Ip: (string?)g.Ip, Mac: g.MacAddress, Os: g.Has("dc") ? "Windows Server 2022 Standard" : "Windows Server 2022 Standard", Points: i == 0 ? 1 : 0))
                .Append((Name: "HAN-WAWI-01", On: true, Ram: 32, Ip: "10.20.10.15", Mac: "02:00:5E:00:02:15", Os: "Windows Server 2022 Standard", Points: 2)).Append((Name: "HAN-TEST-01", On: false, Ram: 8, Ip: null, Mac: "02:00:5E:00:02:16", Os: "Windows 11 Pro", Points: 0)).ToList();
            VmDto Vm(int i) => new(DemoData.Id("vm:" + vms[i].Name).ToString(), vms[i].Name, vms[i].On ? "running" : "off", vms[i].On ? 3 + i * 5 : 0, vms[i].On ? vms[i].Ram * GB : 0, vms[i].On ? (long)(vms[i].Ram * GB * .7) : 0, vms[i].On ? 1_036_800 + i * 7000 : 0, vms[i].Points);
            d[AgentActions.HyperVList] = vms.Select((_, i) => Vm(i)).ToList();
            d[AgentActions.HyperVDetails] = vms.Select((v, i) => (v, Vm: Vm(i))).ToDictionary(x => x.Vm.Id, x => new VmDetailDto(x.Vm, x.v.On ? x.v.Os : null, x.v.On ? x.v.Name : null, 2, "10.0", x.v.On ? "Aktuell" : null, "StartIfRunning", 4, x.v.Ram * GB, true, 2 * GB, x.v.Ram * 2 * GB,
                [new("Netzwerkkarte", "Extern", x.v.Ip is { } ip ? [ip] : [], x.v.Mac, null)], [new($@"D:\Hyper-V\{x.v.Name}\{x.v.Name}.vhdx", "SCSI 0:0", "Dynamic", "VHDX", 200 * GB, 84 * GB)],
                [.. Enumerable.Range(1, x.v.Points).Select(n => new VmCheckpointDto(DemoData.Id($"cp:{x.v.Name}{n}").ToString(), n == 1 ? "Vor dem Update" : "Vor dem Datenbankumbau", now.AddDays(-60 + 20 * n), n == 1 ? null : "Vor dem Update", n == 1 ? null : DemoData.Id($"cp:{x.v.Name}{n - 1}").ToString(), n == x.v.Points))]));
        }
        if (m.Has("proxmox"))
        {
            var list = guests.Select((g, i) => (Id: $"{(g.Container ? "lxc" : "qemu")}/{101 + i}", Vm: 101 + i, Type: g.Container ? "lxc" : "qemu", g.Name, On: true, Cpus: g.Cores, g.Ram, Disk: g.Disk, Ip: (string?)g.Ip, Mac: g.MacAddress, Os: g.Windows ? "Microsoft Windows Server" : "Ubuntu 24.04.5 LTS"))
                .Append((Id: "lxc/120", Vm: 120, Type: "lxc", Name: "monitoring", On: true, Cpus: 2, Ram: 4, Disk: 40, Ip: "10.25.10.30", Mac: "02:00:5E:05:01:20", Os: "debian")).Append((Id: "lxc/121", Vm: 121, Type: "lxc", Name: "paperless", On: true, Cpus: 4, Ram: 8, Disk: 200, Ip: "10.25.10.31", Mac: "02:00:5E:05:01:21", Os: "debian"))
                .Append((Id: "qemu/190", Vm: 190, Type: "qemu", Name: "DO-ALT-FIBU", On: false, Cpus: 4, Ram: 16, Disk: 300, Ip: null, Mac: "02:00:5E:05:01:90", Os: "Microsoft Windows Server")).ToList();
            d[AgentActions.ProxmoxList] = list.Select((g, i) => new PveGuestDto(g.Id, g.Vm, g.Type, g.Name, "do-pve-01", g.On ? "running" : "stopped", g.On ? 4.5 + i * 3 : 0, g.Cpus, g.On ? (long)(g.Ram * GB * .62) : 0, g.Ram * GB, g.Disk * GB, g.On ? 2_400_000 + i * 3000 : 0, false, null, i < 2 ? "produktiv" : null, Snapshots(g.Vm).Count)).ToList();
            d[AgentActions.ProxmoxDetails] = list.ToDictionary(g => g.Id, g => new PveDetailDto(g.On ? "running" : "stopped", g.Os, g.On ? g.Name : null, g.On ? 2_400_000 : 0, g.On, g.Type == "qemu" ? g.On ? "on" : "off" : null, g.Type == "qemu" ? "q35" : null, g.Type == "qemu" ? "OVMF (UEFI)" : null, g.Type == "lxc" ? true : null, g.Cpus, $"1 Sockel, {g.Cpus} Kerne", "host", g.On ? 6 : 0,
                g.On ? (long)(g.Ram * GB * .62) : 0, g.Ram * GB, 0, 512 * MB, [new("net0", "vmbr0", g.Ip is { } ip ? [ip] : [], g.Mac, 10)], [new($"local-zfs:vm-{g.Vm}-disk-0", g.Type == "qemu" ? "scsi0" : "rootfs", "zfs", "raw", g.Disk * GB, (long)(g.Disk * GB * .55))],
                Passthrough: g.Vm == 101 ? [new("hostpci0", "0000:01:00.0", "Intel Ethernet Controller X710 for 10GbE SFP+", "network"), new("hostpci1", "0000:02:00.0", "Broadcom / LSI SAS3008 PCI-Express Fusion-MPT SAS-3", "storage")] : null));
            d[AgentActions.ProxmoxAllSnapshots] = list.ToDictionary(g => g.Id, g => Snapshots(g.Vm));

            // Eine Maschine mit Zweig: Nach dem Test ging es auf „nach_einrichtung“ zurück.
            List<PveSnapshotDto> Snapshots(int vm) => vm switch
            {
                101 => [new("grundsystem", "Frisch installiert", now.AddDays(-210), null, false, false), new("nach_einrichtung", "Dienste eingerichtet", now.AddDays(-180), "grundsystem", false, false), new("test_neue_version", "Versuch mit der neuen Version", now.AddDays(-60), "nach_einrichtung", true, false),
                    new("test_mit_daten", "Mit übernommenen Daten", now.AddDays(-58), "test_neue_version", false, false), new("vor_update", "Vor dem letzten Update", now.AddDays(-11), "nach_einrichtung", false, true)],
                120 or 121 => [new("vor_update", "Vor dem letzten Update", now.AddDays(-11), null, false, true)],
                _ => [],
            };
        }
        if (m.Has("docker"))
        {
            var web = m.Site == 5;
            var list = (web ? new[] { ("portal-app", "ghcr.io/beispiel/portal:4.2.1", "portal", 8080, 640), ("portal-db", "postgres:16-alpine", "portal", 0, 310), ("portal-cache", "redis:7-alpine", "portal", 0, 42), ("uptime", "louislam/uptime-kuma:2", "monitoring", 3001, 180), ("alt-import", "ghcr.io/beispiel/import:1.0.7", "import", 0, 0) }
                : [("nextcloud", "nextcloud:32-apache", "cloud", 8081, 720), ("nextcloud-db", "mariadb:11", "cloud", 0, 280), ("renderfarm", "ghcr.io/beispiel/render:2.8", "render", 9000, 2100)])
                .Select(c => (Id: Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(m.Name + c.Item1))).ToLowerInvariant()[..12], Name: c.Item1, Image: c.Item2, Project: c.Item3, Port: c.Item4, Ram: c.Item5)).ToList();
            string State(int ram) => ram > 0 ? "running" : "exited";
            d[AgentActions.DockerList] = list.Select((c, i) => new ContainerDto(c.Id, c.Name, c.Image, State(c.Ram), c.Ram > 0 ? "Up 12 days" : "Exited (1) 3 days ago", c.Port > 0 ? [$"127.0.0.1:{c.Port}->{c.Port}/tcp"] : [], now.AddDays(-40 - i), c.Ram > 0 ? .4 + i * 1.7 : null, c.Ram > 0 ? c.Ram * MB : null, m.Ram * GB, c.Project, c.Ram > 0 && i < 2 ? "healthy" : null)).ToList();
            d[AgentActions.DockerDetails] = list.ToDictionary(c => c.Id, c => new ContainerDetailDto(c.Id, c.Name, c.Image, "sha256:" + c.Id, State(c.Ram), null, now.AddDays(-40), now.AddDays(-12), c.Ram > 0 ? null : now.AddDays(-3), c.Ram > 0 ? 0 : 1, false, "unless-stopped", 0, 0, c.Name, c.Project, c.Name, false, "bridge", null, c.Ram > 0 ? 1.2 : null, c.Ram > 0 ? c.Ram * MB : null, null,
                c.Port > 0 ? [$"127.0.0.1:{c.Port}->{c.Port}/tcp"] : [], [new(c.Project + "_default", "172.20.0.5", null, "172.20.0.1", "02:42:ac:14:00:05")], [new("volume", c.Project + "_data", "/data", true)], ["TZ", "LANG"]));
            d["sys.containers"] = Rows("title state tone image created imageDate ports autostart ident", [.. list.Select((c, i) => new object?[] { c.Name, c.Ram > 0 ? "Läuft" : "Beendet", c.Ram > 0 ? "ok" : "warn", c.Image, now.AddDays(-40 - i), now.AddDays(-60 - i * 40), c.Port > 0 ? $"127.0.0.1:{c.Port} → {c.Port}/tcp" : null, "Ja", c.Id })]);
        }
        if (m.Has("terminal"))
            d[AgentActions.TerminalSessions] = Enumerable.Range(0, 9).Select(i => { var (f, l) = DemoMachine.Person(i * 3 + 1); return new TerminalSessionDto((uint)(i + 2), $@"LOGISTIK\{DemoMachine.Account(f, l)}", i % 4 == 3 ? "disconnected" : "active", now.AddHours(-1 - i), i % 4 == 3 ? 5400 : i * 90, i % 4 == 3 ? null : $"DO-TC-{i + 1:00}", false); }).ToList();
    }

    internal static AutostartDto Autostart(DemoMachine m, DateTimeOffset now)
    {
        var night = new DateTimeOffset(now.Date.AddDays(1).AddHours(2), TimeSpan.Zero);
        if (m.Windows)
            return new([
                new(@"run|HKLM|SecurityHealth", false, "run", "SecurityHealth", true, @"%windir%\system32\SecurityHealthSystray.exe", null, @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", System: true, CanToggle: true),
                .. m.IsServer ? Array.Empty<AutostartEntryDto>() : [new("run|HKCU|OneDrive", false, "run", "OneDrive", true, @"""C:\Program Files\Microsoft OneDrive\OneDrive.exe"" /background", $@"{m.Authority}\{m.UserAccount}", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", CanToggle: true, CanDelete: true),
                    new("run|HKCU|Teams", false, "run", "Microsoft Teams", m.Index % 2 == 0, "ms-teams.exe msteams:system-initiated", $@"{m.Authority}\{m.UserAccount}", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", CanToggle: true, CanDelete: true)],
                new(@"task|\Beispiel\Aufräumen", true, "task", "Aufräumen", true, @"powershell.exe -File C:\Skripte\aufraeumen.ps1", "SYSTEM", @"\Beispiel\Aufräumen", "Täglich um 03:00", night, night.AddDays(-1), "Erfolgreich", CanToggle: true, CanRun: true, CanDelete: true, CanEdit: true, Description: "Löscht temporäre Dateien älter als 30 Tage"),
                .. m.IsServer ? [new AutostartEntryDto(@"task|\Beispiel\Export", true, "task", "Export Warenwirtschaft", true, @"C:\Beispiel\export.exe /nacht", "SYSTEM", @"\Beispiel\Export", "Montag bis Freitag um 22:30", night.AddHours(-4), night.AddHours(-28), "0x1: Falscher Parameter", m.Index % 2 == 1, CanToggle: true, CanRun: true, CanDelete: true, CanEdit: true)] : Array.Empty<AutostartEntryDto>(),
                new(@"task|\Microsoft\Windows\Defrag\ScheduledDefrag", true, "task", "ScheduledDefrag", true, @"%windir%\system32\defrag.exe -c -h -k -g -$", "SYSTEM", @"\Microsoft\Windows\Defrag\ScheduledDefrag", "Bei der automatischen Wartung", null, now.AddDays(-3), "Erfolgreich", System: true, CanToggle: true, CanRun: true),
            ]);
        if (m.Mac) return new([new("agent|/Library/LaunchAgents/com.example.zeichnen.plist", false, "agent", "com.example.zeichnen.helper", true, "/Applications/Beispiel Zeichnen.app/Contents/Helper", null, "/Library/LaunchAgents/com.example.zeichnen.plist", CanToggle: true, CanDelete: true)]);
        return new([new("timer|apt-daily-upgrade.timer", true, "timer", "apt-daily-upgrade.timer", true, "/usr/lib/apt/apt.systemd.daily install", "root", "/usr/lib/systemd/system/apt-daily-upgrade.timer", "Täglich um 06:00", night.AddHours(4), night.AddHours(-20), "Erfolgreich", System: true, CanToggle: true, CanRun: true),
            new("cron|/etc/cron.d/sicherung|1", true, "cron", "sicherung", true, "/usr/local/bin/sicherung.sh", "root", "/etc/cron.d/sicherung", "Täglich um 02:00", night, night.AddDays(-1), CanToggle: true, CanRun: true, CanDelete: true)]);
    }

    internal static FirewallDto? Firewall(DemoMachine m)
    {
        if (m.Windows)
        {
            string[] scopes = ["domain", "private", "public"];
            return new("windows", [new("domain", true, "block", "allow", m.Joined), new("private", m.Behind < 2, "block", "allow", !m.Joined), new("public", true, "block", "allow")],
            [
                new("rdp", "Remotedesktop - Benutzermodus (TCP eingehend)", true, true, m.IsServer, scopes, "TCP", "3389", Builtin: true), new("smb", "Datei- und Druckerfreigabe (SMB eingehend)", true, true, true, ["domain", "private"], "TCP", "445", Builtin: true),
                new("ping", "Datei- und Druckerfreigabe (Echoanforderung - ICMPv4 eingehend)", true, true, true, ["domain"], "ICMPv4", Builtin: true), new("agent", "Bastion Agent", false, true, true, null, "TCP", RemotePort: "443", Program: @"C:\Program Files\Bastion\Agent\Bastion.Agent.exe"),
                .. m.Has("sql") ? [new FirewallRuleDto("sql", "SQL Server", true, true, true, ["domain"], "TCP", "1433", Remote: "10.20.10.0/24")] : Array.Empty<FirewallRuleDto>(), new("block", "Alte Fernwartung sperren", true, false, true, null, "TCP", "5900", Description: "Von Hand angelegt"),
            ], scopes);
        }
        if (m.Mac) return new("mac", [new("all", m.Index % 2 == 0, "block")], [new("app", "Beispiel Zeichnen", true, true, true, Program: "/Applications/Beispiel Zeichnen.app")]);
        return m.Os != "ubuntu" ? null : new("ufw", [new("all", true, "block", "allow", true)], [new("1", "22/tcp", true, true, true, null, "TCP", "22", Remote: "10.25.10.0/24"), .. m.Has("docker") ? new FirewallRuleDto[] { new("2", "80,443/tcp", true, true, true, null, "TCP", "80,443") } : [new("2", "5432/tcp", true, true, true, null, "TCP", "5432", Remote: "10.25.10.0/24")]]);
    }

    // ---- Bereiche aus SystemAreas ----
    private static void Everywhere(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        var (first, last) = m.User;
        var person = m.IsServer ? m.Windows ? "Administrator" : "root" : m.UserAccount;
        if (!m.IsServer && !m.Has("pos"))
            d["sys.extensions"] = Rows("title browser version account state tone origin profile ident rights", [
                ["uBlock Origin", m.Index % 3 == 0 ? "Firefox" : "Edge", "1.67.0", person, "An", "ok", m.Index % 3 == 0 ? "Mozilla" : "Edge Add-ons", "Standard", "ublock0@example", "Alle Webseiten lesen und ändern"],
                ["Kennwortverwaltung", "Chrome", "2026.11.0", person, "An", "ok", "Chrome Web Store", "Standard", "abcdefghijklmnopabcdefghijklmnop", "Alle Webseiten lesen und ändern\nZwischenablage"],
                .. When(m.Index % 6 == 1, ["Gutschein-Finder", "Edge", "3.2", person, "An, nicht aus dem Store", "warn", "Von Hand geladen", "Standard", "ponmlkjihgfedcbaponmlkjihgfedcba", "Alle Webseiten lesen und ändern"])]);
        d["sys.remotetools"] = m.Index % 7 == 4 && m is { Windows: true, IsServer: false } ? Rows("title state tone version ident found", ["AnyDesk", "Läuft", "warn", "9.0.3", "100 200 300", "Programmliste\nProzess AnyDesk"]) : m.Index % 9 == 5 ? Rows("title state tone version ident found", ["TeamViewer", "Installiert", "info", "15.72.4", "123 456 789", "Programmliste"]) : new JsonArray();
        d["sys.attached"] = m.IsServer ? m.Virtual ? new JsonArray() : Rows("title kind state tone maker ident", ["USB-Stick 32 GB", "Speicher", "In Ordnung", "ok", "Beispiel Storage", @"USB\VID_1234&PID_0001"], ["USV Anschluss", "USB", "In Ordnung", "ok", "Beispiel Power", @"USB\VID_1234&PID_0002"])
            : Rows("title kind state tone maker driver ident", [["Webcam HD", "Kamera", "In Ordnung", "ok", "Beispiel Kamera", "usbvideo", @"USB\VID_1234&PID_0101"], ["Funktastatur", "Tastatur", "In Ordnung", "ok", "Beispiel Eingabe", "HidUsb", @"USB\VID_1234&PID_0102"], ["Headset", "Audio", "In Ordnung", "ok", "Beispiel Audio", "usbaudio", @"USB\VID_1234&PID_0103"],
                .. When(m.Laptop, ["USB-C-Dock", "USB", "In Ordnung", "ok", "Beispiel Dock", "usbhub", @"USB\VID_1234&PID_0104"]), .. When(m.Index % 8 == 7, ["Fingerabdruckleser", "Fingerabdruck, Gesicht", "Fehler 39: Treiber fehlt oder ist beschädigt", "bad", "Beispiel Sensor", null, @"USB\VID_1234&PID_0105"])]);
        if (!m.Virtual)
        {
            var (sticks, slots) = m.IsServer ? (8, 16) : (2, m.Laptop ? 2 : 4);
            d["sys.memory"] = m.Mac ? Rows("title state size max kind maker", ["Insgesamt", "Fest verbaut", m.Ram * GB, m.Ram * GB, "LPDDR5", "Beispiel Memory"]) : Rows("title state tone size max kind speed maker part", [["Insgesamt", slots > sticks ? $"{slots - sticks} von {slots} frei" : "Alle belegt", slots > sticks ? "info" : null, m.Ram * GB, m.Ram * GB * 4, null, null, null, null],
                .. Enumerable.Range(1, slots).Select(i => i <= sticks ? new object?[] { "DIMM " + i, "Belegt", "ok", m.Ram * GB / sticks, null, m.Cores == 4 ? "DDR4" : "DDR5", m.Cores == 4 ? "2400 MHz" : "5600 MHz", "Beispiel Memory", $"BX-{m.Ram / sticks}G" } : ["DIMM " + i, "Frei", "info", null, null, null, null, null, null])]);
        }
        var dc = m.Joined && !m.Has("dc");
        var late = m.Has("pos") ? 95 : 0;
        d["sys.time"] = Rows("title state tone kind last note", [dc ? DemoMachine.All().First(x => x.Site is var s && DemoData.DomainOf(s) == DemoData.DomainOf(m.Site) && x.Has("dc")).Name.ToLowerInvariant() + "." + DemoData.DomainOf(m.Site) : "ptbtime1.example", late > 0 ? $"{late},0 s nach" : $"{4 + m.Index % 30} ms", late > 0 ? "bad" : "ok", dc ? "Aus der Domäne" : m.Windows ? "Fester Zeitserver" : "systemd-timesyncd", now.AddHours(late > 0 ? -400 : -m.Index % 7), null]);
        d["sys.sshkeys"] = m.Windows || m.Mac ? new JsonArray() : Rows("title account kind state tone finger limits path", [["technik@systemhaus.example", "root", "Ed25519", "Voller Zugriff als root", "warn", "SHA256:" + Print(m, 1), null, "/root/.ssh/authorized_keys"], ["sicherung@backup.example", "root", "RSA 4096", "In Ordnung", "ok", "SHA256:" + Print(m, 2), "command=\"/usr/local/bin/sicherung.sh\",no-pty", "/root/.ssh/authorized_keys"],
            .. When(m.Has("docker"), ["alt@example.com", "deploy", "RSA 1024", "Unsicher: nur 1024 Bit", "bad", "SHA256:" + Print(m, 3), null, "/home/deploy/.ssh/authorized_keys"])]);
        var home = m.Windows ? @"C:\Users\" : m.Mac ? "/Users/" : "/home/";
        d["sys.profiles"] = Rows("title size used state tone path id locked", [[m.Windows ? $@"{m.Authority}\{person}" : person, (m.IsServer ? 4 : 38 + m.Index % 60) * GB, now.AddHours(-1), "In Benutzung", "ok", person == "root" ? "/root" : home + person, m.Windows ? Sid(m) : person, "Der Benutzer ist angemeldet oder ein Dienst läuft unter dem Konto."],
            .. Enumerable.Range(1, m.IsServer ? 2 : 1 + m.Index % 3).Select(i => { var (f, l) = DemoMachine.Person(m.Index + i * 6); var name = DemoMachine.Account(f, l); var old = i * 130 - 60; return new object?[] { m.Windows ? $@"{m.Authority}\{name}" : name, (3 + i * 7) * GB, now.AddDays(-old), old > 180 ? "Lange unbenutzt" : "Nicht angemeldet", old > 180 ? "warn" : null, home + name, m.Windows ? Sid(m, i) : name, m.Windows ? null : "Benutzerprofile löscht Bastion nur unter Windows." }; })]);
        var files = DemoMachine.All().FirstOrDefault(x => x.Site == m.Site && x.Has("files"));
        d["sys.drives"] = files is null || m.IsServer ? new JsonArray() : m.Windows ? Rows("title path account state tone sid session", [["S:", $@"\\{files.Name}\Daten", person, "Benutzer angemeldet", "ok", Sid(m), "1"], .. When(m.Index % 2 == 0, ["V:", $@"\\{files.Name}\Verwaltung", person, "Benutzer angemeldet", "ok", Sid(m), "1"])])
            : Rows("title path account state tone", ["/Volumes/Daten", $"//{files.Name.ToLowerInvariant()}/Daten", "Ganzes Gerät", "Verbunden", "ok"]);
        d["sys.wifi"] = !m.Laptop ? new JsonArray() : Rows("title state tone auto adapter", [[$"{DemoData.DomainOf(m.Site).Split('.')[0]}-intern", "WPA2 Enterprise", "ok", "Ja", "WLAN"], ["Zuhause", "WPA3", "ok", "Ja", "WLAN"], ["Bahnhof Gäste", "Offen", "bad", m.Index % 2 == 0 ? "Ja" : "Nein", "WLAN"], .. When(m.Index % 3 == 1, ["Ferienwohnung", "WPA, veraltet", "warn", "Nein", "WLAN"])]);
        d["sys.vpn"] = m.Laptop ? Rows("title host kind account", [["Büro", $"vpn.{DemoData.DomainOf(m.Site)}", m.Mac ? "IKEv2" : "IKEv2", "Alle Benutzer"], .. When(m.Index % 4 == 0, ["Alt", $"alt-vpn.{DemoData.DomainOf(m.Site)}", "PPTP, unsicher", person])]) : new JsonArray();
    }

    private static string Print(DemoMachine m, int n) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{m.Name}{n}"))).TrimEnd('=');

    private static void OnWindows(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        var (first, last) = m.User;
        var (person, mail, office) = (m.UserAccount, $"{m.UserAccount}@{DemoData.DomainOf(m.Site)}", !m.IsServer && !m.Has("pos"));
        d["sys.power"] = Power(m);
        if (!m.IsServer)
        {
            var (fit, why) = m switch { { Os: "w10" } => ("Nicht geeignet", "Prozessor steht nicht auf der Liste von Microsoft\nKein TPM gefunden, oft ist er nur im BIOS ausgeschaltet"), { Cores: 4 } => ("Läuft, aber nicht unterstützt", "Prozessor steht nicht auf der Liste von Microsoft"), _ => ("Läuft schon", null) };
            d["sys.win11"] = Rows("title state tone reason cpu memory disk tpm boot", [m.Os == "w10" ? "Windows 10" : "Windows 11", fit, m.Os == "w10" ? "bad" : why is null ? "ok" : "warn", why, m.Cpu, m.Ram * GB, m.Disk * 1_000_000_000L, m.Os == "w10" ? "Nicht gefunden" : "2.0", "UEFI"]);
            d["sys.storeapps"] = Rows("title maker version source accounts ident", ["Microsoft Teams", "Microsoft", "26310.202.4210.8830", "Store", person, "MSTeams"], ["Rechner", "Microsoft", "11.2509.3.0", "Windows", person, "Microsoft.WindowsCalculator"], ["Beispiel Kurznotizen", "Beispiel Software GmbH", "4.1.0.0", "Store", person, "BeispielSoftware.Kurznotizen"]);
            d["sys.defaults"] = Rows("title program account ident sid", ["Webseiten", m.Index % 3 == 0 ? "Firefox" : "Microsoft Edge", person, m.Index % 3 == 0 ? "FirefoxURL" : "MSEdgeHTM", Sid(m)], ["PDF-Dateien", "Adobe Acrobat", person, "Acrobat.Document.DC", Sid(m)], ["E-Mail-Links", office ? "Outlook" : "Mail", person, "Outlook.URL.mailto.15", Sid(m)]);
            if (m.Laptop && m.Index % 2 == 1) d["sys.mobile"] = Rows("title imei sim phone provider state tone firmware", ["Beispiel 5G-Modem", "490154203237518", "8949000000000000001", "+49 1510 0000000", "Muster Mobil", "Verbunden", "ok", "1.4.22"]);
            else d["sys.mobile"] = new JsonArray();
        }
        d["sys.office"] = office ? Rows("title state tone mail kind account", ["Microsoft 365 Apps for Business", m.Index % 13 == 6 ? "Nicht aktiviert" : "Aktiviert", m.Index % 13 == 6 ? "warn" : "ok", mail, "Abo mit Konto", person]) : m.Has("terminal") ? Rows("title state tone kind account key", ["Office LTSC Standard 2024", "Aktiviert", "ok", "MAK", "Dieses Gerät", "XXXXX"]) : new JsonArray();
        d["sys.defender"] = m.IsServer ? Rows("title kind state tone origin", [[@"D:\Sicherungen", "Ordner oder Datei", "Unauffällig", null, "Dieses Gerät"], .. When(m.Has("sql"), ["sqlservr.exe", "Programm", "Prüfen: gilt für jeden Ordner", "warn", "Gruppenrichtlinie"])])
            : m.Behind == 2 ? Rows("title kind state tone origin", [@"C:\", "Ordner oder Datei", "Riskant: ganzes Laufwerk", "bad", "Dieses Gerät"]) : m.Index % 5 == 0 ? Rows("title kind state tone origin", [@"C:\Beispiel\Warenwirtschaft", "Ordner oder Datei", "Unauffällig", null, "Gruppenrichtlinie"]) : new JsonArray();
        d["sys.onedrive"] = office ? m.Index % 5 == 1 ? Rows("title state", [person, "Nicht eingerichtet"]) : Rows("title state tone mail kind missing path version", [person, m.Index % 3 == 0 ? "2 von 3" : "Alle gesichert", m.Index % 3 == 0 ? "warn" : "ok", mail, $"Firma ({DemoData.Places[m.Site].Customer})", m.Index % 3 == 0 ? "Bilder" : null, $@"C:\Users\{person}\OneDrive", "26.198.1008.0002"]) : new JsonArray();
        d["sys.outlook"] = office ? Rows("title kind size state tone account changed path", [[mail + ".ost", "Kopie des Postfachs (OST)", (4 + m.Index % 44) * GB, m.Index % 44 > 40 ? "Fast voll, Grenze 50 GB" : "Unauffällig", m.Index % 44 > 40 ? "bad" : null, person, now.AddMinutes(-20), $@"C:\Users\{person}\AppData\Local\Microsoft\Outlook"],
            .. When(m.Index % 4 == 2, ["Archiv 2019.pst", "Datendatei (PST)", 11 * GB, "Liegt in OneDrive, dafür nicht gedacht", "warn", person, now.AddDays(-12), $@"C:\Users\{person}\OneDrive\Dokumente"])]) : new JsonArray();
        d["sys.entra"] = m.Joined ? Rows("title kind state tone account manager since ident tenant", [[DemoData.DomainOf(m.Site), "Active Directory", "Mitglied", "ok", null, null, null, null, null], .. When(m.Site == 2 && !m.IsServer, [DemoData.Places[m.Site].Customer, "Entra ID, hybrid mit Domäne", "Verbunden", "ok", mail, "Intune", now.AddDays(-300), DemoData.Id("entra:" + m.Name).ToString(), DemoData.Id("tenant:" + m.Site).ToString()])]) : new JsonArray();
        d["sys.policies"] = !m.Joined ? new JsonArray() : Rows("title scope link last ident path", [["Default Domain Policy", "Computer", DemoData.DomainOf(m.Site), now.AddMinutes(-50), "{31B2F340-016D-11D2-945F-00C04FB984F9}", null], ["Virenschutz und Firewall", "Computer", DemoData.DomainOf(m.Site) + (m.IsServer ? "/Server" : "/Arbeitsplätze"), now.AddMinutes(-50), DemoData.Id("gpo:av" + m.Site).ToString("B").ToUpperInvariant(), null],
            .. When(!m.IsServer, ["Netzlaufwerke", $@"{m.Authority}\{person}", DemoData.DomainOf(m.Site) + "/Mitarbeiter", now.AddMinutes(-45), DemoData.Id("gpo:drives" + m.Site).ToString("B").ToUpperInvariant(), null])]);
    }

    internal static JsonArray Power(DemoMachine m)
    {
        var values = new Dictionary<string, int> { ["screen_ac"] = m.IsServer ? 600 : m.Laptop ? 600 : 900, ["sleep_ac"] = m.Laptop ? 1800 : 0, ["hibernate_ac"] = 0, ["button_ac"] = 3, ["sleepbutton_ac"] = 1, ["hibernation"] = m.IsServer ? 0 : 1, ["fast"] = m.IsServer || m.Index % 3 == 0 ? 0 : 1, ["menusleep"] = 1, ["menuhibernate"] = 0, ["menulock"] = 1 };
        if (m.Laptop) foreach (var (key, value) in new[] { ("screen_dc", 300), ("sleep_dc", 600), ("hibernate_dc", 10800), ("button_dc", 3), ("sleepbutton_dc", 1), ("lid_ac", 0), ("lid_dc", 1) }) values[key] = value;
        return PowerRow(values, m.IsServer ? "high" : "balanced", m.Laptop, m.Index % 6 == 5 && m.Joined ? "screen_ac" : null);
    }

    /// <summary>Der Stand, nachdem jemand Energieeinstellungen geändert hat.</summary>
    internal static JsonArray PowerAfter(DemoMachine m, JsonArray rows, PowerOrder order)
    {
        if (rows is not [JsonObject row, ..]) return Power(m);
        var before = order.Reset ? Power(m)[0]!.AsObject() : row;
        var values = before.Where(v => PowerRules.Find(v.Key) is not null && int.TryParse(v.Value?.ToString(), out _)).ToDictionary(v => v.Key, v => int.Parse(v.Value!.ToString(), System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (key, value) in order.Values ?? []) values[key] = value;
        var plan = PowerRules.Plans.FirstOrDefault(p => p.Key == order.Plan || p.Value.Id == (order.Plan ?? before["plan"]?.ToString())).Key ?? "balanced";
        return PowerRow(values, plan, m.Laptop, row["locked"]?.ToString());
    }

    internal static JsonArray PowerRow(IReadOnlyDictionary<string, int> values, string plan, bool battery, string? locked)
    {
        var o = new JsonObject { ["title"] = PowerRules.Plans[plan].Title, ["plan"] = PowerRules.Plans[plan].Id, ["plans"] = string.Join("\n", PowerRules.Plans.Values.Take(3).Select(p => $"{p.Id}|{p.Title}")), ["battery"] = battery ? 1 : 0, ["reset"] = 1 };
        foreach (var s in PowerRules.Settings) if (PowerRules.Text(s, values) is { } text) o[s.Key switch { "fast" => "fast_text", "hibernation" => "hibernation_text", var k when k.StartsWith("menu", StringComparison.Ordinal) => "menu", var k => k }] = text;
        o["menu"] = string.Join(", ", new[] { ("menusleep", "Energie sparen"), ("menuhibernate", "Ruhezustand"), ("menulock", "Sperren") }.Where(x => values.GetValueOrDefault(x.Item1) == 1).Select(x => x.Item2)) is { Length: > 0 } menu ? menu : "Nichts davon";
        foreach (var (key, value) in values) o[key] = value;
        if (locked is not null) (o["locked"], o["locked_text"], o["state"], o["tone"]) = (locked, "Bildschirm ausschalten", "Gruppenrichtlinie", "info");
        return [o];
    }

    private static void OnMac(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        var vault = m.Index % 2 == 0;
        d["sys.macsecurity"] = Rows("title state tone note", ["FileVault", vault ? "An" : "Aus", vault ? "ok" : "bad"], ["Gatekeeper", "An", "ok"], ["Systemschutz (SIP)", "An", "ok"], ["Firewall", vault ? "An" : "Aus", vault ? "ok" : "warn"], ["Time Machine", vault ? "Heute gesichert" : "Vor 9 Tagen gesichert", vault ? "ok" : "warn", "Ziel: Sicherungsplatte"]);
        d["sys.macprofiles"] = m.Site == 2 ? Rows("title state tone maker account installed content ident", ["Verwaltung (MDM)", "Verwaltet", "info", "mdm.kanzlei.example", "Dieser Mac", null, "Automatische Geräteregistrierung", null], ["WLAN Kanzlei", "Nein", null, "Kanzlei Beispiel & Partner", "Dieser Mac", now.AddDays(-210), "com.apple.wifi.managed", "example.kanzlei.wlan"])
            : Rows("title state account", ["Verwaltung (MDM)", "Nicht verwaltet", "Dieser Mac"]);
    }

    private static void OnServer(DemoMachine m, DateTimeOffset now, Dictionary<string, object> d)
    {
        var domain = DemoData.DomainOf(m.Site);
        var net = m.Ip[..m.Ip.LastIndexOf('.')];
        if (m.Has("sql"))
            d["sys.sql"] = Rows("title instance size logs state tone version backup note", ["WAWI", m.Name, 48 * GB, 6 * GB, "Online", "ok", "SQL Server 2022 Standard (16.0.4215.2)", now.AddHours(-9), "Wiederherstellungsmodell: FULL"], ["ZEITERFASSUNG", m.Name, 3 * GB, 400 * MB, "Online", "ok", "SQL Server 2022 Standard (16.0.4215.2)", now.AddHours(-9), "Wiederherstellungsmodell: SIMPLE"], ["ARCHIV_2019", m.Name, 71 * GB, 200 * MB, "OFFLINE", "bad", "SQL Server 2022 Standard (16.0.4215.2)", now.AddDays(-190), "Wiederherstellungsmodell: SIMPLE"]);
        if (m.Has("iis"))
        {
            var mailServer = m.Has("exchange");
            d["sys.websites"] = Rows("title state tone hosts cert expires path pool", [mailServer ? "Default Web Site" : "Intranet", mailServer ? "Zertifikat abgelaufen" : "Zertifikat läuft ab, noch 12 Tage", mailServer ? "bad" : "warn", mailServer ? $"https://mail.{domain}\nhttp://*" : $"https://intranet.{domain}", mailServer ? $"mail.{domain}" : $"intranet.{domain}", now.AddDays(mailServer ? -3 : 12), @"C:\inetpub\wwwroot", "DefaultAppPool"],
                ["Alte Webseite", "Gestoppt", "warn", "http://*:8088", null, null, @"D:\Web\alt", "Alt"]);
        }
        if (m.Has("dc"))
        {
            d["sys.dhcp"] = Rows("title range state tone used free active lease", ["Arbeitsplätze", $"{net}.100 bis {net}.199", m.Site == 0 ? "91 %" : "46 %", m.Site == 0 ? "warn" : "ok", m.Site == 0 ? 91 : 46, m.Site == 0 ? 9 : 54, "Ja", "8 Tage"], ["Gäste", $"10.{20 + m.Site}.50.10 bis 10.{20 + m.Site}.50.250", "22 %", "ok", 53, 188, "Ja", "4 Stunden"]);
            d["sys.dns"] = Rows("title kind ad dynamic state tone", [domain, "Primär", "Ja", "Nur gesicherte", "Aktiv", "ok"], ["_msdcs." + domain, "Primär", "Ja", "Nur gesicherte", "Aktiv", "ok"], [$"10.{20 + m.Site}.10.in-addr.arpa", "Primär, rückwärts", "Ja", "Auch ungesicherte", "Aktiv", "ok"], ["partner.example", "Weiterleitung", "Nein", null, "Aktiv", "ok"]);
            string[] roles = ["PDC-Emulator", "RID-Master", "Infrastrukturmaster", "Schemamaster", "Domänennamenmaster"];
            d["sys.domain"] = Rows("title state tone note last", [.. new[] { new object?[] { "Domäne", domain, "info", $"Gesamtstruktur {domain}, Funktionsebene Windows2016Domain", null } }, .. roles.Select(r => new object?[] { r, "Dieser Server", "ok", $"{m.Name.ToLowerInvariant()}.{domain}", null }), ["Globaler Katalog", "Ja", null, "Standort Default-First-Site-Name", null],
                m.Site == 5 ? ["Replikation von do-dc-02." + domain, "Fehlgeschlagen", "bad", "Der RPC-Server ist nicht verfügbar. (41 Mal hintereinander)", now.AddDays(-4)] : ["Replikation", "Kein Partner", "info", "Dieser Server ist der einzige Domänencontroller oder hat keine Verbindung zu einem anderen.", null]]);
            d["sys.stale"] = Rows("title kind last state tone created path", ["praktikum1", "Benutzer", now.AddDays(-241), "241 Tage", "warn", now.AddDays(-700), $"CN=Praktikum,OU=Mitarbeiter,DC={domain.Replace(".", ",DC=")}"], ["scan-alt", "Benutzer", null, "Nie angemeldet", "bad", now.AddDays(-1100), $"CN=Scan,OU=Dienste,DC={domain.Replace(".", ",DC=")}"], ["PC-ALT-07", "Computer", now.AddDays(-512), "512 Tage", "bad", now.AddDays(-1900), $"CN=PC-ALT-07,CN=Computers,DC={domain.Replace(".", ",DC=")}"]);
        }
        if (m.Has("exchange"))
            d["sys.exchange"] = Rows("title kind size items state tone version store last", [["DO-EX-01", "Server", null, null, "Installiert", "ok", "Exchange SE (15.2.2562.35)", null, null], ["DB01", "Datenbank", 412 * GB, null, "Eingebunden", "ok", null, null, null], .. Enumerable.Range(0, 12).Select(i => { var (f, l) = DemoMachine.Person(i * 3 + 1); return new object?[] { $"{f} {l}", "Postfach", (2 + i * 4) * GB, 4200 + i * 5100, i == 11 ? "Voll, kein Senden" : i == 10 ? "Fast voll" : "In Ordnung", i == 11 ? "bad" : i == 10 ? "warn" : "ok", null, "DB01", now.AddHours(-i * 5) }; })]);
        d["sys.licenses"] = m.Has("terminal") ? Rows("title state tone until total used kind", ["RDS-Lizenzen, Windows Server 2022", "Gültig", "ok", null, 25, 19, "RDS Per User CAL"]) : m.Os == "s2025" && m.Site == 5 ? Rows("title kind until state tone", ["Windows, Testversion", "Testversion", now.AddDays(23), "Noch 23 Tage", "warn"]) : new JsonArray();
    }

    private static JsonArray Cron(DemoMachine m, DateTimeOffset now) => m.Mac ? new JsonArray() : Rows("title when next account state tone source note expr kind id",
        ["/usr/local/bin/sicherung.sh", "Täglich um 02:00", new DateTimeOffset(now.Date.AddDays(1).AddHours(2), TimeSpan.Zero), "root", "An", "ok", "/etc/cron.d/sicherung", "Datenbanken und Konfiguration", "0 2 * * *", "cron", "demo1"],
        ["/usr/bin/certbot -q renew", "Alle 12 Stunden", now.AddHours(5), "root", m.Has("docker") ? "Zuletzt fehlgeschlagen" : "An", m.Has("docker") ? "bad" : "ok", "certbot.timer", null, "0 */12 * * *", "timer", "demo2"], ["/usr/local/bin/aufraeumen.sh", "Sonntags um 04:30", null, "technik", "Aus", null, "Tabelle von technik", null, "30 4 * * 0", "cron", "demo3"]);

    // ---- Datensicherung ----
    private static bool VeeamAgent(DemoMachine m) => m.Index % 5 == 0 && m is { Windows: true, IsServer: false };

    internal static JsonNode Exclusion(string kind, string value)
    {
        var (state, tone) = DefenderExclusions.Rate(kind, value);
        return Rows("title kind state tone origin", [value, DefenderExclusions.Label(kind), state, tone, "Dieses Gerät"])[0]!.DeepClone();
    }

    private static JsonArray Space(int? percent, bool quiet) => Rows("title version target disks tone percent quiet", ["Veeam Agent", "13.0.1.1071", VeeamSpaceOrder.TargetText(percent), VeeamSpaceOrder.DisksText(!quiet), quiet ? "warn" : "ok", percent, quiet ? 1 : 0]);

    internal static JsonArray SpaceAfter(JsonArray rows, VeeamSpaceOrder order)
    {
        int? Old(string key) => int.TryParse((rows.FirstOrDefault() as JsonObject)?[key]?.ToString(), out var n) ? n : null;
        return Space(order.Target ? order.Percent : Old("percent"), order.Disks is { } on ? !on : Old("quiet") == 1);
    }

    private static (JsonArray Jobs, JsonArray Runs)? Backups(DemoMachine m, DateTimeOffset now)
    {
        if (!m.Has("veeam") && !VeeamAgent(m) && m.Name != "HB-SRV-01") return null;
        var (jobs, runs) = (new JsonArray(), new List<object?[]>());
        // Maschinen, Mengen und Protokoll eines Laufs, wie sie die Programme nennen.
        object?[] Detail(int i, string tone, DateTimeOffset start, long size, string product, string target)
        {
            string At(int minutes) => start.AddMinutes(minutes).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var end = start.AddMinutes(product == BackupAreas.VeeamAgent ? 21 : 72);
            string[] end2 = tone switch { "bad" => [$"{At(12)}  Failed: The target is not available."], "warn" => [$"{At(60)}  Warning: Free space on the target is low."], _ => [] };
            if (product == BackupAreas.VeeamAgent)
                return [null, null, null, null, tone == "bad" ? null : "Ziel", target, null, string.Join('\n', [$"{At(0)}  Windows-Ereignis 110: Veeam Agent job \"Sicherung\" has been started.", .. end2, $"{At(21)}  Windows-Ereignis 190: Veeam Agent job \"Sicherung\" finished with {(tone == "bad" ? "Failed" : "Success")}."]), end];
            string Machine(string name, double share, string state) => string.Join('\t', name, state, (long)(size * share * 9), (long)(size * share * 1.9), state == "bad" ? "" : (long)(size * share), (int)(900 + share * 3000), state == "bad" ? "Das Ziel ist nicht erreichbar." : state == "warn" ? "Auf dem Ziel wird der Platz knapp." : "");
            return [size * 9, (long)(size * 1.9), size, 85L * 1024 * 1024 + i * 1024 * 1024, "Ziel", target,
                string.Join('\n', Machine("DEMO-DC-01", .2, "ok"), Machine("DEMO-SQL-01", .5, tone), Machine("DEMO-FILE-01", .3, "ok")),
                string.Join('\n', [$"{At(0)}  Job started", $"{At(1)}  Building list of machines to process", $"{At(2)}  Processing DEMO-DC-01", $"{At(9)}  Processing DEMO-SQL-01", .. end2, $"{At(40)}  Processing DEMO-FILE-01", $"{At(71)}  Load: Source 21% > Proxy 34% > Network 40% > Target 88%", $"{At(72)}  Primary bottleneck: Target"]), end];
        }
        void Job(string product, string title, string kind, string modes, string type, string target, double size, int count, int[] bad, int[] warn, string length, int? running = null, string? hint = null)
        {
            var id = DemoData.Id("backup:" + m.Name + title).ToString();
            var mine = Enumerable.Range(0, count).Select(i =>
            {
                var tone = bad.Contains(i) ? "bad" : warn.Contains(i) ? "warn" : "ok";
                var full = i % 7 == 5;
                return (object?[])[now.AddDays(-i).AddHours(-13), title, product, tone switch { "bad" => "Fehlgeschlagen", "warn" => "Mit Warnung", _ => "Erfolgreich" }, tone, full ? "Voll" : "Inkrementell", length, (long)(size * (full ? 6 : .8 + i % 5 * .1) * GB), tone switch { "bad" => "Das Ziel ist nicht erreichbar.", "warn" => "Auf dem Ziel wird der Platz knapp.", _ => null }, id, .. Detail(i, tone, now.AddDays(-i).AddHours(-13), (long)(size * (full ? 6 : .8 + i % 5 * .1) * GB), product, target)];
            }).ToList();
            runs.AddRange(mine);
            var last = mine[0];
            foreach (var row in Rows("title product kind state tone last mode duration size next target note result id type modes running percent begun",
                [title, product, kind, running is { } p ? $"Läuft, {p} %" : last[3], running is null ? last[4] : "info", ((DateTimeOffset)last[0]!).AddHours(1), last[5], length, last[7], now.AddHours(11), target, last[8] ?? hint, last[4], id, type, modes, running is null ? 0 : 1, running, running is null ? null : now.AddMinutes(-25)])) jobs.Add(row!.DeepClone());
        }
        if (m.Has("veeam"))
        {
            Job(BackupAreas.VeeamServer, "Server täglich", "Sicherung", "normal full", "job", "NAS Serverraum", 64, 30, [9, 10], [17], "1 Std. 12 Min.", running: 64);
            Job(BackupAreas.VeeamServer, "Kopie ins Lager", "Sicherungskopie", "normal", "job", "NAS Braunschweig", 60, 24, [], [0, 3], "2 Std. 5 Min.");
            Job(BackupAreas.VeeamServer, "Arbeitsplätze Fertigung", "Veeam Agent, verwaltet", "normal full", "computer", "NAS Serverraum", 12, 30, [0], [], "34 Min.");
        }
        else if (m.IsServer) Job(BackupAreas.Windows, "Windows-Server-Sicherung", "Dieses Gerät", "normal", "server", "Sicherungsplatte (E:)", 22, 21, [], [4], "48 Min.");
        else Job(BackupAreas.VeeamAgent, "Sicherung " + m.Name, "Dieses Gerät", "normal full standalone", "agent", "NAS", 7, 18, m.Index % 10 == 0 ? [0, 1, 2] : [4], [], "21 Min.");
        return (jobs, Rows("start title product state tone mode duration size note id processed read sent speed neck target objects log end", [.. runs.OrderByDescending(r => (DateTimeOffset)r[0]!)]));
    }
}
