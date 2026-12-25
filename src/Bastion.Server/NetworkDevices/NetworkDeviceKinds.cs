namespace Bastion.Server.NetworkDevices;

/// <summary>
/// Gerätekategorien mit Symbol und Farbe. Die 25 mitgelieferten und die eigenen (ab 0.70.2, <see cref="DeviceCategories"/>) stehen im Dialog, in Listen
/// und im Filterfeld der Zuweisungen. Gespeichert wird überall die Kennung, der Name lässt sich ändern.
/// </summary>
public static class NetworkDeviceKinds
{
    /// <summary>Klasse in der Geräteliste und in Zuweisungen: Geräte ohne Agent.</summary>
    public const string Class = "Netzwerkgerät";
    /// <summary>Klasse von OPNsense, NAS und Routern mit Agent (ab 0.82.2).</summary>
    public const string AgentClass = "Netzwerkgerät mit Agent";
    /// <summary>Kennung statt des Betriebssystems, wo eine Plattform gebraucht wird.</summary>
    public const string Platform = "network";
    public const string Other = "other";

    /// <param name="Symbol">Schlüssel aus <see cref="Symbols"/>.</param>
    /// <param name="Color">Schlüssel aus <see cref="Colors"/>, zugleich die CSS-Klasse „kc-…“.</param>
    /// <param name="Active">false: fehlt nur in Auswahllisten. Geräte, die sie haben, behalten sie.</param>
    public sealed record Kind(string Key, string Label, string Symbol, string Color, bool Active = true)
    {
        public string Icon => Path(Symbol);
        public bool Own => !BuiltIn.Any(b => b.Key == Key);
        public DeviceIcon View => new(Label, Icon, Color);
    }

    public sealed record IconSymbol(string Key, string Path);

