using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>Baut für ein erfundenes Gerät dieselbe Meldung, die sonst der Agent schickt. Der Server speichert sie auf dem normalen Weg, neue Felder brauchen deshalb nur hier ein Beispiel.</summary>
internal static class DemoInventory
{
    /// <summary>Die Demo zeigt Geräte mit der Agent-Version, die zu diesem Server gehört. Nur dann ist alles freigeschaltet.</summary>
    public const string AgentVersion = "0.108.0";
    internal const long MB = 1L << 20, GB = 1L << 30;

    private sealed record Release(string Version, string Build, string? Kb);
    /// <summary>Je System der aktuelle und zwei ältere Stände, passend zu den Schwachstellen in cves.json.</summary>
    private static readonly Dictionary<string, (string Name, string Display, Release[] Releases)> Systems = new()
    {
        ["w11"] = ("Windows 11 Pro", "25H2", [new("10.0.26200.10185", "26200.10185", "KB5135659"), new("10.0.26200.9911", "26200.9911", "KB5132043"), new("10.0.26200.8655", "26200.8655", null)]),
        ["w11old"] = ("Windows 11 Pro", "24H2", [new("10.0.26100.10185", "26100.10185", "KB5135659"), new("10.0.26100.9911", "26100.9911", "KB5132043"), new("10.0.26100.8655", "26100.8655", null)]),
        ["w10"] = ("Windows 10 Pro", "22H2", [new("10.0.19045.7940", "19045.7940", "KB5134642"), new("10.0.19045.7846", "19045.7846", "KB5131096"), new("10.0.19045.7417", "19045.7417", null)]),
        ["s2025"] = ("Windows Server 2025 Standard", "24H2", [new("10.0.26100.33917", "26100.33917", "KB5134633"), new("10.0.26100.33730", "26100.33730", "KB5131077"), new("10.0.26100.32995", "26100.32995", null)]),
        ["s2022"] = ("Windows Server 2022 Standard", "21H2", [new("10.0.20348.6016", "20348.6016", "KB5133464"), new("10.0.20348.5870", "20348.5870", "KB5131090"), new("10.0.20348.5256", "20348.5256", null)]),
        ["s2019"] = ("Windows Server 2019 Standard", "1809", [new("10.0.17763.9623", "17763.9623", "KB5134640"), new("10.0.17763.9487", "17763.9487", "KB5131085"), new("10.0.17763.8880", "17763.8880", null)]),
        ["ubuntu"] = ("Ubuntu 24.04.5 LTS", "noble", [new("24.04", "24.04", null)]), ["debian"] = ("Debian GNU/Linux 13 (trixie)", "trixie", [new("13", "13", null)]), ["pve"] = ("Proxmox VE 9.1", "trixie", [new("13", "13", null)]), ["pbs"] = ("Proxmox Backup Server 4.2", "trixie", [new("13", "13", null)]),
        ["mac"] = ("macOS 27.3", "27.3", [new("27.3", "26D60", null), new("27.1", "26B91", null)]),
    };

    private sealed record App(string Name, string Winget, string Publisher, string[] Versions, int Size, string For);
    /// <summary>Versionen: aktuell, etwas älter, alt. „For“ nennt, wer es hat: * alle, s Server, d Arbeitsplätze, sonst ein Teil davon.</summary>
    private static readonly App[] Apps =
    [
        new("Microsoft Edge", "Microsoft.Edge", "Microsoft Corporation", ["159.0.4402.70", "156.0.4314.62", "149.0.4022.52"], 640, "*"),
        new("Google Chrome", "Google.Chrome", "Google LLC", ["159.0.8154.112", "156.0.8055.92", "149.0.7827.60"], 620, "d1"),
        new("Mozilla Firefox (x64 de)", "Mozilla.Firefox.de", "Mozilla", ["162.0", "153.0.2", "148.0"], 280, "d2"),
        new("Mozilla Thunderbird (x64 de)", "Mozilla.Thunderbird.de", "Mozilla", ["162.0", "153.0", "148.0"], 310, "d3"),
        new("7-Zip {0} (x64)", "7zip.7zip", "Igor Pavlov", ["26.06", "26.00", "24.08"], 6, "*"),
        new("WinRAR {0} (64-Bit)", "RARLab.WinRAR", "win.rar GmbH", ["7.13", "7.11", "7.01"], 9, "d4"),
        new("Notepad++ (64-bit x64)", "Notepad++.Notepad++", "Notepad++ Team", ["8.9.6.4", "8.9.5", "8.8.1"], 18, "s"),
        new("PuTTY release {0} (64-bit)", "PuTTY.PuTTY", "Simon Tatham", ["0.84", "0.83", "0.78"], 7, "s"),
        new("VLC media player", "VideoLAN.VLC", "VideoLAN", ["3.0.21", "3.0.21", "3.0.18"], 190, "d2"),
        new("LibreOffice {0}", "TheDocumentFoundation.LibreOffice", "The Document Foundation", ["26.2.4.2", "25.8.5.2", "25.2.0.3"], 820, "d5"),
        new("Adobe Acrobat (64-bit)", "Adobe.Acrobat.Reader.64-bit", "Adobe", ["26.002.21901", "26.001.21400", "25.001.20997"], 710, "d1"),
        new("Zoom Workplace (64-bit)", "Zoom.Zoom", "Zoom Communications, Inc.", ["7.0.5.4120", "6.6.10.2208", "6.5.0.1800"], 460, "d3"),
        new("Microsoft Visual Studio Code", "Microsoft.VisualStudioCode", "Microsoft Corporation", ["1.149.2", "1.141.0", "1.139.0"], 410, "d6"),
        new("Greenshot {0}", "Greenshot.Greenshot", "Greenshot", ["1.3.312", "1.3.301", "1.2.10.6"], 4, "d2"),
        new("KeePass Password Safe 2.{1}", "DominikReichl.KeePass", "Dominik Reichl", ["2.60", "2.60", "2.53"], 12, "d3"),
        new("Microsoft Visual C++ v14 Redistributable (x64)", "Microsoft.VCRedist.2015+.x64", "Microsoft Corporation", ["14.50.35719.0", "14.50.35719.0", "14.42.34433.0"], 21, "*"),
    ];

