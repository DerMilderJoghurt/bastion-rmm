using System.Text.RegularExpressions;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Etwas, das der Router auf Knopfdruck tut, ohne dass sich Einstellungen ändern.</summary>
/// <param name="Area">Gehört zu einem Eintrag dieses Bereichs, null = der ganze Router.</param>
/// <param name="Confirm">Rückfrage, null = keine nötig.</param>
/// <param name="Shows">Die Antwort des Routers wird gezeigt.</param>
/// <param name="Power">Braucht das Recht für Befehle.</param>
/// <param name="After">Diesen Bereich danach neu lesen.</param>
/// <param name="For">Bei welchen Einträgen sie Sinn ergibt.</param>
public sealed record RosAction(string Key, string Label, string What, Func<RosActions.Input, RosCommand?> Command, string? Area = null, string? Confirm = null, bool Shows = false, bool Power = false, string? After = null, IReadOnlyList<RosField>? Fields = null, Func<IReadOnlyDictionary<string, string>, bool>? For = null);

/// <summary>Aktionen für MikroTik (ab 0.83.0).</summary>
public static partial class RosActions
{
    /// <param name="Row">Der Eintrag, zu dem die Aktion gehört, so wie ihn Bastion zuletzt gelesen hat.</param>
    public sealed record Input(IReadOnlyDictionary<string, string> Row, IReadOnlyDictionary<string, string> Values, int Major)
    {
        public string Id => Row.Get(".id") ?? "";
        public string Value(string key) => Values.GetValueOrDefault(key)?.Trim() ?? "";
    }

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z.:-]{0,253}$")] private static partial Regex HostPattern();
    [GeneratedRegex("^([0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}$")] private static partial Regex MacPattern();

    private static RosCommand? Host(Input i, Func<string, string> of, int seconds = 40) => HostPattern().IsMatch(i.Value("address")) ? new(of(Ros.Quote(i.Value("address"))), seconds) : null;
    private static readonly RosField Target = new("address", "Adresse oder Name", Required: true);
    private static readonly RosField Port = new("interface", "Schnittstelle", "select", "@interfaces.name", Required: true);

    public static readonly RosCommand Look = new("/system package update check-for-updates once; :delay 3s; :put [/system package update get status]", 40), Install = new("/system package update install", 50, true), Firmware = new("/system routerboard upgrade; :delay 2s; /system reboot", 40, true);

    public static readonly IReadOnlyList<RosAction> All =
    [
        new("reboot", "Neu starten", "Neustart", _ => new("/system reboot", 15, true), Confirm: "Der Router startet neu. Alles dahinter ist so lange ohne Netz, meist ein bis zwei Minuten."),
        new("check-update", "Nach Updates suchen", "Nach Updates gesucht", _ => Look, After: "update"),
        new("update", "RouterOS aktualisieren", "RouterOS aktualisiert", _ => Install, Confirm: "Der Router lädt die neue Version und startet neu. Alles dahinter ist so lange ohne Netz, meist zwei bis fünf Minuten."),
        new("firmware", "Firmware aktualisieren", "Firmware (RouterBOOT) aktualisiert", _ => Firmware, Confirm: "Die Firmware des Geräts kommt auf den Stand des installierten RouterOS. Dafür startet der Router neu."),
        new("flush-dns", "DNS-Zwischenspeicher leeren", "DNS-Zwischenspeicher geleert", _ => new("/ip dns cache flush")),
        new("ping", "Ping", "Ping ausgeführt", i => Host(i, a => $"/ping {a} count=5"), Shows: true, Fields: [Target]),
        new("traceroute", "Traceroute", "Traceroute ausgeführt", i => Host(i, a => $"/tool traceroute {a} count=1", 55), Shows: true, Fields: [Target]),
        new("resolve", "DNS-Abfrage", "Namen aufgelöst", i => Host(i, a => $":put [:resolve {a}]"), Shows: true, Fields: [Target]),
        new("torch", "Verkehr ansehen (Torch)", "Verkehr angesehen", i => i.Value("interface") is { Length: > 0 } name ? new($"/tool torch interface={Ros.Quote(name)} duration=5s src-address=0.0.0.0/0 dst-address=0.0.0.0/0 port=any", 20) : null, Shows: true, Fields: [Port]),
        new("wake", "Wecken", "Gerät geweckt", i => i.Row.Get("mac-address") is { } mac && MacPattern().IsMatch(mac) ? new($":do {{/tool wol mac={mac} interface=[/ip dhcp-server get [find name=[/ip dhcp-server lease get {i.Id} server]] interface]}} on-error={{:foreach i in=[/interface bridge find] do={{/tool wol mac={mac} interface=[/interface bridge get $i name]}}}}") : null, "leases"),
        new("static", "Adresse fest vergeben", "Adresse fest vergeben", i => new($"/ip dhcp-server lease make-static {i.Id}"), "leases", After: "leases", For: r => r.On("dynamic")),
        new("renew", "Adresse neu holen", "DHCP-Adresse neu geholt", i => new($"/ip dhcp-client renew {i.Id}", 20, true), "dhcp-clients", Confirm: "Die Verbindung über diese Schnittstelle kann dabei kurz abreißen.", After: "dhcp-clients"),
        new("poe", "PoE aus- und einschalten", "PoE kurz ausgeschaltet", i => i.Row.Get("name") is { } name ? new($"/interface ethernet poe power-cycle [find name={Ros.Quote(name)}] duration=5s", 20, true) : null, "ethernet", Confirm: "Das Gerät an diesem Anschluss verliert für 5 Sekunden den Strom und startet neu.", For: r => r.Get("poe-out") is not (null or "off")),
        new("blink", "Leuchte blinken lassen", "Anschluss blinken lassen", i => new($":local j [:execute \"/interface ethernet blink {i.Id}\"]; :delay 15s; :do {{/system script job remove $j}} on-error={{}}", 25), "ethernet"),
        new("run", "Ausführen", "Skript ausgeführt", i => new($"/system script run {i.Id}", 55, Lines: true), "scripts", Confirm: "Das Skript läuft sofort am Router.", Shows: true, Power: true, After: "scripts"),
        new("wifi-scan", "Funknetze in der Nähe", "Funknetze gesucht", i => new($"/interface wifi scan {i.Id} duration=8s", 25, true), "wifi", Confirm: "Während der Suche sind die Geräte an diesem WLAN für etwa 8 Sekunden getrennt.", Shows: true),
        new("wireless-scan", "Funknetze in der Nähe", "Funknetze gesucht", i => new($"/interface wireless scan {i.Id} duration=8s", 25, true), "wireless", Confirm: "Während der Suche sind die Geräte an diesem WLAN für etwa 8 Sekunden getrennt.", Shows: true),
    ];

    public static RosAction? Find(string? key) => All.FirstOrDefault(a => a.Key == key);
}
