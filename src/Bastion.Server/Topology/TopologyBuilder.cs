using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Topology;

/// <summary>Eine Netzwerkkarte, wie die Topologie sie braucht.</summary>
/// <param name="Bits">Präfixlänge, 0 = der Agent ist zu alt oder kennt sie nicht.</param>
public sealed record TopoAddress(string Ip, int Bits, string? Gateway, bool Virtual, string Adapter);

/// <param name="PublicIp">Anschluss, über den das Gerät hinausgeht.</param>
/// <param name="Agent">false = Netzwerkgerät: Adresse eingetragen, das Netz ist abgeleitet.</param>
/// <param name="Router">Netzwerkgerät der Kategorie Router oder Firewall.</param>
public sealed record TopoNode(Guid Id, Guid? Site, bool Agent, bool Online, bool Laptop, string? PublicIp, string? Mac, IReadOnlyList<TopoAddress> Addresses, bool Router = false);

/// <summary>Fund aus einem Netzwerkscan, der noch nicht in Bastion ist.</summary>
public sealed record TopoFind(string Ip, string? Name, string? Mac, string? Vendor, string? Kind, string DeviceKind, Guid Via, int? WebPort = null, string? WebScheme = null, bool Gateway = false);

/// <param name="Solid">Vom Gerät selbst gemeldet, sonst abgeleitet (gestrichelt).</param>
public sealed record TopoPlace(string Key, Guid Device, string Ip, bool Solid);
/// <param name="Guessed">Die Netzmaske fehlt, Bastion nimmt /24 an.</param>
/// <param name="Note">Name des Adapters bei virtuellen Netzen.</param>
public sealed record TopoNet(string Key, string Name, bool Guessed, bool Virtual, string? Router, string? Note, IReadOnlyList<TopoPlace> Devices, IReadOnlyList<TopoFind> Finds);
/// <param name="Device">null = Adresse des Gateways ohne Eintrag in Bastion.</param>
public sealed record TopoRouter(string Key, string Ip, Guid? Device, Guid? Via = null);
/// <param name="Loose">Geräte, die (noch) keine Adresse gemeldet haben.</param>
public sealed record TopoSite(string Key, Guid? Id, string Name, bool Away, string? Line, IReadOnlyList<TopoRouter> Routers, IReadOnlyList<TopoNet> Nets, IReadOnlyList<Guid> Loose);

/// <summary>
/// Baut aus dem, was die Geräte melden, den Weg vom Internet bis zum Gerät (ab 0.70.4). Reine Rechnung ohne Datenbank.
/// Gleiche Netze an verschiedenen Standorten bleiben immer getrennt: 192.168.1.0/24 gibt es überall.
/// </summary>
public static partial class TopologyBuilder
{
    /// <summary>Adapter, die es nur im Rechner gibt: VPN, Container, virtuelle Switches.</summary>
    [GeneratedRegex(@"^(docker|br-[0-9a-f]{6}|virbr|veth|vmnet|cni|flannel|cali|podman|lxc|lxd|utun|tun|tap|wg|ppp|zt|tailscale|bridge\d|awdl|llw|ap\d)|WireGuard|Wintun|TAP-|OpenVPN|Tailscale|ZeroTier|VirtualBox|VMware Virtual Ethernet Adapter for|Hyper-V Virtual Ethernet|vEthernet|\bVPN\b|\bWSL\b|Npcap|Bluetooth|Fortinet|AnyConnect|Bastion", RegexOptions.IgnoreCase)]
    private static partial Regex VirtualName();
    /// <summary>Netze, die jeder Rechner für sich hat. Sie sehen gleich aus, hängen aber nie zusammen.</summary>
    [GeneratedRegex(@"^(docker|br-|virbr|vmnet|cni|podman|lxc|lxd|bridge\d)|VirtualBox|VMware|vEthernet|Hyper-V|\bWSL\b", RegexOptions.IgnoreCase)]
    private static partial Regex OwnName();

    public static bool IsVirtual(NicDto n) => n.Type == "tunnel" || !n.Primary && (VirtualName().IsMatch(n.Name) || n.Description is not null && VirtualName().IsMatch(n.Description));

    private static IPAddress? V4(string? ip) => ip is not null && IPAddress.TryParse(ip, out var x) && x.AddressFamily == AddressFamily.InterNetwork && !ip.StartsWith("169.254.", StringComparison.Ordinal) && !ip.StartsWith("127.", StringComparison.Ordinal) && ip != "0.0.0.0" ? x : null;

