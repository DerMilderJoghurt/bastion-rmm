namespace Bastion.Server.NetworkDevices;

/// <summary>Gerätetypen für Netzwerkgeräte. Dieselbe Liste steht im Dialog und im Filterfeld „Netzwerkgerät-Kategorie“ der Zuweisungen.</summary>
public static class NetworkDeviceKinds
{
    /// <summary>Klasse in der Geräteliste und in Zuweisungen.</summary>
    public const string Class = "Netzwerkgerät";
    /// <summary>Kennung statt des Betriebssystems, wo eine Plattform gebraucht wird.</summary>
    public const string Platform = "network";
    public const string Other = "other";

    public sealed record Kind(string Key, string Label, string Icon);

    public static readonly IReadOnlyList<Kind> All =
    [
        new("workstation", "Workstation", "M3 4h18v12H3zM8 20h8M12 16v4"),
        new("notebook", "Notebook", "M5 5h14v10H5zM2 19h20"),
        new("server", "Server", "M4 4h16v7H4zM4 13h16v7H4zM8 7.5h.01M8 16.5h.01"),
        new("hypervisor", "Virtualisierungs-Host", "M4 14h16v6H4zM8 17h.01M4 4h6v6H4zM14 4h6v6h-6z"),
        new("bmc", "Fernwartungskarte", "M3 6h18v10H3zM6 16v3M10 16v3M14 16v3M7 9h5v4H7zM16 10h2"),
        new("nas", "NAS", "M5 3h14v18H5zM9 7h6M9 11h6M9 17h.01M13 17h2"),
        new("router", "Router", "M3 13h18v7H3zM7 16.5h.01M11 16.5h.01M17 13V8M14.2 7.2a4 4 0 0 1 5.6 0M12 4.5a7 7 0 0 1 10 0"),
        new("modem", "Modem", "M4 9h16v8H4zM7 13h.01M10 13h.01M13 13h.01M17 9V4M7 17v3M17 17v3"),
        new("firewall", "Firewall", "M3 5h18v14H3zM3 10h18M3 14.5h18M9 5v5M15 10v4.5M9 14.5V19"),
        new("switch", "Switch", "M2 8h20v8H2zM6 12h.01M10 12h.01M14 12h.01M18 12h.01"),
        new("accesspoint", "WLAN-Access-Point", "M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01"),
        new("printer", "Drucker", "M7 9V3h10v6M7 17H4V9h16v8h-3M7 14h10v7H7z"),
        new("scanner", "Scanner", "M4 13h16v6H4zM5 13L18 5M7 16h.01"),
        new("ups", "USV", "M6 3h12v18H6zM12.5 7L10 12h4l-2.5 5"),
        new("pdu", "Steckdosenleiste (PDU)", "M2 8h20v8H2zM6 12h.01M8 12h.01M13 12h.01M15 12h.01M19 11v2"),
        new("phone", "IP-Telefon", "M6 3h4l2 5-3 2a11 11 0 0 0 5 5l2-3 5 2v4a2 2 0 0 1-2 2A16 16 0 0 1 4 5a2 2 0 0 1 2-2z"),
        new("pbx", "Telefonanlage", "M4 3h9v18H4zM7 7h3M7 11h.01M10 11h.01M7 14h.01M10 14h.01M7 17h.01M10 17h.01M17 5h3v14h-3z"),
        new("camera", "IP-Kamera", "M3 7h12v10H3zM15 11l6-3v8l-6-3z"),
        new("nvr", "Videorekorder (NVR)", "M3 8h18v9H3zM6 12.5h6M17 14a1.5 1.5 0 1 0 0-3 1.5 1.5 0 0 0 0 3zM6 17v2M18 17v2"),
        new("display", "TV/Display", "M2 5h20v12H2zM8 21h8M10 9l4 2-4 2z"),
        new("smarthome", "Smart Home", "M4 11l8-7 8 7v9H4zM9.5 14a3.5 3.5 0 0 1 5 0M12 17h.01"),
        new("sensor", "IoT-Sensor", "M12 14a2 2 0 1 0 0-4 2 2 0 0 0 0 4zM7.8 16.2a6 6 0 0 1 0-8.4M16.2 7.8a6 6 0 0 1 0 8.4M4.9 19.1a10 10 0 0 1 0-14.2M19.1 4.9a10 10 0 0 1 0 14.2"),
        new("access", "Zeiterfassung/Zutritt", "M5 3h14v18H5zM8 6h8v4H8zM12 18a2 2 0 1 0 0-4 2 2 0 0 0 0 4z"),
        new("pos", "Kassenterminal", "M7 2h10v20H7zM9.5 5h5v4h-5zM10 13h.01M14 13h.01M10 16h.01M14 16h.01M10 19h4"),
        new(Other, "Sonstiges", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4"),
    ];

    public static Kind Find(string? key) => All.FirstOrDefault(k => k.Key == key) ?? All[^1];

    /// <summary>Vorschlag aus dem Netzwerkscan (NetworkScans.Kind).</summary>
    public static string FromScan(string? kind) => kind switch
    {
        "NAS" => "nas", "Drucker" => "printer", "Kamera" => "camera", "Router" => "router", "Proxmox" => "hypervisor", "Domänencontroller" => "server", "Windows" or "Apple-Gerät" => "workstation", _ => Other,
    };
}
