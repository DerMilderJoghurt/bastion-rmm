using Bastion.Server.Discovery;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Was die Checks aus dem gelesenen Stand eines Routers wissen wollen.</summary>
public static class RosFacts
{
    private static readonly HashSet<string> Plain = ["telnet", "ftp", "www", "api"], Clients = ["l2tp-out", "sstp-out", "ovpn-out", "pptp-out"];
    /// <summary>WireGuard erneuert die Verbindung alle zwei Minuten, solange etwas darüber läuft.</summary>
    private const long Fresh = 600;

    /// <summary>Unverschlüsselte Dienste, die von überall erreichbar sind.</summary>
    public static IReadOnlyList<string> OpenServices(MikroTikState s) => [.. s.Many("services").Where(r => Plain.Contains(r.Get("name") ?? "") && !r.On("disabled") && !r.On("dynamic") && r.Get("address") is null).Select(r => r["name"])];

    public static IEnumerable<string> Weak(MikroTikState s)
    {
        if (OpenServices(s) is { Count: > 0 } open) yield return $"Unverschlüsselte Dienste sind offen: {string.Join(", ", open)}";
        if (s.Many("users").Any(u => u.On("expired") && !u.On("disabled"))) yield return "Ein Benutzer am Router hat kein Kennwort";
        if (s.Many("nat").Where(n => n.Get("action") == "dst-nat" && !n.On("disabled") && n.Get("dst-port") is { } p && p.Split(',').Any(x => x is "23" or "445" or "3389" or "5900" or "8291") && n.Get("src-address") is null && n.Get("src-address-list") is null).ToList() is { Count: > 0 } risky)
            yield return $"Riskante Portfreigabe ohne Begrenzung: Port {string.Join(", ", risky.Select(n => n["dst-port"]).Distinct().Take(3))}";
    }

    /// <summary>Wege ins Internet, der aktive mit der kleinsten Distanz zuerst.</summary>
    public static IReadOnlyList<string> Ways(MikroTikState s) => [.. s.Many("routes").Where(r => r.Get("dst-address") == "0.0.0.0/0" && r.Get("routing-table") is null or "main" && r.On("active") && !r.On("disabled"))
        .OrderBy(r => Ros.Long(r.Get("distance")) ?? 1).Select(r => (r.Get("immediate-gw") ?? r.Get("gateway-status")?.Split(" via ")[^1].Trim() ?? r.Get("gateway")) is { } way ? way.Split('%')[^1] : null).OfType<string>()];
    public static bool HasRoutes(MikroTikState s) => s.Many("routes").Exists(r => r.Get("dst-address") == "0.0.0.0/0" && !r.On("disabled"));

    /// <param name="Fixed">Soll immer stehen: eine Verbindung zwischen Standorten, kein Notebook.</param>
    public sealed record Tunnel(string Name, string Other, bool Up, string State, bool Fixed);

    public static IReadOnlyList<Tunnel> Tunnels(MikroTikState s) =>
    [
        .. s.Many("wireguard-peers").Where(p => !p.On("disabled")).Select(p =>
        {
            var seen = Ros.Seconds(p.Get("last-handshake"));
            return new Tunnel(p.Get("name") ?? p.Get("comment") ?? p.Get("allowed-address") ?? "WireGuard", p.Get("comment") ?? p.Get("endpoint-address") ?? "", seen < Fresh, seen is { } ago ? $"letzter Kontakt vor {NetworkDeviceFormat.Duration(ago)}" : "noch nie verbunden", p.Get("endpoint-address") is not null);
        }),
        .. s.Many("ipsec").Select(p => new Tunnel(p.Get("remote-address") ?? "IPsec", "", p.Get("state") == "established", p.Get("state") ?? "getrennt", true)),
        .. s.Many("interfaces").Where(i => Clients.Contains(i.Get("type") ?? "") && !i.On("disabled")).Select(i => new Tunnel(i.Get("name") ?? "VPN", i.Get("comment") ?? "", i.On("running"), "getrennt", true)),
        .. s.Many("ppp-active").Select(p => new Tunnel(p.Get("name") ?? "VPN", "", true, "", false)),
    ];

    /// <summary>Geräte im Netz: IP-Adresse, MAC-Adresse und Name.</summary>
    public static IEnumerable<(string Ip, string Mac, string? Name)> Hosts(MikroTikState s)
    {
        var names = s.Many("leases").Where(l => l.Get("mac-address") is not null).GroupBy(l => l["mac-address"], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Get("comment") ?? g.Last().Get("host-name"), StringComparer.OrdinalIgnoreCase);
        foreach (var a in s.Many("arp").Concat(s.Many("leases").Where(l => l.Get("status") == "bound")))
            if (a.Get("address") is { } ip && a.Get("mac-address") is { Length: 17 } mac && a.Get("status") is not ("failed" or "incomplete")) yield return (ip, mac.ToUpperInvariant(), names.GetValueOrDefault(mac));
    }

    /// <summary>null = der Router hat kein WLAN.</summary>
    public static int? WlanClients(MikroTikState s) => s.Many("wifi").Count + s.Many("wireless").Count == 0 ? null : s.Many("wifi-clients").Count + s.Many("wireless-clients").Count;

    /// <summary>Anschlüsse, an denen die Stromversorgung gestört ist.</summary>
    public static IReadOnlyList<string> PoeFaults(MikroTikState s) => [.. s.Many("ethernet-monitor").Where(p => p.Get("poe-out-status") is { } state && (state.Contains("short", StringComparison.Ordinal) || state.Contains("overload", StringComparison.Ordinal) || state.Contains("voltage", StringComparison.Ordinal) || state.Contains("controller-error", StringComparison.Ordinal))).Select(p => p.Get("name")).OfType<string>()];

    /// <summary>Welche Geräte an welchem Anschluss der Bridge hängen, Anschluss → MAC-Adressen.</summary>
    public static ILookup<string, string> Ports(MikroTikState s) => s.Many("hosts").Where(h => !h.On("local") && h.Get("on-interface") is not null && h.Get("mac-address") is not null).ToLookup(h => h["on-interface"], h => h["mac-address"].ToUpperInvariant());
}