    /// <summary>Brauchbare IPv4-Adressen aller verbundenen Karten, die wichtigste zuerst.</summary>
    public static List<TopoAddress> AddressesOf(HardwareDto? hardware, IReadOnlyList<NetworkAdapterDto> old)
    {
        List<TopoAddress> list = [];
        foreach (var n in hardware?.Adapters ?? [])
        {
            if (!n.Up) continue;
            var gateway = n.Gateways.FirstOrDefault(g => V4(g) is not null);
            for (var i = 0; i < n.Addresses.Count; i++)
                if (V4(n.Addresses[i]) is not null)
                    list.Add(new(n.Addresses[i], n.Prefixes is { } p && i < p.Count && p[i] is >= 8 and <= 32 ? p[i] : 0, gateway, IsVirtual(n), n.Name));
        }
        if (list.Count == 0 && hardware?.Adapters is null)
            list.AddRange(old.Where(n => n.Up).SelectMany(n => n.IPv4.Where(ip => V4(ip) is not null).Select(ip => new TopoAddress(ip, 0, null, VirtualName().IsMatch(n.Name), n.Name))));
        return list;
    }

    /// <summary>
    /// Notebooks, die gerade woanders sind: anderer Anschluss und anderer Router als die festen Geräte. Eine neue öffentliche IP allein reicht nicht,
    /// viele Anschlüsse bekommen jede Nacht eine.
    /// </summary>
    internal static HashSet<Guid> Away(IReadOnlyList<TopoNode> site)
    {
        static string? Gate(TopoNode n) => n.Addresses.FirstOrDefault(a => !a.Virtual && a.Gateway is not null)?.Gateway;
        var still = site.Where(n => n is { Agent: true, Laptop: false, PublicIp: not null }).ToList();
        if (still.Count == 0) return [];
        return [.. site.Where(n => n is { Agent: true, Laptop: true, PublicIp: not null } && still.All(o => o.PublicIp != n.PublicIp) && (Gate(n) is { } g ? still.All(o => Gate(o) != g) : n.Online)).Select(n => n.Id)];
    }