    /// <summary>Name und neueste Version eines Programms aus winget.</summary>
    internal static (string Title, string Version) Newest(string winget)
    {
        var app = Apps.First(a => a.Winget == winget);
        return (string.Format(System.Globalization.CultureInfo.InvariantCulture, app.Name, app.Versions[0], app.Versions[0].Split('.')[^1]), app.Versions[0]);
    }

    /// <summary>Die Programme der Geräte als Einträge im Katalog (ab 0.99.0).</summary>
    internal static List<Data.PackageCatalogEntity> Catalog() => [.. Apps.Select(a => new Data.PackageCatalogEntity { Manager = "winget", PackageId = a.Winget, Name = Newest(a.Winget).Title, Publisher = a.Publisher, Moniker = a.Winget.Split('.')[^1].ToLowerInvariant(), Versions = [.. a.Versions.Distinct()] })];
    internal static IEnumerable<(string Name, string Version, string Description)> AptCatalog() => Packages.Select(p => (p.Name, p.Version, p.Text));

    private static readonly (string Name, string Version, string Publisher, int Size, string For)[] Others =
    [
        ("Microsoft 365 Apps for Business - de-de", "16.0.19822.20114", "Microsoft Corporation", 3900, "d0"), ("Microsoft Teams", "26310.202.4210.8830", "Microsoft Corporation", 540, "d0"), ("Beispiel Warenwirtschaft 2026", "26.4.1", "Beispiel Software GmbH", 1240, "d1"),
        ("Beispiel Zeiterfassung", "9.2.0", "Beispiel Software GmbH", 88, "d0"), ("Beispiel CAD 2026", "33.1.204", "Muster Konstruktionssoftware", 12400, "cad"), ("Kassensoftware Probe", "14.8.3", "Probe Kassensysteme", 620, "pos"),
        ("Druckertreiber Universal PCL6", "3.9.0.0", "Beispiel Drucksysteme", 96, "d1"), ("Microsoft SQL Server 2022 (64-bit)", "16.0.4215.2", "Microsoft Corporation", 5200, "sql"), ("Veeam Backup & Replication", "13.0.1.1071", "Veeam Software Group GmbH", 6100, "veeam"),
        ("Microsoft Exchange Server SE", "15.2.2562.35", "Microsoft Corporation", 14800, "exchange"),
    ];

    private static readonly (string Name, string Version, string Old, string? Source, string Text)[] Packages =
    [
        ("openssl", "3.0.13-0ubuntu3.18", "3.0.13-0ubuntu3.14", null, "Secure Sockets Layer toolkit"), ("curl", "8.5.0-2ubuntu10.17", "8.5.0-2ubuntu10.11", null, "command line tool for transferring data"),
        ("openssh-server", "1:9.6p1-3ubuntu13.20", "1:9.6p1-3ubuntu13.15", "openssh", "secure shell server"), ("nginx", "1.24.0-2ubuntu7.20", "1.24.0-2ubuntu7.18", null, "small, powerful web server"),
        ("sudo", "1.9.15p5-3ubuntu5.24.04.5", "1.9.15p5-3ubuntu5.24.04.3", null, "Provide limited super user privileges"), ("vim", "2:9.1.0016-1ubuntu7.22", "2:9.1.0016-1ubuntu7.18", null, "Vi IMproved"),
        ("bash", "5.2.21-2ubuntu4", "5.2.21-2ubuntu4", null, "GNU Bourne Again SHell"), ("systemd", "255.4-1ubuntu8.14", "255.4-1ubuntu8.12", null, "system and service manager"), ("ufw", "0.36.2-6", "0.36.2-6", null, "Uncomplicated Firewall"),
        ("unattended-upgrades", "2.9.1+nmu4ubuntu1", "2.9.1+nmu4ubuntu1", null, "automatic installation of security upgrades"), ("rsync", "3.2.7-1ubuntu1.5", "3.2.7-1ubuntu1.4", null, "fast, versatile file-copying tool"), ("htop", "3.3.0-4build1", "3.3.0-4build1", null, "interactive processes viewer"),
    ];

    /// <summary>Hat dieses Gerät ein Programm mit dieser Kennzeichnung?</summary>
    private static bool Matches(DemoMachine m, string who) => who switch
    {
        "*" => true, "s" => m.IsServer || m.Index % 5 == 0, "cad" => m.Cores == 24, "d0" => !m.IsServer && !m.Has("pos"), "d1" => !m.IsServer,
        ['d', var n] => !m.IsServer && !m.Has("pos") && m.Index % (n - '0') == 0, _ => m.Has(who),
    };

    /// <summary>Wie weit ein Programm zurückliegt. Auch auf einem gepflegten Gerät fehlt hier und da eins.</summary>
    private static int Lag(DemoMachine m, int app) => m.Behind == 2 ? 2 - app % 2 : m.Behind == 1 ? (app + m.Index) % 3 == 0 ? 1 : 0 : (app * 7 + m.Index) % 23 == 0 ? 1 : 0;

