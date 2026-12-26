using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.NetworkDevices;

/// <summary>Verkehr eines Zeitabschnitts, zusammengefasst.</summary>
/// <param name="Hosts">Geräte im Netz, die meisten Daten zuerst.</param>
/// <param name="Apps">Womit, zum Beispiel „HTTPS“ oder „UDP 3478“.</param>
/// <param name="Peers">Ziele im Internet.</param>
public sealed record FlowSlice(long Down, long Up, IReadOnlyList<FlowHost> Hosts, IReadOnlyList<FlowPart> Apps, IReadOnlyList<FlowPart> Peers);
public sealed record FlowHost(string Ip, long Down, long Up);
public sealed record FlowPart(string Name, long Bytes);

/// <summary>Zählt Verbindungen aus NetFlow zusammen: welches Gerät im Netz wie viel ins Internet überträgt. Für MikroTik und OPNsense.</summary>
public sealed class FlowSum
{
    private const int Most = 60;
    public DateTimeOffset From;
    private long _down, _up;
    private readonly Dictionary<string, (long Down, long Up)> _hosts = [];
    private readonly Dictionary<string, long> _apps = [], _peers = [];
    public bool Empty => _hosts.Count == 0;

    /// <summary>„2001:db8::1/64“ → „2001:db8::/64“.</summary>
    public static string Net(string? address)
    {
        if (address?.Split('/') is not [var text, var length] || !IPAddress.TryParse(text, out var ip) || !int.TryParse(length, out var bits) || ip.GetAddressBytes() is not { Length: 16 } b || bits is < 0 or > 128) return "";
        for (var i = 0; i < 16; i++) b[i] &= (byte)(bits >= (i + 1) * 8 ? 0xFF : bits <= i * 8 ? 0 : 0xFF << (8 - bits % 8));
        return $"{new IPAddress(b)}/{bits}";
    }

    /// <param name="skipOwn">Verkehr der Firewall selbst weglassen: Erfasst sie auch die Seite zum Internet, zählte sonst alles hinter ihr doppelt.</param>
    public void Add(Flow f, HashSet<string> own, List<IPNetwork> nets, bool skipOwn = false)
    {
        bool from = FlowParser.Inside(f.Source) || nets.Any(n => n.Contains(f.Source)), to = FlowParser.Inside(f.Target) || nets.Any(n => n.Contains(f.Target));
        // Zwischen zwei Geräten im Netz oder am Router selbst: kein Internetverkehr.
        if (from == to) return;
        var (inner, outer) = from ? (f.Source.ToString(), f.Target.ToString()) : (f.Target.ToString(), f.Source.ToString());
        if (own.Contains(inner))
        {
            if (skipOwn) return;
            inner = "Router";
        }
        var (down, up) = from ? (0L, f.Bytes) : (f.Bytes, 0L);
        _down += down;
        _up += up;
        var h = _hosts.GetValueOrDefault(inner);
        _hosts[inner] = (h.Down + down, h.Up + up);
        var app = App(f.Protocol, from ? f.TargetPort : f.SourcePort, from ? f.SourcePort : f.TargetPort);
        _apps[app] = _apps.GetValueOrDefault(app) + f.Bytes;
        if (_peers.Count < 20_000 || _peers.ContainsKey(outer)) _peers[outer] = _peers.GetValueOrDefault(outer) + f.Bytes;
    }