    /// <summary>Der Anschluss, über den die meisten hinausgehen, wer gerade verbunden ist zuerst.</summary>
    internal static string? LineOf(IEnumerable<TopoNode> nodes) => nodes.Where(n => n.PublicIp is not null).GroupBy(n => n.PublicIp!)
        .OrderByDescending(g => g.Count(n => n.Online)).ThenByDescending(g => g.Count(n => !n.Laptop)).ThenByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).FirstOrDefault()?.Key;

    /// <summary>Alle Geräte eines Standorts, dazu je fremdem Anschluss ein eigener Kasten „Unterwegs“.</summary>
    public static IEnumerable<TopoSite> Sites(Guid? id, string key, string name, IReadOnlyList<TopoNode> nodes, IReadOnlyList<TopoFind> finds)
    {
        var away = Away(nodes);
        var here = nodes.Where(n => !away.Contains(n.Id)).ToList();
        if (here.Count > 0) yield return One(id, key, name, false, here, finds);
        foreach (var g in nodes.Where(n => away.Contains(n.Id)).GroupBy(n => n.PublicIp!).OrderBy(g => g.Key, StringComparer.Ordinal))
            yield return One(id, $"{key}~{g.Key}", "Unterwegs", true, [.. g], []);
    }

    private sealed class Net(string key, string name, bool guessed, bool isVirtual, string? note)
    {
        public string Key => key; public string Name => name; public bool Guessed => guessed; public bool Virtual => isVirtual; public string? Note => note;
        public List<TopoPlace> Devices { get; } = [];
        public List<TopoFind> Finds { get; } = [];
        public Dictionary<string, int> Gateways { get; } = [];
    }

    private static TopoSite One(Guid? id, string key, string name, bool away, IReadOnlyList<TopoNode> nodes, IReadOnlyList<TopoFind> finds)
    {
        // Zuerst die Netze, deren Maske ein Gerät kennt. Alles ohne Maske sucht sich dort seinen Platz, erst dann wird geraten.
        var known = nodes.SelectMany(n => n.Addresses).Where(a => a is { Bits: > 0 and < 31, Virtual: false }).Select(a => NetPrefix.Of(IPAddress.Parse(a.Ip), a.Bits)).Distinct().OrderByDescending(p => p.Bits).ToList();
        (NetPrefix Net, bool Guessed) Find(string ip, int bits)
        {
            var x = IPAddress.Parse(ip);
            if (bits > 0) return (NetPrefix.Of(x, bits), false);
            var n = NetPrefix.ToNumber(x);
            foreach (var p in known) if (NetPrefix.Of(NetPrefix.FromNumber(n), p.Bits) == p) return (p, false);
            return (NetPrefix.Of(x, 24), true);
        }

        var nets = new Dictionary<string, Net>();
        Net At(NetPrefix p, bool guessed, bool isVirtual, string? owner, string? note)
        {
            var k = $"{key}/{p}{(isVirtual ? "~v" + owner : "")}";
            return nets.TryGetValue(k, out var net) ? net : nets[k] = new(k, p.ToString(), guessed, isVirtual, note);
        }

        List<Guid> loose = [];
        foreach (var n in nodes)
        {
            var placed = false;
            foreach (var a in n.Addresses)
            {
                if (V4(a.Ip) is null) continue;
                var (p, guessed) = Find(a.Ip, a.Bits);
                var net = At(p, guessed, a.Virtual, a.Virtual && OwnName().IsMatch(a.Adapter) ? n.Id.ToString("N") : null, a.Virtual ? a.Adapter : null);
                if (net.Devices.Any(d => d.Device == n.Id)) continue;
                net.Devices.Add(new($"{net.Key}#{n.Id:N}", n.Id, a.Ip, n.Agent && a.Bits > 0));
                if (!a.Virtual && a.Gateway is { } g) net.Gateways[g] = net.Gateways.GetValueOrDefault(g) + 1;
                placed |= !a.Virtual;
            }
            if (!placed) loose.Add(n.Id);
        }
        foreach (var f in finds)
        {
            var (p, guessed) = Find(f.Ip, 0);
            At(p, guessed, false, null, null).Finds.Add(f);
        }

        // Der Router eines Netzes ist das Gateway, das die meisten dort nennen. Hat er einen Eintrag, steht er oben und nicht noch einmal im Netz.
        var byIp = nodes.SelectMany(n => n.Addresses.Where(a => !a.Virtual).Select(a => (a.Ip, Node: n))).GroupBy(x => x.Ip).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Node.Router).First().Node.Id);
        var gateMac = finds.Where(f => f.Gateway && f.Mac is not null).GroupBy(f => f.Ip).ToDictionary(g => g.Key, g => g.First().Mac!);
        var routers = new List<TopoRouter>();
        var routerOf = new Dictionary<string, string>();
        foreach (var net in nets.Values.Where(n => n.Gateways.Count > 0))
        {
            var ip = net.Gateways.OrderByDescending(g => g.Value).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
            var device = byIp.TryGetValue(ip, out var found) ? found : (Guid?)null;
            var own = device is { } d ? $"{key}>{d:N}" : gateMac.TryGetValue(ip, out var mac) ? $"{key}>{mac}" : $"{key}>{ip}";
            if (!routers.Exists(r => r.Key == own))
            {
                var via = net.Devices.Select(p => nodes.First(n => n.Id == p.Device)).Where(n => n.Agent).OrderByDescending(n => n.Online).FirstOrDefault()?.Id;
                routers.Add(new(own, ip, device, via));
            }
            routerOf[net.Key] = own;
        }
        // Meldet kein Gerät ein Gateway, ist ein eingetragener Router der beste Hinweis.
        if (routers.Count == 0 && nodes.FirstOrDefault(n => n.Router && !loose.Contains(n.Id)) is { } entered)
        {
            var home = nets.Values.First(n => n.Devices.Any(p => p.Device == entered.Id));
            routers.Add(new($"{key}>{entered.Id:N}", home.Devices.First(p => p.Device == entered.Id).Ip, entered.Id));
            routerOf[home.Key] = routers[0].Key;
        }
        var top = routers.Where(r => r.Device is not null).Select(r => r.Device!.Value).ToHashSet();
        foreach (var net in nets.Values) net.Devices.RemoveAll(p => top.Contains(p.Device) && !net.Virtual);

        var unknown = routers.Where(r => r.Device is null).Select(r => r.Ip).ToHashSet();
        return new(key, id, name, away, LineOf(nodes), routers,
            [.. nets.Values.Where(n => n.Devices.Count + n.Finds.Count > 0 || routerOf.ContainsKey(n.Key)).OrderBy(n => n.Virtual).ThenBy(n => routers.FindIndex(r => r.Key == routerOf.GetValueOrDefault(n.Key)) is var i && i < 0 ? int.MaxValue : i).ThenByDescending(n => n.Devices.Count).ThenBy(n => n.Name, StringComparer.Ordinal)
                .Select(n => new TopoNet(n.Key, n.Name, n.Guessed, n.Virtual, routerOf.GetValueOrDefault(n.Key), n.Note, n.Devices, [.. n.Finds.Where(f => !unknown.Contains(f.Ip))]))],
            loose);
    }
}
