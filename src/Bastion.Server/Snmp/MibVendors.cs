namespace Bastion.Server.Snmp;

/// <summary>Hersteller, zu erkennen an der Nummer hinter 1.3.6.1.4.1 (vergeben von der IANA).</summary>
/// <param name="Url">Offizielle Seite, auf der die MIBs stehen oder erklärt ist, wo das Gerät sie anbietet; null = keine bekannt.</param>
/// <param name="Hint">Wo man sie dort findet.</param>
public sealed record MibVendor(string Name, string? Url, string? Hint, params int[] Numbers);

/// <summary>Werte eines Geräts, die noch keinen Namen haben.</summary>
/// <param name="Name">null bei einem Hersteller, den Bastion nicht kennt.</param>
public sealed record MissingMibs(int Number, string? Name, string? Url, string? Hint, int Values);

/// <summary>
/// Wo es die MIBs der Hersteller gibt (ab 0.76.1). Die Dateien selbst sind meist urheberrechtlich geschützt und liegen Bastion deshalb nicht bei.
/// Nur offizielle Seiten eintragen und jede vorher ansehen. Ohne passende Seite bleibt die Adresse leer.
/// </summary>
public static class MibVendors
{
    public static readonly IReadOnlyList<MibVendor> All =
    [
        new("APC", "https://www.se.com/us/en/download/document/APC_POWERNETMIB_EN/", "Die Datei heißt PowerNet-MIB.", 318),
        new("Cisco", "https://github.com/cisco/cisco-mibs", "Alle MIBs in einem Archiv auf GitHub.", 9),
        new("Fortinet", "https://docs.fortinet.com/document/fortigate/6.2.0/cookbook/608160/mib-files", "Die Firewall bietet beide Dateien selbst an, unter System, SNMP.", 12356),
        new("HP", "https://developers.hp.com/node/24136", "Die Seite ist für Drucker von HP.", 11),
        new("HPE Aruba", "https://arubanetworking.hpe.com/techdocs/AOS-CX/10.16/HTML/snmp_mib/Content/Chp_MIB_sppt/loc-mib-fil-web.htm", "Zum Herunterladen brauchst du ein Konto bei Aruba.", 47196, 14823),
        new("LANCOM", "https://www.lancom-systems.com/docs/LCOS/Refmanual/EN/topics/lcms_webconfig_extras_getmib.html", "Das Gerät bietet seine Datei selbst an, in WEBconfig unter Extras.", 2356),
        new("MikroTik", "https://mikrotik.com/download/tools", "Die Datei heißt Mikrotik.mib.", 14988),
        new("NETGEAR", "https://kb.netgear.com/24352/MIBs-for-Smart-switches", "Für andere Modelle stehen sie auf der Supportseite des Modells.", 4526),
        new("QNAP", "https://docs.qnap.com/operating-system/qts/5.1.x/en-us/downloading-the-snmp-mib-AAB5A006.html", "Das NAS bietet die Datei selbst an, in den Einstellungen zu SNMP.", 24681, 55062),
        new("Synology", "https://kb.synology.com/en-uk/DG/Synology_DiskStation_MIB_Guide/2", "Der Leitfaden verlinkt alle Dateien.", 6574),
        new("TP-Link", "https://support.omadanetworks.com/download/mibs-files/", "Für Switches und Access Points von Omada.", 11863),
        new("Ubiquiti", "https://help.ui.com/hc/en-us/articles/33502980942615-SNMP-Monitoring-in-UniFi-Network", "Die Datei steht unter „MIB Files“.", 41112, 10002),
        new("Zyxel", "https://community.zyxel.com/en/discussion/31488/where-can-i-get-the-mib-files-for-snmp", "Sie stecken im ZIP der Firmware.", 890),

        // Keine passende Seite gefunden: Der Name hilft trotzdem beim Suchen.
        new("AVM", null, null, 872), new("Brother", null, null, 2435), new("Canon", null, null, 1602), new("Dell", null, null, 674), new("D-Link", null, null, 171), new("Eaton", null, null, 534),
        new("Epson", null, null, 1248), new("Extreme Networks", null, null, 1916), new("Juniper", null, null, 2636), new("Kyocera", null, null, 1347), new("Lexmark", null, null, 641), new("Microsoft", null, null, 311),
        new("Net-SNMP", null, null, 8072, 2021), new("Ricoh", null, null, 367), new("Ruckus", null, null, 25053), new("SonicWall", null, null, 8741), new("Sophos", null, null, 2604), new("Xerox", null, null, 253),
    ];

    private static readonly Dictionary<int, MibVendor> ByNumber = All.SelectMany(v => v.Numbers.Select(n => (n, v))).ToDictionary(x => x.n, x => x.v);

    public static MibVendor? Find(int number) => ByNumber.GetValueOrDefault(number);

    /// <summary>Für Dateien, die zu keinem Hersteller gehören, etwa IF-MIB.</summary>
    public const string General = "Allgemein";
    public const int MaxCategory = 60;

    /// <summary>Hersteller eines Moduls (ab 0.96.0): die Nummer, unter der die meisten seiner Symbole stehen, sonst sein Name.</summary>
    public static string Of(MibIndex index, string module)
    {
        if (index.Of(module).Select(n => NumberOf(n.Oid)).OfType<int>().GroupBy(n => n).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault() is { Key: var number })
            // Unbekannte Hersteller nennen sich in ihrer eigenen Datei oft selbst.
            return Find(number)?.Name ?? (index.ByOid.TryGetValue(Enterprises + number, out var own) ? own.Name : $"Hersteller {number}");
        // Fehlt die Datei darüber, hat das Modul noch keine Nummern. Dann verrät ihn der Anfang des Namens oder das Modul, das fehlt.
        var missing = index.Modules.GetValueOrDefault(module)?.Missing ?? [];
        return missing.Prepend(module).Select(ByName).FirstOrDefault(v => v is not null)?.Name ?? General;
    }

    private static MibVendor? ByName(string module)
    {
        var start = module.Split('-', '_')[0];
        return All.FirstOrDefault(v => v.Name.Replace(" ", "").Replace("-", "").Equals(start, StringComparison.OrdinalIgnoreCase));
    }

    private const string Enterprises = "1.3.6.1.4.1.";

    /// <summary>Nummer des Herstellers, zu dem eine OID gehört; null, wenn sie zu keinem gehört.</summary>
    public static int? NumberOf(string? oid)
    {
        oid = oid?.TrimStart('.');
        if (oid is null || !oid.StartsWith(Enterprises, StringComparison.Ordinal)) return null;
        var rest = oid.AsSpan(Enterprises.Length);
        var end = rest.IndexOf('.');
        return int.TryParse(end < 0 ? rest : rest[..end], System.Globalization.NumberStyles.None, null, out var number) ? number : null;
    }

    /// <summary>Hersteller mit den meisten Werten ohne Namen zuerst. Viele Geräte melden sich nur als Linux, deshalb zählen die Werte und nicht sysObjectID.</summary>
    public static IReadOnlyList<MissingMibs> Missing(IEnumerable<string> unnamed)
        => [.. unnamed.Select(NumberOf).OfType<int>().GroupBy(n => ByNumber.TryGetValue(n, out var v) ? v.Numbers[0] : n)
            .Select(g => Find(g.Key) is { } v ? new MissingMibs(g.Key, v.Name, v.Url, v.Hint, g.Count()) : new MissingMibs(g.Key, null, null, null, g.Count()))
            .OrderByDescending(m => m.Values).ThenBy(m => m.Number).Take(3)];
}