    public static List<SoftwareDto> Software(DemoMachine m, DateTimeOffset now)
    {
        DateOnly Day(int n) => DateOnly.FromDateTime(now.AddDays(-(n * 41 + m.Index * 13) % 600 - 5).DateTime);
        if (m.Windows)
        {
            var list = new List<SoftwareDto>();
            foreach (var (a, i) in Apps.Select((a, i) => (a, i)).Where(x => Matches(m, x.a.For)))
            {
                var version = a.Versions[Lag(m, i)];
                var name = string.Format(System.Globalization.CultureInfo.InvariantCulture, a.Name, version, version.Split('.')[^1]);
                list.Add(new("HKLM64|" + a.Winget, name, version, a.Publisher, $@"C:\Program Files\{a.Winget.Split('.')[^1]}", "exe", "machine", null, Day(i), a.Size * MB, a.Winget != "Microsoft.Edge"));
            }
            foreach (var (o, i) in Others.Select((o, i) => (o, i)).Where(x => Matches(m, x.o.For)))
                list.Add(new("HKLM64|" + o.Name, o.Name, o.Name == DemoOwnPackages.Clock && m.Index % 3 == 1 ? DemoOwnPackages.ClockNow : m.Name == "DO-PC-03" && o.Version == "26.4.1" ? DemoOwnPackages.Tested : o.Version, o.Publisher, $@"C:\Program Files\{o.Publisher.Split(' ')[0]}", "exe", "machine", null, Day(i + 20), o.Size * MB, true));
            list.Add(new("HKLM64|BastionAgent", "Bastion Agent", AgentVersion, "Bastion RMM", @"C:\Program Files\Bastion\Agent", "exe", "machine", null, Day(3), 92 * MB, false));
            if (m.Index % 7 == 4 && !m.IsServer) list.Add(new("HKLM32|AnyDesk", "AnyDesk", "9.0.3", "AnyDesk Software GmbH", @"C:\Program Files (x86)\AnyDesk", "exe32", "machine", null, Day(9), 9 * MB, true));
            return list;
        }
        if (m.Mac)
            return [.. new (string Name, string Version, string Maker, int Size)[] { ("Google Chrome", m.Index % 2 == 0 ? "156.0.8055.92" : "159.0.8154.112", "Google LLC", 1300), ("Firefox", "162.0", "Mozilla", 410), ("Beispiel Zeichnen", "8.4", "Muster Konstruktionssoftware", 2900), ("Microsoft Word", "16.104", "Microsoft Corporation", 2300), ("Microsoft Excel", "16.104", "Microsoft Corporation", 2100), ("VLC", "3.0.21", "VideoLAN", 170), ("Visual Studio Code", "1.149.2", "Microsoft Corporation", 560) }
                .Select((a, i) => new SoftwareDto("app|/Applications/" + a.Name, a.Name, a.Version, a.Maker, $"/Applications/{a.Name}.app", "app", "machine", null, Day(i), a.Size * MB, true)), new("app|/Applications/Bastion", "Bastion Agent", AgentVersion, "Bastion RMM", "/usr/local/bastion", "app", "machine", null, Day(3), 95 * MB, false)];
        return [.. Packages.Where(p => p.Name != "nginx" || m.Has("docker") || m.Os == "debian").Select((p, i) =>
        {
            var version = m.Behind > 0 ? p.Old : p.Version;
            if (m.Os != "ubuntu") version = version.Split("ubuntu")[0] + "+deb13u2";
            return new SoftwareDto("dpkg|" + p.Name, p.Name, version, m.Os == "ubuntu" ? "Ubuntu Developers" : "Debian", null, "dpkg", "machine", null, Day(i), (3 + i * 4) * MB, i > 5, p.Source, version, Detail: p.Text);
        }), .. m.Has("database") ? [new SoftwareDto("dpkg|postgresql-16", "postgresql-16", "16.15-0ubuntu0.24.04.1", "Ubuntu Developers", null, "dpkg", "machine", null, Day(4), 58 * MB, true, "postgresql-16", "16.15-0ubuntu0.24.04.1", Detail: "The World's Most Advanced Open Source Relational Database")] : Array.Empty<SoftwareDto>()];
    }

