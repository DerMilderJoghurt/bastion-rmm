using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Bastion.Agent.Platform.Inventory;

internal static partial class Areas
{
    // ---- WLAN ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow>? WifiWindows()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Wlansvc", "Profiles", "Interfaces");
        if (!Directory.Exists(root)) return null;
        var cards = NetworkInterface.GetAllNetworkInterfaces().ToDictionary(n => n.Id, n => n.Name, StringComparer.OrdinalIgnoreCase);
        return Dirs(root).SelectMany(d => Files(d, "*.xml").Select(f => WifiProfile(Read(f), cards.GetValueOrDefault(Path.GetFileName(d))))).OfType<AreaRow>().OrderBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Den Schlüssel (keyMaterial) liest Bastion nicht aus.</summary>
    internal static AreaRow? WifiProfile(string xml, string? adapter)
    {
        try
        {
            var doc = XDocument.Parse(xml).Root;
            string? Value(string name) => doc?.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
            if ((doc?.Elements().FirstOrDefault(e => e.Name.LocalName == "name")?.Value ?? Value("name")) is not { Length: > 0 } title) return null;
            var (state, tone) = Encryption(Value("authentication"), Value("encryption"));
            return new(("title", title), ("state", state), ("tone", tone), ("auto", Value("connectionMode") == "auto" ? "Ja" : "Nein"), ("adapter", adapter));
        }
        catch (System.Xml.XmlException) { return null; }
    }

    internal static (string Text, string? Tone) Encryption(string? kind, string? cipher = null) => kind?.ToLowerInvariant() switch
    {
        "open" or "shared" or "none" when cipher?.Equals("WEP", StringComparison.OrdinalIgnoreCase) == true || kind == "none" => ("WEP, unsicher", "bad"),
        "open" => ("Offen", "bad"), "owe" => ("Offen, verschlüsselt (OWE)", "warn"), "wpa" or "wpapsk" => ("WPA, veraltet", "warn"), "wpa2psk" or "wpa-psk" => ("WPA2", "ok"), "wpa2" => ("WPA2 Enterprise", "ok"), "wpa3sae" or "sae" => ("WPA3", "ok"), "wpa-eap" => ("WPA2 oder WPA3 Enterprise", "ok"),
        "wpa3" or "wpa3ent" or "wpa3ent192" or "wpa-eap-suite-b-192" => ("WPA3 Enterprise", "ok"), null or "" => ("Unbekannt", null), _ => (kind, null),
    };

