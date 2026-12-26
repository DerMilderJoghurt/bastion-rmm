using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Verkehr eines Zeitabschnitts, zusammengefasst.</summary>
/// <param name="Hosts">Geräte im Netz, die meisten Daten zuerst.</param>
/// <param name="Apps">Womit, zum Beispiel „HTTPS“ oder „UDP 3478“.</param>
/// <param name="Peers">Ziele im Internet.</param>
public sealed record FlowSlice(long Down, long Up, IReadOnlyList<FlowHost> Hosts, IReadOnlyList<FlowPart> Apps, IReadOnlyList<FlowPart> Peers);
public sealed record FlowHost(string Ip, long Down, long Up);
public sealed record FlowPart(string Name, long Bytes);

/// <summary>
/// Wertet NetFlow von MikroTik-Routern aus (ab 0.83.0). Der Router schickt die Zusammenfassung seiner Verbindungen an das überwachende Gerät, dort holt Bastion sie jede halbe Minute ab.
/// Gespeichert wird nur, wer wie viel womit übertragen hat, je fünf Minuten.
/// </summary>
public sealed class RosFlows(IServiceScopeFactory scopes, AgentActionService actions, RosClient routers, AgentConnectionTracker tracker, TimeProvider time, ILogger<RosFlows> logger) : BackgroundService
{
    public const int KeepDays = 14;
    private const int Most = 60;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30), Slice = TimeSpan.FromMinutes(5);

    private sealed class Open
    {
        public DateTimeOffset From;
        public long Down, Up;
        public readonly Dictionary<string, (long Down, long Up)> Hosts = [];
        public readonly Dictionary<string, long> Apps = [], Peers = [];
    }

    private readonly FlowParser _parser = new();
    private readonly ConcurrentDictionary<Guid, Open> _open = new();
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, IReadOnlyList<TalkerDto> List)> _last = new();

    /// <summary>Die größten Verbraucher der letzten Minuten für die Checks. null = keine frischen Daten.</summary>
    public IReadOnlyList<TalkerDto>? Talkers(Guid device, DateTimeOffset now) => _last.TryGetValue(device, out var last) && now - last.At < TimeSpan.FromMinutes(20) ? last.List : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "NetFlow konnte nicht ausgewertet werden"); }
        }
    }

    internal async Task RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var rows = await db.MikroTiks.Include(m => m.Device).Where(m => m.Flow && m.Device!.MonitorId != null).ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var group in rows.GroupBy(r => r.Device!.MonitorId!.Value).Where(g => tracker.IsConnected(g.Key)))
        {
            var sources = group.ToDictionary(r => r, Addresses);
            var nets = group.ToDictionary(r => r.DeviceId, Networks6);
            var result = await actions.RunAsync(group.Key, AgentActions.Flow, new Dictionary<string, string> { ["port"] = FlowLimits.DefaultPort.ToString(CultureInfo.InvariantCulture), ["sources"] = string.Join(',', sources.Values.SelectMany(s => s).Distinct()) }, "Bastion", ct);
            var answer = Zipped.Unpack<FlowAnswer>(result.Output, FlowLimits.MaxBytes * 2);
            foreach (var (row, own) in sources)
            {
                row.FlowProblem = answer is null ? Clip(result.Message) : Clip(answer.Error);
                var mine = answer?.Packets.Where(p => own.Contains(p.From)).ToList() ?? [];
                if (mine.Count > 0) row.FlowUtc = now;
                var open = _open.GetOrAdd(row.DeviceId, _ => new() { From = now });
                foreach (var p in mine)
                {
                    byte[] data;
                    try { data = Convert.FromBase64String(p.Data); } catch (FormatException) { continue; }
                    foreach (var f in _parser.Read(p.From, data)) Add(open, f, own, nets[row.DeviceId]);
                }
                if (now - open.From < Slice) continue;
                if (open.Hosts.Count > 0)
                {
                    var slice = Close(open);
                    db.MikroTikFlows.Add(new() { DeviceId = row.DeviceId, AtUtc = now, DataJson = JsonSerializer.Serialize(slice) });
                    var seconds = Math.Max(1, (now - open.From).TotalSeconds);
                    _last[row.DeviceId] = (now, [.. slice.Hosts.Take(25).Select(h => new TalkerDto(h.Ip, (long)(h.Down * 8 / seconds), (long)(h.Up * 8 / seconds)))]);
                }
                _open[row.DeviceId] = new() { From = now };
            }
            await db.SaveChangesAsync(ct);
        }
        await db.MikroTikFlows.Where(f => f.AtUtc < now.AddDays(-KeepDays)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Unter welchen Adressen sich der Router melden kann.</summary>
    private static HashSet<string> Addresses(MikroTikEntity row)
    {
        var all = (MikroTikState.Parse(row.DataJson)?.Many("addresses") ?? []).Select(a => a.Get("address")?.Split('/')[0]).OfType<string>().ToHashSet();
        foreach (var ip in new[] { row.Device!.Host, row.Device.Ip }) if (IPAddress.TryParse(ip, out _)) all.Add(ip!);
        return all;
    }

    /// <summary>Bei IPv6 haben auch die Geräte im Netz öffentliche Adressen. Zum Netz gehört, was am Router anliegt.</summary>
    private static List<IPNetwork> Networks6(MikroTikEntity row) => [.. (MikroTikState.Parse(row.DataJson)?.Many("addresses6") ?? []).Select(a => IPNetwork.TryParse(Net(a.Get("address")), out var n) ? n : (IPNetwork?)null).OfType<IPNetwork>().Where(n => n.PrefixLength is >= 32 and < 128)];

    /// <summary>„2001:db8::1/64“ → „2001:db8::/64“.</summary>
    private static string Net(string? address)
    {
        if (address?.Split('/') is not [var text, var length] || !IPAddress.TryParse(text, out var ip) || !int.TryParse(length, out var bits) || ip.GetAddressBytes() is not { Length: 16 } b || bits is < 0 or > 128) return "";
        for (var i = 0; i < 16; i++) b[i] &= (byte)(bits >= (i + 1) * 8 ? 0xFF : bits <= i * 8 ? 0 : 0xFF << (8 - bits % 8));
        return $"{new IPAddress(b)}/{bits}";
    }

    private static void Add(Open open, Flow f, HashSet<string> own, List<IPNetwork> nets)
    {
        bool from = FlowParser.Inside(f.Source) || nets.Any(n => n.Contains(f.Source)), to = FlowParser.Inside(f.Target) || nets.Any(n => n.Contains(f.Target));
        // Zwischen zwei Geräten im Netz oder am Router selbst: kein Internetverkehr.
        if (from == to) return;
        var (inner, outer) = from ? (f.Source.ToString(), f.Target.ToString()) : (f.Target.ToString(), f.Source.ToString());
        if (own.Contains(inner)) inner = "Router";
        var (down, up) = from ? (0L, f.Bytes) : (f.Bytes, 0L);
        open.Down += down;
        open.Up += up;
        var h = open.Hosts.GetValueOrDefault(inner);
        open.Hosts[inner] = (h.Down + down, h.Up + up);
        var app = App(f.Protocol, from ? f.TargetPort : f.SourcePort, from ? f.SourcePort : f.TargetPort);
        open.Apps[app] = open.Apps.GetValueOrDefault(app) + f.Bytes;
        if (open.Peers.Count < 20_000 || open.Peers.ContainsKey(outer)) open.Peers[outer] = open.Peers.GetValueOrDefault(outer) + f.Bytes;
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

    private static FlowSlice Close(Open o) => new(o.Down, o.Up, [.. o.Hosts.OrderByDescending(h => h.Value.Down + h.Value.Up).Take(Most).Select(h => new FlowHost(h.Key, h.Value.Down, h.Value.Up))], Parts(o.Apps), Parts(o.Peers));
    private static List<FlowPart> Parts(Dictionary<string, long> all) => [.. all.OrderByDescending(a => a.Value).Take(Most).Select(a => new FlowPart(a.Key, a.Value))];

    /// <summary>Summe für die Geräteseite.</summary>
    public async Task<object> SummaryAsync(BastionDbContext db, NetworkDeviceEntity device, int hours, CancellationToken ct)
    {
        var from = time.GetUtcNow().AddHours(-hours);
        var rows = await db.MikroTikFlows.AsNoTracking().Where(f => f.DeviceId == device.Id && f.AtUtc >= from).OrderBy(f => f.AtUtc).ToListAsync(ct);
        var (hosts, apps, peers) = (new Dictionary<string, (long Down, long Up)>(), new Dictionary<string, long>(), new Dictionary<string, long>());
        var line = new List<long[]>();
        foreach (var row in rows)
        {
            if (JsonSerializer.Deserialize<FlowSlice>(row.DataJson) is not { } s) continue;
            line.Add([row.AtUtc.ToUnixTimeMilliseconds(), s.Down * 8 / (long)Slice.TotalSeconds, s.Up * 8 / (long)Slice.TotalSeconds]);
            foreach (var h in s.Hosts) { var o = hosts.GetValueOrDefault(h.Ip); hosts[h.Ip] = (o.Down + h.Down, o.Up + h.Up); }
            foreach (var a in s.Apps) apps[a.Name] = apps.GetValueOrDefault(a.Name) + a.Bytes;
            foreach (var p in s.Peers) peers[p.Name] = peers.GetValueOrDefault(p.Name) + p.Bytes;
        }
        var state = await MikroTikState.LoadAsync(db, device.Id, ct);
        var names = (state?.Many("leases") ?? []).Where(l => l.Get("address") is not null).GroupBy(l => l.Get("address")!).ToDictionary(g => g.Key, g => g.Last().Get("comment") ?? g.Last().Get("host-name"));
        return new
        {
            line, hosts = hosts.OrderByDescending(h => h.Value.Down + h.Value.Up).Take(100).Select(h => new { ip = h.Key, name = names.GetValueOrDefault(h.Key), down = h.Value.Down, up = h.Value.Up }),
            apps = apps.OrderByDescending(a => a.Value).Take(100).Select(a => new { name = a.Key, bytes = a.Value }), peers = peers.OrderByDescending(a => a.Value).Take(100).Select(a => new { name = a.Key, bytes = a.Value }),
        };
    }

    /// <summary>Stellt den Router so ein, dass er an das überwachende Gerät meldet, oder nimmt das zurück.</summary>
    public async Task<ChangeResult> SwitchAsync(BastionDbContext db, NetworkDeviceEntity device, bool on, string user, CancellationToken ct)
    {
        if (await db.MikroTiks.FirstOrDefaultAsync(m => m.DeviceId == device.Id, ct) is not { } row) return ChangeResult.No("Bastion hat diesen Router noch nicht gelesen.");
        if (on && !AgentFeatures.Supports(await db.Agents.Where(a => a.Id == device.MonitorId).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct), AgentFeatures.RestMinVersion)) return ChangeResult.No($"Dafür braucht das überwachende Gerät mindestens Agent {AgentFeatures.RestMinVersion}.");
        // Unter welcher Adresse der Router das überwachende Gerät sieht, weiß nur er selbst.
        var account = Ros.Quote((device.Rest ? device.RestUser : device.SshUser) ?? "");
        var find = $":local a \"\"; :foreach i in=[/user active find] do={{:local r [/user active get $i]; :if ((($r->\"name\") = {account}) && ((($r->\"via\") = \"ssh\") || (($r->\"via\") = \"rest-api\"))) do={{:set a ($r->\"address\")}}}}; :if ([:len $a] = 0) do={{:error \"Adresse des ueberwachenden Geraets nicht gefunden\"}}; "
            + $":foreach i in=[/ip traffic-flow target find] do={{:local r [/ip traffic-flow target get $i]; :if ((($r->\"dst-address\") = $a) && (($r->\"port\") = {FlowLimits.DefaultPort})) do={{/ip traffic-flow target remove $i}}}}; ";
        var command = new RosCommand(find + (on ? $"/ip traffic-flow target add dst-address=$a port={FlowLimits.DefaultPort} version=9; /ip traffic-flow set enabled=yes active-flow-timeout=1m" : ":if ([:len [/ip traffic-flow target find]] = 0) do={/ip traffic-flow set enabled=no}"));
        var error = await routers.DoAsync(device, command, CancellationToken.None, user);
        var what = on ? "NetFlow eingeschaltet" : "NetFlow ausgeschaltet";
        // Ausschalten geht auch, wenn der Router nicht antwortet. Er schickt dann ins Leere.
        if (error is not null && on) return new(ChangeResult.Failed, error, what);
        (row.Flow, row.FlowProblem) = (on, null);
        await db.SaveChangesAsync(CancellationToken.None);
        return new(ChangeResult.Done, error is null ? on ? "Eingeschaltet. Die ersten Zahlen stehen nach etwa fünf Minuten hier." : "Ausgeschaltet." : $"Ausgeschaltet, aber am Router steht es noch: {error}", what);
    }

    private static string? Clip(string? text) => text is { Length: > 500 } ? text[..500] : string.IsNullOrEmpty(text) ? null : text;
}