    /// <summary>Offene Updates, wie sie die Suche am Gerät liefert. Alles Installierte stammt aus <see cref="Software"/>.</summary>
    public static UpdateStateDto Updates(DemoMachine m, DateTimeOffset now)
    {
        var software = Software(m, now);
        var apps = new List<AppVersionDto>();
        var available = new List<UpdateDto>();
        List<UpdateDto>? optional = null;
        var history = new List<UpdateDto>();
        var extras = new List<ExtraUpdateDto>();
        if (m.Windows)
        {
            foreach (var a in Apps)
                if (software.FirstOrDefault(s => s.Id == "HKLM64|" + a.Winget) is { } s)
                {
                    var open = s.Version != a.Versions[0] ? a.Versions[0] : null;
                    apps.Add(new(s.Name, a.Winget, s.Version!, open, "winget"));
                    if (open is not null) available.Add(new("winget:" + a.Winget, s.Name, null, "Anwendung", null, null, "available", null, false, "winget", s.Version, open));
                }
            var (name, display, releases) = Systems[m.Os];
            var title = $"{(m.IsServer ? name.Replace(" Standard", "") : name.Replace(" Pro", ""))} Version {display}";
            for (var i = 0; i < Math.Min(m.Behind, 1); i++) available.Insert(0, new("kb-" + releases[0].Kb, $"2026-12 Kumulatives Update für {title} für x64-basierte Systeme ({releases[0].Kb})", releases[0].Kb, "Sicherheitsupdates", "Critical", 90_700 * MB, "available", now.AddDays(-16), true, Categories: Security + "," + (m.IsServer ? ProductServer : ProductClient)));
            if (!m.IsServer && m.Index % 2 == 1) optional = [new("preview", $"2026-12 Vorschau eines kumulativen Updates für {title} für x64-basierte Systeme (KB5129999)", "KB5129999", "Updates", null, 88_400 * MB, "available", now.AddDays(-5), true, Categories: Plain + "," + ProductClient, Optional: true)];
            if (m.Os == "w11old") (optional ??= []).Add(new("feature", "Windows 11, version 26H2", "KB5121794", "Upgrades", null, null, "available", now.AddDays(-70), true, Categories: Upgrades + "," + ProductClient, Optional: true));
            if (m.Behind > 0) available.Add(new("def", "Security Intelligence-Update für Microsoft Defender Antivirus - KB2267602", "KB2267602", "Definitionsupdates", null, 1_540 * MB, "available", now.AddHours(-9), false, Categories: Definitions));
            if (m.Behind == 2) available.Add(new("net", "2026-11 Kumulatives Update für .NET Framework 3.5 und 4.8.1 (KB5126710)", "KB5126710", "Sicherheitsupdates", "Important", 72 * MB, "available", now.AddDays(-44), true, Categories: Security + "," + ProductNet));
            if (m is { Virtual: false, IsServer: false } && m.Index % 5 == 1) (optional ??= []).Add(new("drv", "Beispiel Netzwerk - Net - 12.19.2.65", null, "Treiber", null, 3 * MB, "available", now.AddDays(-23), true, Categories: Drivers, Optional: true, DriverClass: "Net"));
            if (m is { Virtual: false, IsServer: false } && m.Index % 7 == 2) (optional ??= []).Add(new("fw", "Beispiel Computer - Firmware - 1.21.1", null, "Treiber", null, 14 * MB, "available", now.AddDays(-12), true, Categories: Drivers, Optional: true, DriverClass: "Firmware"));
            string[] months = ["2026-12", "2026-11", "2026-10", "2026-09", "2026-08", "2026-07"];
            for (var i = m.Behind; i < months.Length; i++)
                history.Add(new($"h{i}", $"{months[i]} Kumulatives Update für {title} ({(i < releases.Length && releases[i].Kb is { } kb ? kb : "KB51" + (30000 - i * 1713 - m.Os.Length))})", i < releases.Length ? releases[i].Kb : null, "Sicherheitsupdates", "Critical", null, "installed", now.AddDays(-12 - i * 30 - m.Index % 6).AddHours(-m.Index % 9), true, Client: i > 2 ? "UpdateOrchestrator" : i == m.Behind ? "Bastion" : m.Index % 3 == 0 ? "Bastion" : "UpdateOrchestrator"));
            history.Add(new("sig", "Security Intelligence-Update für Microsoft Defender Antivirus - KB2267602 (Version 1.451.312.0)", "KB2267602", "Definitionsupdates", null, null, "installed", now.AddHours(-20 - m.Index % 5), false, Client: "Windows Defender"));
            if (m.Index % 6 == 2) history.Add(new("hf", "2026-10 Kumulatives Update für .NET Framework 3.5 und 4.8.1 (KB5121904)", "KB5121904", "Sicherheitsupdates", "Important", null, "failed", now.AddDays(-9), false, Reason: "0x80070643", Client: m.Index % 4 == 0 ? "UpdateOrchestrator" : "Bastion"));
            // Windows hat es installiert, dabei aber Fehler gemeldet.
            if (m.Index % 9 == 5) history.Add(new("hp", "2026-12 Update für Microsoft Visual C++ (KB5139911)", "KB5139911", "Updates", "Important", null, "installed", now.AddDays(-4).AddHours(-m.Index % 7), false, Reason: "0x8024200B", Client: "Bastion"));
            if (m.Index % 4 == 0 && !m.Virtual) extras.Add(new("vendor:bios", "BIOS-Update " + m.Model, "vendor", "1.18.0", "1.21.1", "install", "Danach ist ein Neustart nötig", true));
            if (!m.IsServer) extras.Add(new("store:all", "Apps aus dem Microsoft Store", "store", null, null, "trigger", "Stößt die Suche des Stores an"));
        }
        else if (m.Mac)
        {
            foreach (var s in software.Where(s => s.Name != "Bastion Agent")) apps.Add(new(s.Name, s.Name.ToLowerInvariant().Replace(' ', '-'), s.Version!, s is { Name: "Google Chrome", Version: "156.0.8055.92" } ? "159.0.8154.112" : null, "cask"));
            foreach (var a in apps.Where(a => a.Available is not null)) available.Add(new("cask:" + a.Id, a.Name, null, "Homebrew (App)", null, null, "available", null, false, "cask", a.Version, a.Available));
            if (m.Index % 2 == 0) available.Add(new("macos-safari", "Safari 27.3", null, null, null, 210 * MB, "available", now.AddDays(-6), false, "macos", "27.2", "27.3"));
        }
        else foreach (var p in Packages)
            if (software.FirstOrDefault(s => s.Name == p.Name) is { } s && m is { Behind: > 0, Os: "ubuntu" } && p.Old != p.Version) available.Add(new(p.Name, p.Name, null, "Sicherheit", null, null, "available", now.AddDays(-4), p.Name == "systemd", "apt", s.Version, p.Version));
        return new(now.AddMinutes(-40 - m.Index), m.Windows ? "Windows Update" : m.Mac ? "macOS" : "apt", available, history, null, 0, null, null, m is { Behind: 2 } || m.Index % 9 == 5, true, apps, m.Windows ? ["winget"] : m.Mac ? ["brew", "cask"] : m.Os == "ubuntu" ? ["apt", "snap", "flatpak"] : ["apt"], [], Optional: optional, Extras: extras,
            Compared: m.Mac ? software.Select(s => s.Id).ToList() : null, Failures: Busy.Contains(m.Name) ? [new("winget:7zip.7zip", Newest("7zip.7zip").Title, "winget", Newest("7zip.7zip").Version, now.AddHours(-26), "Es lief gerade eine andere Installation.", null, true)] : null, Categories: m.Windows ? Categories : null);
    }

