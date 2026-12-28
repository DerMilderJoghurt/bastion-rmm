using Bastion.Sensors;
using Bastion.Server.Checks;

namespace Bastion.Server.Templates;

/// <summary>Mitgelieferte Vorlage für ein Check-Paket (ab 0.83.0). Was hier nicht steht, nimmt sie aus den Vorgaben des Sensors.</summary>
public sealed record PackageTemplate(string Key, string Name, string Hint, IReadOnlyList<PackageTemplate.Check> Checks)
{
    public sealed record Check(string Sensor, string? Name = null, Dictionary<string, string>? Settings = null, Dictionary<string, double>? Limits = null, int? Every = null);

    /// <summary>Quad9, antwortet auf Ping und gehört keinem Internetanbieter.</summary>
    private const string Outside = "9.9.9.9";
    private static Check Line => new("line", "Internetleitung", new() { ["address"] = Outside });

    public static readonly IReadOnlyList<PackageTemplate> List =
    [
        new("empty", "Leer", "Ohne Checks anfangen", []),
        new("mikrotik", "MikroTik-Router", "Zustand, Anschlüsse, Internet, VPN, Firmware und Sicherheit", [new("condition"), new("interface"), new("internet"), Line, new("consumers"), new("vpn"), new("firmware"), new("addresses"), new("security")]),
        new("opnsense", "OPNsense und andere Firewalls", "Zustand, Speicher, Anschlüsse, Internet, VPN, Zertifikat und Sicherheit", [new("condition"), new("storage"), new("interface"), new("internet"), Line, new("consumers"), new("vpn"), new("firmware"), new("certificate", "Zertifikat der Weboberfläche"), new("addresses"), new("security")]),
        new("watchguard", "WatchGuard Firebox", "Auslastung, VPN, FireCluster, Lizenz, Signaturen, Anschlüsse, Internet und Firmware", [new("watchguard"), new("interface"), Line, new("consumers"), new("firmware"), new("addresses")]),
        new("nas", "NAS (QNAP, Synology und andere)", "Zustand, Festplatten, RAID, freier Platz und Firmware", [new("condition"), new("storage"), new("interface"), new("firmware"), new("security")]),
        new("switch", "Switch", "Anschlüsse, Schleifen, PoE, Lüfter und Netzteile", [new("condition"), new("interface"), new("switch"), new("portdevices"), new("firmware"), new("security")]),
        new("ups", "USV", "Akku, Restlaufzeit, Last und Netzausfall", [new("ups")]),
        new("printer", "Drucker", "Toner, Papier und Störungen", [new("printer")]),
        new("wlan", "WLAN-Access-Point", "Zustand, Anzahl Geräte und Firmware", [new("condition"), new("wlan"), new("interface"), new("firmware")]),
        new("server", "Server", "Neustart, CPU, Arbeitsspeicher, freier Platz und Sicherheit", [new("condition"), new("storage"), new("security")]),
        new("bmc", "Fernwartungskarte (iLO, iDRAC, iRMC)", "Netzteile, Lüfter, Temperaturen, Laufwerke, RAID und Protokoll der Serverhardware", [new("hardware")]),
        new("workstation", "Arbeitsplätze", "Freier Platz, CPU und Arbeitsspeicher, ohne Meldung bei Neustart", [new("condition", Settings: new() { ["restart"] = "false" }), new("storage")]),
        new("web", "Webserver", "Antwortet die Webseite, und wie lange gilt ihr Zertifikat?", [new("service", "Webseite"), new("certificate")]),
    ];

    public CheckPackageState State(CheckService service, Func<string, string> say) => new(say(Name), "", Checks: [.. Checks.Select(c => service.Sensors.Find(c.Sensor) is { } s ? Of(c, s, say) : null).OfType<CheckService.Input>()]);

    private static CheckService.Input Of(Check c, SensorManifest s, Func<string, string> say)
    {
        var settings = s.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (key, value) in c.Settings ?? []) settings[key] = value;
        return new(null, s.Id, say(c.Name ?? s.Name), c.Every ?? s.IntervalSeconds, settings, c.Limits ?? s.Limits.Where(l => l.Default is not null).ToDictionary(l => l.Key, l => l.Default!.Value), s.Confirm);
    }
}