    /// <summary>Feste Liste statt freiem SVG: Was hier steht, landet ungeprüft in der Seite.</summary>
    public static readonly IReadOnlyList<IconSymbol> Symbols =
    [
        new("workstation", "M3 4h18v12H3zM8 20h8M12 16v4"),
        new("notebook", "M5 5h14v10H5zM2 19h20"),
        new("server", "M4 4h16v7H4zM4 13h16v7H4zM8 7.5h.01M8 16.5h.01"),
        new("hypervisor", "M4 14h16v6H4zM8 17h.01M4 4h6v6H4zM14 4h6v6h-6z"),
        new("bmc", "M3 6h18v10H3zM6 16v3M10 16v3M14 16v3M7 9h5v4H7zM16 10h2"),
        new("nas", "M5 3h14v18H5zM9 7h6M9 11h6M9 17h.01M13 17h2"),
        new("router", "M3 13h18v7H3zM7 16.5h.01M11 16.5h.01M17 13V8M14.2 7.2a4 4 0 0 1 5.6 0M12 4.5a7 7 0 0 1 10 0"),
        new("modem", "M4 9h16v8H4zM7 13h.01M10 13h.01M13 13h.01M17 9V4M7 17v3M17 17v3"),
        new("firewall", "M3 5h18v14H3zM3 10h18M3 14.5h18M9 5v5M15 10v4.5M9 14.5V19"),
        new("switch", "M2 8h20v8H2zM6 12h.01M10 12h.01M14 12h.01M18 12h.01"),
        new("accesspoint", "M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01"),
        new("printer", "M7 9V3h10v6M7 17H4V9h16v8h-3M7 14h10v7H7z"),
        new("scanner", "M4 13h16v6H4zM5 13L18 5M7 16h.01"),
        new("ups", "M6 3h12v18H6zM12.5 7L10 12h4l-2.5 5"),
        new("pdu", "M2 8h20v8H2zM6 12h.01M8 12h.01M13 12h.01M15 12h.01M19 11v2"),
        new("phone", "M6 3h4l2 5-3 2a11 11 0 0 0 5 5l2-3 5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 4 5a2 2 0 0 1 2-2z"),
        new("pbx", "M4 3h9v18H4zM7 7h3M7 11h.01M10 11h.01M7 14h.01M10 14h.01M7 17h.01M10 17h.01M17 5h3v14h-3z"),
        new("camera", "M3 7h12v10H3zM15 11l6-3v8l-6-3z"),
        new("nvr", "M3 8h18v9H3zM6 12.5h6M17 14a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zM6 17v2M18 17v2"),
        new("display", "M2 5h20v12H2zM8 21h8M10 9l4 2-4 2z"),
        new("smarthome", "M4 11l8-7 8 7v9H4zM9.5 14a3.5 3.5 0 0 1 5 0M12 17h.01"),
        new("sensor", "M12 14a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM7.8 16.2a6 6 0 0 1 0-8.4M16.2 7.8a6 6 0 0 1 0 8.4M4.9 19.1a10 10 0 0 1 0-14.2M19.1 4.9a10 10 0 0 1 0 14.2"),
        new("access", "M5 3h14v18H5zM8 6h8v4H8zM12 18a2 2 0 1 0 0-4 2 2 0 0 0 0 4z"),
        new("pos", "M7 2h10v20H7zM9.5 5h5v4h-5zM10 13h.01M14 13h.01M10 16h.01M14 16h.01M10 19h4"),
        new("other", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4"),
        new("cloud", "M7 18a4.5 4.5 0 0 1-.5-9A6 6 0 0 1 18 10.5a3.8 3.8 0 0 1-.5 7.5z"),
        new("globe", "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM3 12h18M12 3a14 14 0 0 1 0 18M12 3a14 14 0 0 0 0 18"),
        new("bolt", "M13 2L4 14h7l-1 8 9-12h-7z"),
        new("car", "M5 11l2-5h10l2 5v6H5zM5 17v2M19 17v2M8 14h.01M16 14h.01"),
        new("game", "M4 8h16v9H4zM8 11v3M6.5 12.5h3M15 11.5h.01M17 13.5h.01"),
        new("mobile", "M7 3h10v18H7zM11 18h2"),
        new("factory", "M4 20V9l5 3V9l5 3V5h6v15z"),
        new("antenna", "M12 9v12M8 21h8M12 9a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zM8.2 11.3a5.4 5.4 0 0 1 0-7.6M15.8 3.7a5.4 5.4 0 0 1 0 7.6M5.4 14a9.2 9.2 0 0 1 0-13M18.6 1a9.2 9.2 0 0 1 0 13"),
        new("coffee", "M5 8h11v8a3 3 0 0 1-3 3H8a3 3 0 0 1-3-3zM16 10h2a2 2 0 0 1 0 4h-2"),
        new("robot", "M7 9h10v9H7zM12 5v4M9.5 13h.01M14.5 13h.01M4 12v3M20 12v3"),
        new("charger", "M7 3h8v18H7zM10 7h2M15 12h3v5a1.5 1.5 0 0 0 3 0V9l-2-2"),
    ];

    public static readonly IReadOnlyList<(string Key, string Label)> Colors =
        [("blau", "Blau"), ("violett", "Violett"), ("hellblau", "Hellblau"), ("petrol", "Petrol"), ("gruen", "Grün"), ("rot", "Rot"), ("orange", "Orange"), ("gelb", "Gelb"), ("pink", "Pink"), ("magenta", "Magenta"), ("cyan", "Cyan"), ("limette", "Limette"), ("grau", "Grau")];

    public static readonly IReadOnlyList<Kind> BuiltIn =
    [
        new("workstation", "Workstation", "workstation", "blau"),
        new("notebook", "Notebook", "notebook", "blau"),
        new("server", "Server", "server", "violett"),
        new("hypervisor", "Virtualisierungs-Host", "hypervisor", "violett"),
        new("bmc", "Fernwartungskarte", "bmc", "violett"),
        new("nas", "NAS", "nas", "magenta"),
        new("router", "Router", "router", "hellblau"),
        new("modem", "Modem", "modem", "hellblau"),
        new("firewall", "Firewall", "firewall", "rot"),
        new("switch", "Switch", "switch", "hellblau"),
        new("accesspoint", "WLAN-Access-Point", "accesspoint", "cyan"),
        new("printer", "Drucker", "printer", "petrol"),
        new("scanner", "Scanner", "scanner", "petrol"),
        new("ups", "USV", "ups", "orange"),
        new("pdu", "Steckdosenleiste (PDU)", "pdu", "orange"),
        new("phone", "IP-Telefon", "phone", "gruen"),
        new("pbx", "Telefonanlage", "pbx", "gruen"),
        new("camera", "IP-Kamera", "camera", "pink"),
        new("nvr", "Videorekorder (NVR)", "nvr", "pink"),
        new("display", "TV/Display", "display", "gelb"),
        new("smarthome", "Smart Home", "smarthome", "limette"),
        new("sensor", "IoT-Sensor", "sensor", "limette"),
        new("access", "Zeiterfassung/Zutritt", "access", "gelb"),
        new("pos", "Kassenterminal", "pos", "gelb"),
        new(Other, "Sonstiges", "other", "grau"),
    ];

    private static volatile IReadOnlyList<Kind> _all = BuiltIn;
    /// <summary>In der Reihenfolge aus den Einstellungen.</summary>
    public static IReadOnlyList<Kind> All => _all;
    internal static void Use(IReadOnlyList<Kind> all) => _all = all;

    public static string Path(string symbol) => (Symbols.FirstOrDefault(s => s.Key == symbol) ?? Symbols[BuiltIn.Count - 1]).Path;

    public static Kind Find(string? key) => All.FirstOrDefault(k => k.Key == key) ?? All.FirstOrDefault(k => k.Key == Other) ?? BuiltIn[^1];

    /// <summary>Was ein Auswahlfeld anbietet: die aktiven, dazu die Kategorie, die das Gerät schon hat.</summary>
    public static IEnumerable<Kind> Choices(string? current = null) => All.Where(k => k.Active || k.Key == current);

    /// <summary>Kategorie eines Geräts mit Agent (ab 0.70.2). Die Geräteklasse in Listen und Zuweisungen bleibt davon unberührt.</summary>
    public static Kind ForAgent(string? type, bool? laptop) => Find(type == "Server" ? "server" : laptop == true ? "notebook" : "workstation");
    public static Kind ForAgent(Data.AgentEntity a) => ForAgent(a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.IsLaptop);
    /// <summary>Netzwerkgeräte mit Agent (ab 0.82.1) sind NAS, Firewall oder Router. Von Hand so eingestufte bleiben beim Oberbegriff.</summary>
    public static Kind ForAgent(string? platform, string? detected, string? chosen, bool? laptop)
        => Data.AgentEntity.TypeOf(platform, detected, chosen) is var type && type != AgentClass ? ForAgent(type, laptop)
            : detected switch { Agents.DeviceTypes.Nas => Find("nas"), Agents.DeviceTypes.Firewall => Find("firewall"), Agents.DeviceTypes.Router => Find("router"), _ => AnyNetwork };
    private static readonly Kind AnyNetwork = new(Other, AgentClass, Other, "hellblau");

    /// <summary>Bis 0.70.1 stand in den Regeln der Zuweisungen der Name statt der Kennung.</summary>
    public static string? KeyOf(string? value) => All.Any(k => k.Key == value) ? value : BuiltIn.FirstOrDefault(k => string.Equals(k.Label, value, StringComparison.OrdinalIgnoreCase))?.Key ?? value;

    /// <summary>Vorschlag aus dem Netzwerkscan (NetworkScans.Kind). Abgeschaltete schlägt er nicht vor.</summary>
    public static string FromScan(string? kind)
    {
        var key = kind switch
        {
            "NAS" => "nas", "Drucker" => "printer", "Kamera" => "camera", "Router" => "router", "Proxmox" => "hypervisor", "Domänencontroller" => "server", "Windows" or "Apple-Gerät" => "workstation", _ => Other,
        };
        return Find(key).Active ? key : Other;
    }
}

/// <summary>Symbol und Farbe eines Geräts für Listen im Browser (window.bastionKind in nav.js).</summary>
public sealed record DeviceIcon(string Label, string Icon, string Color);