    // Diese Kennungen vergibt Microsoft, sie sind auf allen Geräten gleich.
    private const string Security = "0fa1201d-4330-4fa8-8ae9-b877473b6441", Definitions = "e0789628-ce08-4437-be74-2495b842f43b", Drivers = "ebfc1fc5-71a4-4f7b-9aca-3b9a503104a0", Upgrades = "3689bdc8-b205-4af4-8d4a-a63924c5e9d5", Plain = "cd5ffd1e-e932-4e3a-bf74-18bf0b1bbd83";
    private const string ProductClient = "72e7624a-5b00-45d2-b92f-e561c0a6a160", ProductServer = "71718f13-7324-4b0f-8f9e-2ca9dc978e53", ProductNet = "3a4c0d1e-0f36-4d7b-9d0c-5b1f6c0a7e11";
    private static readonly UpdateCategoryDto[] Categories =
    [
        new(Security, "Sicherheitsupdates", "Behebt eine Sicherheitslücke in einem bestimmten Produkt.", "UpdateClassification"), new(Definitions, "Definitionsupdates", "Aktualisiert die Erkennung von Viren und anderer Schadsoftware.", "UpdateClassification"),
        new("e6cf1350-c01b-414d-a61f-263d14d133b4", "Wichtige Updates", "Behebt einen schweren Fehler, der nicht die Sicherheit betrifft.", "UpdateClassification"), new("28bc880e-0592-4cbf-8f95-c79b17911d5f", "Updaterollups", "Fasst mehrere Updates zusammen.", "UpdateClassification"),
        new(Plain, "Updates", "Behebt einen einzelnen Fehler, der nicht die Sicherheit betrifft.", "UpdateClassification"), new(Drivers, "Treiber", "Steuert die Hardware des Geräts.", "UpdateClassification"),
        new(Upgrades, "Upgrades", "Neue Version eines Produkts.", "UpdateClassification"),
        new(ProductClient, "Windows 11", null, "Product"), new(ProductServer, "Windows Server", null, "Product"), new(ProductNet, ".NET Framework", null, "Product"),
    ];

    /// <summary>Hier scheiterte das Update von 7-Zip, siehe <see cref="DemoInstallErrors"/>.</summary>
    internal static readonly string[] Busy = ["HL-KASSE-01", "KI-KASSE-01", "HAN-PC-HALLE"];

    public static AgentHealthDto Health(DemoMachine m, UpdateStateDto updates, DateTimeOffset now)
    {
        var system = m.Windows ? PendingUpdates.Windows(updates.Available) : updates.Available;
        var software = PendingUpdates.Software(updates.Apps ?? []);
        return new(m.Windows ? m.Behind == 2 ? "disabled" : "ok" : null, updates.RebootPending, updates.RebootPending ? !m.Windows ? ["Systemupdate"] : m.Index % 3 == 0 ? ["Windows-Update"] : ["Windows-Update", "Windows-Komponenten", "Dateiersetzungen"] : [],
            m.Index % 11 == 1 ? [new("warn", "Updates", "Die Suche nach Updates hat einmal zu lange gedauert.", 2, now.AddHours(-5))] : [],
            m.Has("hyperv"), m is { Windows: true, IsServer: true }, m.Has("docker"), m.Has("proxmox"), system.Count, m.Windows ? software.Count : null, software, m.Windows ? [.. system] : null, m.Has("terminal"),
            m.Windows ? new([new(m.Index % 8 == 3 ? "Beispiel Endpoint Security" : "Microsoft Defender Antivirus", m.Behind < 2, m.Behind > 1, now.AddHours(m.Behind > 1 ? -210 : -6))], m.Laptop ? m.Index % 5 != 3 : m.IsServer ? null : m.Index % 3 == 0, now.AddDays(-m.Index % 20 - 1)) : null,
            m.Name is "HL-SRV-01" ? ["Beispiel Hotelschnittstelle"] : m.Has("docker") ? ["fwupd-refresh.service"] : [], m.Windows || m.Mac, m.Windows ? "windows" : m.Mac ? "mac" : m.Os == "ubuntu" ? "ufw" : null,
            m.Windows && Matches(m, "d0") ? new("O365BusinessRetail", "16.0.19822.20114", "492350f6-3a01-4f97-b9c0-c7c6ddf67d60", "x64") : null, m.Has("proxmox") ? "9.1.4" : null, UpdatesHeld: m.Windows ? false : null, Wsus: m.Windows ? false : null, OptionalUpdates: updates.Optional, Roles: m.IsServer ? DemoServices.Of(m) : null);
    }

