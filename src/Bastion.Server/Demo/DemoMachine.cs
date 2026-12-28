namespace Bastion.Server.Demo;

/// <summary>Ein erfundenes Gerät. Alles Weitere leitet <see cref="DemoInventory"/> daraus ab, immer gleich.</summary>
/// <param name="Os">w11, w11old (24H2), w10, s2025, s2022, s2019, ubuntu, debian, pve, pbs, opnsense, haos oder mac.</param>
/// <param name="Role">Was das Gerät besonders macht: dc, hyperv, files, sql, iis, exchange, terminal, print, wsus, ca, cluster, veeam, docker, proxmox, pbs, database, pos.</param>
/// <param name="Behind">0 = alles aktuell, 1 = ein paar Updates offen, 2 = lange nicht gepflegt.</param>
internal sealed record DemoMachine(int Index, string Name, int Site, string Os, string Maker, string Model, string Cpu, int Cores, int Ram, int Disk, double Used, string[] Role, int Behind, bool Laptop, string[] Tags,
    string? Notes = null, int OfflineHours = 0)
{
    public Guid Id { get; } = DemoData.Id(Name);
    public bool Online => OfflineHours == 0;
    public bool Windows => Os[0] is 'w' or 's';
    public bool Mac => Os == "mac";
    /// <summary>Die OPNsense mit dem kleinen Agent, siehe <see cref="DemoFirewall"/>.</summary>
    public bool Firewall => Os == "opnsense";
    /// <summary>Home Assistant OS mit der App „Bastion Agent“, siehe <see cref="DemoHomeAssistant"/>.</summary>
    public bool HomeAssistant => Os == "haos";
    /// <summary>Läuft mit dem kleinen Agent.</summary>
    public bool Small => Firewall || HomeAssistant;
    public string Platform => Windows ? "windows" : Mac ? "macos" : Firewall ? "freebsd" : "linux";
    public bool IsServer => Os is not ("w11" or "w11old" or "w10" or "mac");
    public bool Virtual => Maker is "Microsoft Corporation" or "QEMU";
    /// <summary>LXC-Container auf DO-PVE-01.</summary>
    public bool Container => Name == "DO-DB-01";
    public bool Has(string role) => Role.Contains(role);
    /// <summary>Wer an diesem Gerät arbeitet, bei Servern niemand.</summary>
    public (string First, string Last) User => Person(Index);
    public string UserAccount => Account(User.First, User.Last);
    public bool Joined => DemoData.DomainOf(Site) is "metallbau.example" or "kanzlei.example" or "logistik.example" && Windows;
    /// <summary>Kurzname der Domäne, ohne Domäne der Gerätename.</summary>
    public string Authority => Joined ? DemoData.DomainOf(Site).Split('.')[0].ToUpperInvariant() : Name;
    public string Ip => Firewall ? Gateway : $"10.{20 + Site}.10.{(IsServer ? 10 : 100) + Index % 60}";
    public string Gateway => $"10.{20 + Site}.10.1";
    public string MacAddress => $"02:00:5E:{Site:X2}:00:{Index + 16:X2}";

    private static readonly string[] First = ["Anna", "Ben", "Clara", "David", "Emma", "Finn", "Greta", "Henry", "Ida", "Jakob", "Karla", "Leon", "Mia", "Noah", "Olga", "Paul", "Rosa", "Samuel", "Thea", "Viktor"];
    private static readonly string[] Last = ["Muster", "Beispiel", "Probe", "Testmann", "Platzhalter", "Vorlage", "Entwurf"];
    public static (string First, string Last) Person(int n) => (First[n % First.Length], Last[(n * 3 + n / First.Length) % Last.Length]);
    public static string Account(string first, string last) => $"{first}.{last}".ToLowerInvariant();

    private static IReadOnlyList<DemoMachine>? _all;
    public static IReadOnlyList<DemoMachine> All()
    {
        if (_all is not null) return _all;
        var list = new List<DemoMachine>();
        void Server(string name, int site, string os, string roles, int ram, int disk, double used, int behind = 0, string tags = "", string? notes = null, bool vm = false, int offline = 0)
            => list.Add(new(list.Count, name, site, os, vm ? os is "ubuntu" or "debian" || site == 5 ? "QEMU" : "Microsoft Corporation" : "Beispiel Systems", vm ? os is "ubuntu" or "debian" || site == 5 ? "Standard PC (Q35 + ICH9, 2009)" : "Virtual Machine" : "RackServer R540",
                "Intel(R) Xeon(R) Silver 4314 CPU @ 2.40GHz", vm ? 4 : 32, ram, disk, used, Split(roles), behind, false, Split(tags), notes, offline));
        void Desk(string name, int site, string os, int kind, double used, int behind = 0, string roles = "", string tags = "", string? notes = null, int offline = 0)
        {
            var (model, cpu, cores, ram, disk, laptop) = kind switch
            {
                0 => ("ProDesk 400 G9", "Intel(R) Core(TM) i5-13500", 20, 16, 512, false), 1 => ("ThinBook 14 G7", "Intel(R) Core(TM) Ultra 5 125U", 14, 16, 512, true),
                2 => ("Workstation Z2 G9", "Intel(R) Core(TM) i7-13700", 24, 64, 2048, false), 3 => ("OfficeDesk 3040", "Intel(R) Core(TM) i5-6500 CPU @ 3.20GHz", 4, 8, 256, false),
                4 => ("ThinBook 16 Pro", "AMD Ryzen 7 PRO 8840U", 16, 32, 1024, true), 5 => ("MacBook Pro (14 Zoll, 2024)", "Apple M4 Pro", 12, 24, 1024, true), _ => ("Mac mini (2024)", "Apple M4", 10, 16, 512, false),
            };
            list.Add(new(list.Count, name, site, os, os == "mac" ? "Apple" : "Beispiel Computer", model, cpu, cores, ram, disk, used, Split(roles), behind, laptop, Split(tags), notes, offline));
        }
        Server("HAN-DC-01", 0, "s2022", "dc", 8, 120, .41, behind: 1, vm: true);
        Server("HAN-SRV-01", 0, "s2022", "hyperv cluster replica files print sql", 256, 4000, .72, 1, "Kritisch", "Zweites Netzteil wird überwacht. Vor jedem Neustart die Fertigungsleitung anrufen.");
        Server("HAN-BACKUP", 0, "s2019", "veeam hyperv replica", 64, 16000, .86, 1);
        Desk("HAN-PC-01", 0, "w11", 0, .38);
        Desk("HAN-PC-02", 0, "w11", 0, .55, 1);
        Desk("HAN-PC-03", 0, "w11", 2, .47);
        Desk("HAN-PC-04", 0, "w11old", 0, .61, 1);
        Desk("HAN-PC-HALLE", 0, "w10", 3, .93, 2, tags: "Austausch geplant", notes: "Steuert die Lasermaschine, läuft nur mit Windows 10.");
        Desk("HAN-NB-01", 0, "w11", 1, .44, tags: "Außendienst");
        Desk("BS-PC-01", 1, "w11", 0, .33);
        Desk("BS-PC-02", 1, "w11old", 3, .78, 1, offline: 14);
        Server("HH-DC-01", 2, "s2025", "dc files", 16, 500, .36, vm: true);
        Desk("HH-NB-01", 2, "w11", 4, .29);
        Desk("HH-NB-02", 2, "w11", 4, .52, 1);
        Desk("HH-NB-03", 2, "w11", 1, .67, offline: 3);
        Desk("HH-PC-EMPFANG", 2, "w11", 0, .41);
        Desk("HH-MAC-01", 2, "mac", 5, .58);
        Server("HL-SRV-01", 3, "s2019", "files iis sql", 32, 1000, .91, 1, "Kritisch", "Hotelsoftware. Backup prüft der Hersteller jeden Montag.");
        Desk("HL-PC-EMPFANG", 3, "w11", 0, .35, 1);
        Desk("HL-PC-BÜRO", 3, "w11", 0, .49);
        Desk("HL-KASSE-01", 3, "w10", 3, .64, 2, "pos", "Kasse");
        Server("HB-SRV-01", 4, "s2022", "files print wsus", 32, 2000, .54);
        Desk("HB-PC-01", 4, "w11", 0, .31);
        Desk("HB-PC-02", 4, "w11", 0, .42, 1);
        Desk("HB-PC-LABOR", 4, "w11old", 3, .73, 1);
        Server("DO-PVE-01", 5, "pve", "proxmox", 256, 7600, .48, tags: "Kritisch");
        Server("DO-DC-01", 5, "s2025", "dc ca", 8, 120, .38, behind: 1, vm: true);
        Server("DO-TS-01", 5, "s2022", "terminal", 64, 500, .69, vm: true);
        Server("DO-EX-01", 5, "s2019", "exchange iis", 64, 2000, .74, 1, vm: true);
        Server("DO-WEB-01", 5, "ubuntu", "docker", 16, 200, .57, 1, vm: true);
        Server("DO-DB-01", 5, "ubuntu", "database", 32, 800, .63, vm: true);
        Desk("DO-PC-01", 5, "w11", 0, .27);
        Desk("DO-PC-02", 5, "w11", 0, .45);
        Desk("DO-PC-03", 5, "w11", 2, .51, 1);
        Desk("DO-NB-01", 5, "w11", 1, .39, tags: "Außendienst");
        Desk("DO-NB-02", 5, "w11", 4, .62, 2, tags: "Außendienst", offline: 26 * 24);
        Desk("KS-PC-01", 6, "w11", 0, .34);
        Desk("KS-PC-02", 6, "w11", 0, .47);
        Desk("M-PC-01", 7, "w11", 0, .36);
        Desk("M-NB-01", 7, "w11", 1, .59, 1, tags: "Außendienst", offline: 40);
        Desk("KI-PC-BÜRO", 8, "w11", 0, .43);
        Desk("KI-KASSE-01", 8, "w10", 3, .71, 2, "pos", "Kasse");
        Desk("B-MAC-01", 9, "mac", 5, .66);
        Desk("B-MAC-02", 9, "mac", 6, .37);
        Server("B-SRV-01", 9, "debian", "docker files", 32, 4000, .44);
        // Drei Server, die nicht online sind: heruntergefahren, in Wartung und ohne Ankündigung weg.
        Server("DO-ARCHIV-01", 5, "s2019", "files", 16, 4000, .66, vm: true, offline: 30);
        Server("BS-SRV-01", 1, "s2022", "files print", 32, 2000, .48, offline: 2);
        Server("KS-SRV-01", 6, "s2022", "files", 32, 2000, .59, offline: 3);
        list.Add(new(list.Count, "DO-FW-01", 5, "opnsense", "Beispiel Systems", "Firewall Appliance N100", "Intel(R) N100", 4, 8, 128, .14, [], 1, false, ["Kritisch"], "Glasfaser an Anschluss 1, Mobilfunk als Ersatz an Anschluss 3."));
        list.Add(new(list.Count, "HL-HA-01", 3, "haos", "Nabu Casa", "Home Assistant Green", "Cortex-A55", 4, 4, 32, .41, [], 1, false, [], "Steuert Licht und Heizung im Hotel."));
        // Kam mit 0.102.0 dazu und steht deshalb hinten: An der Nummer eines Geräts hängen seine Daten.
        Server("DO-PBS-01", 5, "pbs", "pbs", 64, 24000, .71);
        return _all = list;
    }

    private static string[] Split(string text) => text switch { "" => [], "Austausch geplant" => [text], _ => text.Split(' ') };
}