    private static List<AreaRow>? WifiMac()
    {
        const string Tool = "/usr/sbin/networksetup";
        if (Regex.Match(SystemTool.Run(Tool, "-listallhardwareports"), @"Hardware Port: (Wi-Fi|AirPort)\s*\nDevice: (\S+)") is not { Success: true } m) return null;
        return SystemTool.Run(Tool, "-listpreferredwirelessnetworks", m.Groups[2].Value).Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).Select(n => new AreaRow(("title", n), ("state", "Unbekannt"), ("adapter", $"Wi-Fi ({m.Groups[2].Value})"))).ToList();
    }

    private const string Nmcli = "/usr/bin/nmcli";

    /// <summary>Trennt an „:“, nmcli schreibt Doppelpunkte im Text als „\:“.</summary>
    internal static List<string[]> NmcliRows(string text)
        => text.Split('\n').Where(l => l.Length > 0).Select(l => Regex.Split(l, @"(?<!\\):").Select(p => Regex.Replace(p, @"\\(.)", "$1")).ToArray()).ToList();

    private static List<AreaRow>? WifiLinux()
    {
        if (!File.Exists(Nmcli)) return null;
        return NmcliRows(SystemTool.Run(Nmcli, "-t", "-f", "NAME,TYPE,AUTOCONNECT,DEVICE,UUID", "connection", "show")).Where(r => r.Length >= 5 && r[1] == "802-11-wireless").Select(r =>
        {
            // Ohne „--show-secrets“ gibt nmcli keine Schlüssel aus.
            var key = SystemTool.Run(Nmcli, "-g", "802-11-wireless-security.key-mgmt", "connection", "show", "uuid", r[4]).Trim();
            var (state, tone) = Encryption(key.Length == 0 ? "open" : key);
            return new AreaRow(("title", r[0]), ("state", state), ("tone", tone), ("auto", r[2] == "yes" ? "Ja" : "Nein"), ("adapter", r[3]));
        }).ToList();
    }

    // ---- VPN ----
    [SupportedOSPlatform("windows")]
    private static List<AreaRow> VpnWindows()
    {
        const string Book = @"Microsoft\Network\Connections\Pbk\rasphone.pbk";
        var rows = ParsePhonebook(Read(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Book)), "Alle Benutzer");
        foreach (var p in People()) rows.AddRange(ParsePhonebook(Read(Path.Combine(p.Home, "AppData", "Roaming", Book)), p.Name));
        return rows.OrderBy(r => r.Text("title"), StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static List<AreaRow> ParsePhonebook(string text, string account)
    {
        var rows = new List<AreaRow>();
        foreach (Match m in Regex.Matches(text.Replace("\r", ""), @"^\[([^\]\n]+)\]\n(.*?)(?=^\[[^\]\n]+\]\n|\z)", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            string? Value(string key) => Regex.Match(m.Groups[2].Value, $"^{key}=(.+)$", RegexOptions.Multiline) is { Success: true } v ? v.Groups[1].Value.Trim() : null;
            // Type 2 = VPN, 1 = Einwahl, 5 = Breitband.
            if (Value("Type") is { } type && type != "2") continue;
            rows.Add(new(("title", m.Groups[1].Value), ("host", Value("PhoneNumber")), ("account", account), ("kind", Value("VpnStrategy") switch { "1" or "2" => "PPTP, unsicher", "3" or "4" => "L2TP/IPsec", "5" or "6" => "SSTP", "7" or "8" or "14" => "IKEv2", _ => "Automatisch" })));
        }
        return rows;
    }

    private static List<AreaRow> VpnMac() => ParseScutil(SystemTool.Run("/usr/sbin/scutil", "--nc", "list"));

    /// <summary>„* (Disconnected)   0A1B… IPSec  "Büro" [VPN:IPSec]“.</summary>
    internal static List<AreaRow> ParseScutil(string text)
        => Regex.Matches(text, "\"([^\"\\n]+)\"\\s+\\[([^\\]]+)\\]").Select(m => new AreaRow(("title", m.Groups[1].Value), ("kind", m.Groups[2].Value switch { "PPP:L2TP" => "L2TP/IPsec", "IKEv2" or "VPN:com.apple.IKEv2" => "IKEv2", var k => k.Split(':').Last() }), ("account", "Alle Benutzer"))).ToList();

    private static List<AreaRow>? VpnLinux()
    {
        var rows = new List<AreaRow>();
        if (File.Exists(Nmcli))
            foreach (var r in NmcliRows(SystemTool.Run(Nmcli, "-t", "-f", "NAME,TYPE,UUID", "connection", "show")).Where(r => r.Length >= 3 && r[1] is "vpn" or "wireguard"))
            {
                var data = r[1] == "vpn" ? SystemTool.Run(Nmcli, "-g", "vpn.service-type,vpn.data", "connection", "show", "uuid", r[2]) : "";
                rows.Add(new(("title", r[0]), ("host", Regex.Match(data, @"(?:remote|gateway|address)\s*=\s*([^,\s]+)").Groups[1].Value), ("kind", r[1] == "wireguard" ? "WireGuard" : Regex.Match(data, @"NetworkManager\\?\.(\w+)").Groups[1].Value switch { "openvpn" => "OpenVPN", "strongswan" => "IPsec", "" => "VPN", var k => k }), ("account", "Alle Benutzer")));
            }
        foreach (var file in Files("/etc/wireguard", "*.conf"))
            // Nur die Adresse der Gegenstelle, nie den Schlüssel.
            rows.Add(new(("title", Path.GetFileNameWithoutExtension(file)), ("host", Regex.Match(Read(file), @"^\s*Endpoint\s*=\s*(\S+)", RegexOptions.Multiline).Groups[1].Value), ("kind", "WireGuard"), ("account", "Alle Benutzer")));
        foreach (var file in Files("/etc/openvpn", "*.conf").Concat(Files("/etc/openvpn/client", "*.conf")))
            rows.Add(new(("title", Path.GetFileNameWithoutExtension(file)), ("host", Regex.Match(Read(file), @"^\s*remote\s+(\S+)", RegexOptions.Multiline).Groups[1].Value), ("kind", "OpenVPN"), ("account", "Alle Benutzer")));
        return rows;
    }
}