    private static List<ServiceDto> Services(DemoMachine m)
    {
        var list = new List<ServiceDto>();
        void Add(string name, string display, bool on = true, string start = "auto", bool own = false, string? text = null) => list.Add(new(name, display, on ? "running" : "stopped", start, on ? 800 + name.Length * 173 % 7000 + m.Index : 0, text, own ? true : null));
        if (m.Windows)
        {
            Add("Dhcp", "DHCP-Client"); Add("Dnscache", "DNS-Client"); Add("EventLog", "Windows-Ereignisprotokoll"); Add("LanmanServer", "Server"); Add("LanmanWorkstation", "Arbeitsstationsdienst"); Add("mpssvc", "Windows Defender Firewall");
            Add("Spooler", "Druckwarteschlange", text: "Verwaltet alle Druckaufträge an diesem Gerät."); Add("Schedule", "Aufgabenplanung"); Add("W32Time", "Windows-Zeitgeber"); Add("WinDefend", "Microsoft Defender Antivirus-Dienst", m.Index % 8 != 3); Add("wuauserv", "Windows Update", false, "manual");
            Add("TermService", "Remotedesktopdienste", m.IsServer, "manual"); Add("RemoteRegistry", "Remoteregistrierung", false, "disabled"); Add("BITS", "Intelligenter Hintergrundübertragungsdienst", false, "delayed"); Add("BastionAgent", "Bastion Agent", text: "Verbindet dieses Gerät mit Bastion.");
            if (m.Has("dc")) { Add("NTDS", "Active Directory-Domänendienste"); Add("DNS", "DNS-Server"); Add("DHCPServer", "DHCP-Server"); Add("Kdc", "Kerberos-Schlüsselverteilungscenter"); }
            if (m.Has("hyperv")) Add("vmms", "Verwaltung für virtuelle Hyper-V-Computer");
            if (m.Has("sql")) { Add("MSSQLSERVER", "SQL Server (MSSQLSERVER)", own: true); Add("SQLSERVERAGENT", "SQL Server-Agent (MSSQLSERVER)", own: true); }
            if (m.Has("iis")) Add("W3SVC", "WWW-Publishingdienst");
            if (m.Has("exchange")) { Add("MSExchangeIS", "Microsoft Exchange-Informationsspeicher", own: true); Add("MSExchangeTransport", "Microsoft Exchange-Transport", own: true); }
            if (m.Has("veeam")) { Add("VeeamBackupSvc", "Veeam Backup Service", own: true); Add("VeeamBrokerSvc", "Veeam Broker Service", own: true); }
            if (m.Name == "HL-SRV-01") Add("DemoHotel", "Beispiel Hotelschnittstelle", false, own: true, text: "Überträgt Buchungen an die Kasse.");
            if (m.Has("pos")) Add("ProbeKasse", "Kassendienst Probe", own: true);
            if (!m.IsServer) Add("DemoZeit", "Beispiel Zeiterfassung", own: true, text: "Meldet Beginn und Ende der Arbeitszeit.");
        }
        else if (m.Mac) { Add("com.example.zeichnen.helper", "Beispiel Zeichnen Helfer", own: true); Add("com.apple.mDNSResponder", "mDNSResponder"); Add("com.apple.backupd", "Time Machine"); Add("bastion-agent", "Bastion Agent"); }
        else
        {
            foreach (var (name, text) in new[] { ("ssh", "OpenBSD Secure Shell server"), ("cron", "Regular background program processing daemon"), ("systemd-timesyncd", "Network Time Synchronization"), ("unattended-upgrades", "Unattended Upgrades Shutdown"), ("bastion-agent", "Bastion Agent") }) Add(name, text);
            if (m.Has("docker")) { Add("docker", "Docker Application Container Engine"); Add("nginx", "A high performance web server and a reverse proxy server"); Add("fwupd-refresh", "Refresh fwupd metadata and update motd", false); Add("demo-portal", "Beispiel Kundenportal", own: true); }
            if (m.Has("database")) Add("postgresql", "PostgreSQL RDBMS");
            if (m.Has("pbs")) { Add("proxmox-backup", "Proxmox Backup API Server"); Add("proxmox-backup-proxy", "Proxmox Backup API Proxy Server"); }
            if (m.Has("proxmox")) { Add("pveproxy", "PVE API Proxy Server"); Add("pvedaemon", "PVE API Daemon"); }
            if (m.Has("files")) Add("smbd", "Samba SMB Daemon");
        }
        return list;
    }

    internal static LocalUsersDto Users(DemoMachine m, DateTimeOffset now)
    {
        var (first, last) = m.User;
        LocalUserDto User(string name, string? full, bool enabled = true, bool admin = false, bool builtIn = false, int days = 60, double? login = 1, string? text = null, bool locked = false, string? ou = null)
            => new(name, full, enabled, admin, builtIn, now.AddDays(-days), login is { } l ? now.AddDays(-l) : null, text, locked, ou);
        if (m.Has("dc"))
        {
            var objects = DemoDirectory.Objects(m, now);
            var units = new ActiveDirectory.AdTree(objects);
            return new("ad", DemoData.DomainOf(m.Site), [.. Enumerable.Range(0, objects.Items.Count).Where(i => units[i].Kind == AdObjectKinds.User && !units[i].Is(AdFlags.Hidden)).Select(i => (o: units[i], ou: units[units[i].Parent].Name)).Select(x =>
                new LocalUserDto(x.o.Sam!, x.o.Name, !x.o.Is(AdFlags.Disabled), x.o.Is(AdFlags.Admin), x.o.Is(AdFlags.System), DateTimeOffset.FromUnixTimeSeconds(x.o.PasswordSet), x.o.LastLogon > 0 ? DateTimeOffset.FromUnixTimeSeconds(x.o.LastLogon) : null, x.o.Text, x.o.Is(AdFlags.Locked), x.ou))]);
        }
        if (m.Windows) return new("local", null, [User("Administrator", null, false, true, true, 400, null), User("Gast", null, false, false, true, 900, null), User("bastion-admin", "Bastion", true, true, false, 12, null, "Von Bastion verwaltet"), .. m.IsServer || m.Joined ? Array.Empty<LocalUserDto>() : [User(m.UserAccount, $"{first} {last}", admin: m.Index % 4 == 1)], .. m.Index % 4 == 2 ? [User("Techniker-alt", "Früherer Dienstleister", true, true, false, 1200, 410)] : Array.Empty<LocalUserDto>()]);
        return new("local", null, [User("root", "root", true, true, true, 300, 2), .. m.Mac ? [User(m.UserAccount.Replace(".", ""), $"{first} {last}", admin: true)] : new[] { User("technik", "Technik", admin: true), User("deploy", "Bereitstellung", login: 6) }]);
    }

