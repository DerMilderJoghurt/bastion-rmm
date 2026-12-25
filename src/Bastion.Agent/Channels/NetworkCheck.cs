using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Agent.Platform.Inventory;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Erreicht dieses Gerät ein weiteres Netz (ab 0.84.0)? Es spricht darin ein paar übliche Adressen an. Antwortet jemand, geht es. Meldet ein Router
/// oder das System selbst, dass es keinen Weg gibt, geht es nicht. Schweigen sagt nichts: Viele Firewalls verwerfen Pings einfach.
/// </summary>
public static class NetworkCheck
{
    private static readonly int[] Ports = [443, 445, 80, 22, 3389, 53];
    private static readonly uint[] Places = [1, 2, 3, 4, 5, 10, 11, 20, 50, 100, 200, 250, 253];
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);
    /// <summary>Container und VMs mit NAT auf dem Gerät selbst sind kein Vorschlag. Andere VPNs schon: Hinter ihnen liegt oft genau das gesuchte Netz.</summary>
    private static readonly string[] Inside = ["lo", "docker", "br-", "veth", "virbr", "vethernet (default switch)", "vethernet (wsl", "vethernet (nat", "cni", "flannel", "lxc", "bastion"];

    internal readonly record struct Way(NetPrefix Net, IPAddress? Gateway, string? Interface);

    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        var wanted = (args.GetValueOrDefault("nets") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(ExtraNetworks.Read).OfType<NetPrefix>().Distinct().Take(ExtraNetworks.Max).ToList();
        var own = LocalNetwork.Read().Networks;
        var ways = Ways(SystemInventory.Routes());
        var results = await Task.WhenAll(wanted.Select(n => CheckAsync(n, own, ways)));
        return new(true, "", JsonSerializer.Serialize(new NetCheckDto([.. own.Select(n => n.ToString())], results, Suggest(ways, own)), JsonSerializerOptions.Web));
    }

    internal static IReadOnlyList<Way> Ways(IEnumerable<RouteDto> routes)
        => routes.Select(r => r.Target.Split('/') is [var ip, var bits] && IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork && byte.TryParse(bits, out var b) && b <= 32
            ? new Way(NetPrefix.Of(a, b), IPAddress.TryParse(r.Gateway, out var g) ? g : null, r.Interface) : (Way?)null).OfType<Way>().ToList();

    /// <summary>Private Netze aus der Routing-Tabelle, in denen das Gerät nicht selbst hängt.</summary>
    internal static IReadOnlyList<NetCheckRoute> Suggest(IReadOnlyList<Way> ways, IReadOnlyList<NetPrefix> own)
        => ways.Where(w => ExtraNetworks.Read(w.Net.ToString()) is not null && !own.Any(o => o.Contains(w.Net)) && !Inside.Any(i => w.Interface?.StartsWith(i, StringComparison.OrdinalIgnoreCase) == true)
                && (w.Net.Bits < 32 || w.Gateway is not null))
            .DistinctBy(w => w.Net).OrderBy(w => w.Net.Network).Take(ExtraNetworks.Max).Select(w => new NetCheckRoute(w.Net.ToString(), w.Gateway?.ToString(), w.Interface)).ToList();

    /// <summary>Adressen, die in Netzen üblicherweise vergeben sind.</summary>
    internal static IReadOnlyList<IPAddress> Candidates(NetPrefix net)
    {
        if (net.Bits >= 31) return net.Hosts(2).ToList();
        var last = (uint)((1L << (32 - net.Bits)) - 2);
        return Places.Where(p => p <= last).Append(last).Append(Math.Min(last, 254)).Distinct().Select(p => NetPrefix.FromNumber(net.Network + p)).ToList();
    }

    private static async Task<NetCheckResult> CheckAsync(NetPrefix net, IReadOnlyList<NetPrefix> own, IReadOnlyList<Way> ways)
    {
        if (own.Any(o => o.Contains(net))) return new(net.ToString(), "ok", "Das Gerät hängt selbst in diesem Netz.");
        var hosts = Candidates(net);
        if (!HasWay(hosts[0])) return new(net.ToString(), "unreachable", "Das Gerät kennt keinen Weg in dieses Netz. Ihm fehlt eine Route.");
        var way = ways.Where(w => w.Net.Contains(net)).OrderByDescending(w => w.Net.Bits).Cast<Way?>().FirstOrDefault();
        var pings = hosts.Select(PingAsync).ToList();
        var knocks = hosts.Take(1).Append(hosts[^1]).Distinct().SelectMany(h => Ports.Select(p => KnockAsync(h, p))).ToList();
        var (answers, open) = (await Task.WhenAll(pings), await Task.WhenAll(knocks));
        return Judge(net, way, answers.OfType<(IPAddress, IPAddress, IPStatus)>().ToList(), open.OfType<IPAddress>().FirstOrDefault());
    }

    internal static NetCheckResult Judge(NetPrefix net, Way? way, IReadOnlyList<(IPAddress To, IPAddress From, IPStatus Status)> answers, IPAddress? open)
    {
        NetCheckResult Result(string state, string reason) => new(net.ToString(), state, reason);
        if ((open ?? answers.Where(a => a.Status == IPStatus.Success).Select(a => a.To).FirstOrDefault()) is { } alive) return Result("ok", $"{alive} hat geantwortet.");
        // „Rechner nicht erreichbar“ heißt nur, dass gerade diese Adresse frei ist.
        if (answers.FirstOrDefault(a => a.Status == IPStatus.DestinationNetworkUnreachable) is { From: { } router }) return Result("unreachable", $"{router} meldet, dass es keinen Weg in dieses Netz gibt. Dort fehlt eine Route.");
        if (answers.FirstOrDefault(a => a.Status == IPStatus.DestinationProhibited) is { From: { } wall }) return Result("unreachable", $"{wall} lässt den Zugriff nicht zu. Dort sperrt eine Firewall.");
        return Result("unknown", way is { Net.Bits: > 0 } known
            ? $"Niemand hat geantwortet. Eine Route gibt es{(known.Gateway is { } g ? $", über {g}" : "")}. Das Netz kann also trotzdem erreichbar sein."
            : "Niemand hat geantwortet, und eine eigene Route gibt es nicht. Der Verkehr geht zum Standardgateway. Das Netz kann trotzdem erreichbar sein, wenn der Router es kennt.");
    }

    private static bool HasWay(IPAddress ip)
    {
        // Ein UDP-Socket sendet beim Verbinden nichts, das System sucht aber schon den Weg.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { socket.Connect(ip, 9); return true; }
        catch (SocketException) { return false; }
    }

    private static async Task<(IPAddress, IPAddress, IPStatus)?> PingAsync(IPAddress ip)
    {
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(ip, Wait);
            return reply.Status is IPStatus.TimedOut or IPStatus.Unknown ? null : (ip, reply.Address, reply.Status);
        }
        catch (Exception ex) when (ex is PingException or PlatformNotSupportedException or InvalidOperationException) { return null; }
    }

    /// <summary>Auch „Port zu“ ist eine Antwort: Dort ist jemand.</summary>
    private static async Task<IPAddress?> KnockAsync(IPAddress ip, int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var limit = new CancellationTokenSource(Wait);
        try { await socket.ConnectAsync(ip, port, limit.Token); return ip; }
        catch (SocketException ex) { return ex.SocketErrorCode == SocketError.ConnectionRefused ? ip : null; }
        catch (OperationCanceledException) { return null; }
    }
}