    private static readonly Dictionary<int, string> Names = new()
    {
        [20] = "FTP", [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "E-Mail (SMTP)", [53] = "DNS", [80] = "HTTP", [110] = "E-Mail (POP3)", [123] = "Zeit (NTP)", [143] = "E-Mail (IMAP)", [443] = "HTTPS", [465] = "E-Mail (SMTP)", [500] = "IPsec", [587] = "E-Mail (SMTP)", [853] = "DNS über TLS",
        [993] = "E-Mail (IMAP)", [995] = "E-Mail (POP3)", [1194] = "OpenVPN", [1701] = "L2TP", [3389] = "RDP", [3478] = "Telefonie und Video", [4500] = "IPsec", [5060] = "Telefonie (SIP)", [5061] = "Telefonie (SIP)", [5222] = "Chat (XMPP)", [5938] = "TeamViewer", [8080] = "HTTP", [8443] = "HTTPS", [13231] = "WireGuard", [51820] = "WireGuard",
    };

    internal static string App(int protocol, int port, int other)
    {
        if (protocol == 17 && port == 443) return "HTTPS (QUIC)";
        if (protocol is not (6 or 17)) return protocol switch { 1 or 58 => "Ping (ICMP)", 47 => "GRE", 50 => "IPsec", _ => $"Protokoll {protocol}" };
        // Der Dienst steht auf der Seite mit dem bekannten Port, meist beim Ziel.
        return Names.GetValueOrDefault(port) ?? Names.GetValueOrDefault(other) ?? $"{(protocol == 6 ? "TCP" : "UDP")} {(port is > 0 and < 32768 || port < other ? port : other)}";
    }

    public FlowSlice Close() => new(_down, _up, [.. _hosts.OrderByDescending(h => h.Value.Down + h.Value.Up).Take(Most).Select(h => new FlowHost(h.Key, h.Value.Down, h.Value.Up))], Parts(_apps), Parts(_peers));
    private static List<FlowPart> Parts(Dictionary<string, long> all) => [.. all.OrderByDescending(a => a.Value).Take(Most).Select(a => new FlowPart(a.Key, a.Value))];

    /// <summary>Summe mehrerer Abschnitte für die Seite.</summary>
    /// <param name="names">Namen der Geräte zu ihrer Adresse.</param>
    public static object Summary(IEnumerable<(DateTimeOffset At, string Json)> rows, TimeSpan slice, IReadOnlyDictionary<string, string?> names)
    {
        var (hosts, apps, peers) = (new Dictionary<string, (long Down, long Up)>(), new Dictionary<string, long>(), new Dictionary<string, long>());
        var line = new List<long[]>();
        foreach (var (at, json) in rows)
        {
            if (JsonSerializer.Deserialize<FlowSlice>(json) is not { } s) continue;
            line.Add([at.ToUnixTimeMilliseconds(), s.Down * 8 / (long)slice.TotalSeconds, s.Up * 8 / (long)slice.TotalSeconds]);
            foreach (var h in s.Hosts) { var o = hosts.GetValueOrDefault(h.Ip); hosts[h.Ip] = (o.Down + h.Down, o.Up + h.Up); }
            foreach (var a in s.Apps) apps[a.Name] = apps.GetValueOrDefault(a.Name) + a.Bytes;
            foreach (var p in s.Peers) peers[p.Name] = peers.GetValueOrDefault(p.Name) + p.Bytes;
        }
        return new
        {
            line, hosts = hosts.OrderByDescending(h => h.Value.Down + h.Value.Up).Take(100).Select(h => new { ip = h.Key, name = names.GetValueOrDefault(h.Key), down = h.Value.Down, up = h.Value.Up }),
            apps = apps.OrderByDescending(a => a.Value).Take(100).Select(a => new { name = a.Key, bytes = a.Value }), peers = peers.OrderByDescending(a => a.Value).Take(100).Select(a => new { name = a.Key, bytes = a.Value }),
        };
    }
}

/// <summary>Sammelt die Pakete mehrerer Geräte und schließt je Gerät alle fünf Minuten einen Abschnitt ab.</summary>
public sealed class FlowBook
{
    public const int KeepDays = 14;
    public static readonly TimeSpan Slice = TimeSpan.FromMinutes(5);
    private readonly FlowParser _parser = new();
    private readonly ConcurrentDictionary<Guid, FlowSum> _open = new();

    /// <param name="own">Adressen des Routers.</param>
    /// <param name="nets">IPv6-Netze hinter dem Router. Dort haben auch die Geräte öffentliche Adressen.</param>
    /// <returns>Ein fertiger Abschnitt und wie lange er dauerte, sonst null.</returns>
    public (FlowSlice Slice, TimeSpan Took)? Add(Guid device, IEnumerable<FlowPacket> packets, HashSet<string> own, List<IPNetwork> nets, DateTimeOffset now, bool skipOwn = false)
    {
        var open = _open.GetOrAdd(device, _ => new() { From = now });
        foreach (var p in packets)
        {
            byte[] data;
            try { data = Convert.FromBase64String(p.Data); } catch (FormatException) { continue; }
            // Mehrere Firewalls melden sich alle unter 127.0.0.1, ihre Vorlagen dürfen sich nicht vermischen.
            foreach (var f in _parser.Read(skipOwn ? device.ToString() : p.From, data)) open.Add(f, own, nets, skipOwn);
        }
        if (now - open.From < Slice) return null;
        _open[device] = new() { From = now };
        return open.Empty ? null : (open.Close(), now - open.From);
    }
}