    private static HardwareDto Hardware(DemoMachine m)
    {
        var maker = m.Virtual ? "Hersteller der Virtualisierung" : m.Maker;
        var sticks = m.Virtual ? 1 : m.IsServer ? 8 : 2;
        var nics = new List<NicDto> { new(m.Laptop ? "WLAN" : m.Windows ? "Ethernet" : m.Mac ? "en0" : "eth0", m.Laptop ? "Beispiel Wi-Fi 6E 160 MHz" : "Beispiel Gigabit Ethernet", m.Laptop ? "wireless" : "ethernet", true, m.MacAddress, [m.Ip], [m.Gateway], [m.Has("dc") ? "127.0.0.1" : m.Gateway], m.Laptop ? 1_201_000_000 : m.IsServer && !m.Virtual ? 10_000_000_000 : 1_000_000_000, !m.IsServer, 25, true, [24]) };
        if (m.Has("hyperv")) nics.Add(new("vEthernet (Intern)", "Hyper-V Virtual Ethernet Adapter", "ethernet", true, "02:00:5E:FF:00:01", ["172.30.0.1"], [], [], 10_000_000_000, false, 5000, false, [24]));
        if (m.Container) return new(new(m.Cpu, m.Cores, Math.Max(1, m.Cores / 2), 1, "x64", null, null, null, null, null, null, null), nics, [], [], []);
        return new(new(m.Cpu, m.Cores, Math.Max(1, m.Cores / 2), m is { IsServer: true, Virtual: false } ? 2 : 1, m.Mac ? "arm64" : "x64", maker, m.Behind > 0 ? "1.18.0" : "1.21.1", m.Behind > 0 ? "2025-03-11" : "2026-08-19", maker, m.Model, "SN" + (70000 + m.Index * 37), m.Laptop ? 10 : m.IsServer ? 23 : 3),
            nics, [.. Enumerable.Range(1, sticks).Select(i => new MemoryModuleDto("DIMM " + i, m.Ram * GB / sticks, m.Virtual ? null : m.Cores == 4 ? "DDR4" : "DDR5", m.Virtual ? null : m.Cores == 4 ? 2400 : 5600, m.Virtual ? null : "Beispiel Memory", m.Virtual ? null : $"BX-{m.Ram / sticks}G"))],
            m.IsServer ? [] : m.Laptop ? [new("Interner Bildschirm", 1920, 1200, 60, "Beispiel Display", "intern", null, 14), .. m.Index % 2 == 0 ? [new MonitorDto("Office 27", 2560, 1440, 60, "Beispiel Display", "HDMI", "D27" + m.Index, 27)] : Array.Empty<MonitorDto>()] : [new("Office 24", 1920, 1080, 60, "Beispiel Display", "DisplayPort", "D24" + m.Index, 23.8), new("Office 24", 1920, 1080, 60, "Beispiel Display", "HDMI", "E24" + m.Index, 23.8)],
            [new(m.Virtual ? "Virtuelle Grafikkarte" : m.Cores == 24 ? "NVIDIA RTX A2000 12GB" : m.Mac ? m.Cpu : m.IsServer ? "Matrox G200eW3" : m.Cpu.Contains("AMD", StringComparison.Ordinal) ? "AMD Radeon 780M Graphics" : "Intel(R) UHD Graphics 770", "32.0.101.7026", m.Cores == 24 ? 12 * GB : 1 * GB)]);
    }

    private static List<DriveDto> Drives(DemoMachine m)
    {
        var (total, name) = ((long)m.Disk * 1_000_000_000, m.Windows ? "C:" : "/");
        if (!m.IsServer || m.Disk <= 500) return [new(name, m.Windows ? "System" : null, m.Windows ? "NTFS" : m.Mac ? "apfs" : "ext4", total, (long)(total * (1 - m.Used)), true, true)];
        var system = 200_000_000_000L;
        return [new(name, m.Windows ? "System" : null, m.Windows ? "NTFS" : "ext4", system, (long)(system * .46), true, true), new(m.Windows ? "D:" : m.Has("proxmox") ? "/var/lib/vz" : "/srv", m.Windows ? m.Has("veeam") ? "Sicherungen" : "Daten" : null, m.Windows ? "NTFS" : "ext4", total - system, (long)((total - system) * (1 - m.Used)), false, !m.Has("veeam"))];
    }

    private static List<RoleDto>? Roles(DemoMachine m)
    {
        if (m is not { Windows: true, IsServer: true }) return null;
        var list = new List<RoleDto> { new("FileAndStorage-Services", "Datei- und Speicherdienste", "role", null), new("NET-Framework-45-Core", ".NET Framework 4.8", "feature", null), new("PowerShell", "Windows PowerShell 5.1", "feature", null), new("RSAT", "Remoteserver-Verwaltungstools", "feature", null) };
        if (m.Has("dc")) list.AddRange([new("AD-Domain-Services", "Active Directory-Domänendienste", "role", null), new("DNS", "DNS-Server", "role", null), new("DHCP", "DHCP-Server", "role", null)]);
        if (m.Has("hyperv")) list.Add(new("Hyper-V", "Hyper-V", "role", null));
        if (m.Has("files")) list.Add(new("FS-FileServer", "Dateiserver", "roleservice", "FileAndStorage-Services"));
        if (m.Has("iis")) list.Add(new("Web-Server", "Webserver (IIS)", "role", null));
        if (m.Has("terminal")) list.Add(new("RDS-RD-Server", "Remotedesktop-Sitzungshost", "roleservice", "Remote-Desktop-Services"));
        return list;
    }

    private static List<BitLockerVolumeDto>? BitLocker(DemoMachine m)
    {
        if (!m.Windows || m.IsServer) return null;
        var on = Health(m, Updates(m, DateTimeOffset.UnixEpoch), DateTimeOffset.UnixEpoch).Security!.BitLocker == true;
        return [new("C:", "System", on, on ? "XTS-AES 256" : null, on ? [RecoveryKey(m.Name)] : [], on ? BitLockerStates.On : BitLockerStates.Off)];
    }

    /// <summary>Ein erfundener Wiederherstellungsschlüssel in der echten Form: Jede Gruppe ist durch 11 teilbar.</summary>
    internal static RecoveryKeyDto RecoveryKey(string name)
    {
        var random = new Random(name.Sum(c => c * 31));
        return new(DemoData.Id("bitlocker:" + name).ToString("B").ToUpperInvariant(), string.Join('-', Enumerable.Range(0, 8).Select(_ => (random.Next(1000, 65535) * 11).ToString("000000"))));
    }

    /// <summary>Wer sich hier zuletzt angemeldet hat, in der Schreibweise des Geräts.</summary>
    internal static string UserOf(DemoMachine m) => m.Windows ? $@"{m.Authority}\{(m.IsServer ? "Administrator" : m.UserAccount)}" : m.IsServer ? "technik" : m.UserAccount.Replace(".", "");

    // ---- Software installieren ----
    private static readonly AppVersionDto[] Found = [.. Apps.Select(a => new AppVersionDto(string.Format(System.Globalization.CultureInfo.InvariantCulture, a.Name, a.Versions[0], a.Versions[0].Split('.')[^1]), a.Winget, a.Versions[0], null, "winget"))];

    private static readonly (string Id, bool Cask)[] Brew = [("firefox", true), ("google-chrome", true), ("powershell", true), ("power-manager", true), ("git", false), ("wget", false), ("powershell", false), ("powerlevel10k", false)];

    /// <summary>Die Suche kennt in der Demo nur die Programme, die es auf den Geräten gibt.</summary>
    internal static List<AppVersionDto> Search(string manager, string q)
        => manager == "winget" ? [.. Found.Where(a => (a.Name + a.Id).Contains(q, StringComparison.OrdinalIgnoreCase))]
            : manager is "brew" or "cask" ? [.. Brew.Where(b => b.Cask == (manager == "cask") && b.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(b => new AppVersionDto(b.Id, b.Id, "", null, manager))]
            : manager is "flatpak" or "snap" ? [.. DemoPackages.Store(manager, q)]
            : [.. Packages.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Select(p => new AppVersionDto(p.Name, p.Name, p.Version, null, manager, Description: p.Text))];

    internal static string[] Versions(string id) => Apps.FirstOrDefault(a => a.Winget == id) is { } app ? [.. app.Versions.Distinct()] : Packages.FirstOrDefault(p => p.Name == id) is { Name: not null } package ? [package.Version, package.Old] : [];

    /// <summary>Gehört dieses Programm der Liste zu einer Paketkennung?</summary>
    internal static bool IsApp(SoftwareDto s, string package) => s.Id == "HKLM64|" + package || s.Id == "dpkg|" + package || s.Id.StartsWith("app|", StringComparison.Ordinal) && s.Name.ToLowerInvariant().Replace(' ', '-') == package;

    /// <summary>Was ein eigenes Paket in der Programmliste hinterlässt.</summary>
    internal static SoftwareDto OwnApp(string name, string version, DateTimeOffset now) => new("HKLM64|" + name, name, version, Others.FirstOrDefault(o => o.Name == name).Publisher ?? DemoOwnPackages.Publisher, @"C:\Program Files\Beispiel", "exe", "machine", null, DateOnly.FromDateTime(now.DateTime), 88 * MB, true);

    internal static SoftwareDto NewApp(string package, string name, DateTimeOffset now) => Apps.FirstOrDefault(a => a.Winget == package) is { } app
        ? new("HKLM64|" + package, Found.First(f => f.Id == package).Name, app.Versions[0], app.Publisher, $@"C:\Program Files\{package.Split('.')[^1]}", "exe", "machine", null, DateOnly.FromDateTime(now.DateTime), app.Size * MB, true)
        : new((Packages.Any(p => p.Name == package) ? "dpkg|" : "HKLM64|") + package, name, Packages.FirstOrDefault(p => p.Name == package).Version ?? "1.0", null, null, Packages.Any(p => p.Name == package) ? "dpkg" : "exe", "machine", null, DateOnly.FromDateTime(now.DateTime), 40 * MB, true);

    internal static string SystemName(DemoMachine m) => Systems[m.Os].Name;

    public static InventoryDto Build(DemoMachine m, DateTimeOffset now)
    {
        if (m.Firewall) return DemoFirewall.Build(m, now);
        if (m.HomeAssistant) return DemoHomeAssistant.Build(m, now);
        var (name, display, releases) = Systems[m.Os];
        var release = releases[Math.Min(m.Behind, releases.Length - 1)];
        var updates = Updates(m, now);
        var user = UserOf(m);
        var snapshots = DemoAreas.For(m, now).ToDictionary(a => a.Key, a => JsonSerializer.Serialize(a.Value, JsonSerializerOptions.Web));
        foreach (var service in DemoServices.Of(m)) snapshots[ServerServices.Prefix + service] = DemoServices.State(m, service, now).ToJsonString();
        snapshots[AgentActions.Updates] = JsonSerializer.Serialize(updates, JsonSerializerOptions.Web);
        snapshots[AgentActions.Autostart] = DemoAreas.Autostart(m, now).Pack();
        if (DemoAreas.Firewall(m) is { } firewall) snapshots[AgentActions.Firewall] = firewall.Pack();
        DemoDirectory.Add(m, now, snapshots);
        return new(m.Name, m.Platform, name, release.Version, m.Mac ? "arm64" : "x64", m.Cpu, m.Cores, m.Ram * GB, AgentVersion, m.Windows ? "win-x64" : m.Mac ? "osx-arm64" : "linux-x64",
            new(m.Container ? null : m.Maker, m.Container ? null : m.Model, m.Container ? null : (m.Virtual ? "VM-" : "DEMO") + (40000 + m.Index * 73), m.Joined ? DemoData.DomainOf(m.Site) : "WORKGROUP", m.IsServer ? "Server" : "Workstation", user, now.AddDays(-(m.Behind == 2 ? 47 : m.IsServer ? 12 : 1 + m.Index % 4)).AddMinutes(-m.Index * 11),
                release.Build, display, "Europe/Berlin", m.Laptop, DemoDirectory.Folder(m, now),
                m.Container ? VirtualKinds.Lxc : m.Platform != "linux" ? null : m.Virtual ? VirtualKinds.Kvm : VirtualKinds.None),
            Drives(m), [new(m.Laptop ? "WLAN" : "Ethernet", m.MacAddress, [m.Ip], true)], Health(m, updates, now), Software(m, now), Services(m), Hardware(m), Users(m, now), Roles(m), snapshots, BitLocker(m), BitLockerIssue: m is { Windows: true, IsServer: true } ? new(BitLockerIssueDto.Feature) : null,
            // Ein Gerät, das vom bisherigen Agent in .NET kam und zurückgestellt werden kann.
            OldAgent: m.Name == "DO-DB-01" ? "0.85.0" : null);
    }
}
