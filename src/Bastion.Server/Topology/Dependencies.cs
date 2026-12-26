using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Topology;

/// <summary>
/// Welches Gerät an welchem hängt (ab 0.83.0). Fällt der Router aus, sind alle Geräte dahinter weg. Dann gibt es einen Alarm für den Router und keinen für jedes Gerät.
/// Von selbst gilt: ein Gerät hängt an dem Switch, an dem es steckt, sonst an seinem Gateway. Von Hand lässt sich das je Gerät ändern oder abschalten.
/// </summary>
public sealed class Dependencies(IServiceScopeFactory scopes, AgentConnectionTracker tracker, TimeProvider time)
{
    /// <summary>In <see cref="AgentEntity.DependsOnId"/>: hängt an nichts. null heißt: von selbst.</summary>
    public static readonly Guid Nothing = Guid.Empty;
    public const string SettingKey = "alarms.dependencies";
    private const int MaxSteps = 6;
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);

    /// <param name="Parent">Hängt daran, null = an nichts.</param>
    /// <param name="Auto">Von selbst erkannt.</param>
    /// <param name="Speaks">Fällt es aus, meldet sich dafür ein Alarm. Nur dann dürfen die Geräte dahinter schweigen.</param>
    public sealed record Node(Guid Id, string Name, bool Network, Guid? Customer, Guid? Site, Guid? Monitor, Guid? Parent, Guid? Found, bool Speaks)
    {
        public string Url => Network ? NetworkDeviceLink.HrefOf(Id) : $"/devices/{Id}";
        public bool Auto => Parent == Found;
    }

    /// <summary>Warum ein Gerät gerade nichts meldet.</summary>
    /// <param name="Since">Seit wann das vorgelagerte fehlt.</param>
    public sealed record Blocked(Node By, DateTimeOffset Since) { public string Reason => $"Hängt an {By.Name}"; }

    /// <param name="Lost">Netzwerkgeräte ohne Agent, hinter denen gerade alles fehlt. Messen kann das niemand mehr, denn auch das überwachende Gerät ist weg.</param>
    public sealed record Situation(IReadOnlyDictionary<Guid, Blocked> Behind, IReadOnlyDictionary<Guid, DateTimeOffset> Lost)
    {
        public static readonly Situation Calm = new(new Dictionary<Guid, Blocked>(), new Dictionary<Guid, DateTimeOffset>());
    }

    private volatile Tuple<DateTimeOffset, IReadOnlyDictionary<Guid, Node>>? _map;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Tuple<DateTimeOffset, Situation>? _now;
    public void Forget() => (_map, _now) = (null, null);

    /// <summary>Speichert die Wahl von Hand.</summary>
    /// <returns>Text fürs Protokoll, null = das geht nicht: anderer Kunde oder im Kreis.</returns>
    public async Task<string?> SetAsync(BastionDbContext db, Guid device, Guid? parent, Action<Guid?> set, CancellationToken ct)
    {
        Forget();
        var map = await MapAsync(ct);
        var name = "von selbst";
        if (parent == Nothing) name = "keine";
        else if (parent is { } p)
        {
            if (p == device || !map.TryGetValue(p, out var node) || node.Customer != map.GetValueOrDefault(device)?.Customer || Above(map, p).Any(a => a.Id == device)) return null;
            name = node.Name;
        }
        set(parent);
        await db.SaveChangesAsync(ct);
        Forget();
        return $"Hängt ab von: {name}";
    }

    public async Task<IReadOnlyDictionary<Guid, Node>> MapAsync(CancellationToken ct)
    {
        if (_map is { } fresh && time.GetUtcNow() - fresh.Item1 < Keep) return fresh.Item2;
        await _gate.WaitAsync(ct);
        try
        {
            if (_map is { } again && time.GetUtcNow() - again.Item1 < Keep) return again.Item2;
            await using var scope = scopes.CreateAsyncScope();
            var map = await ReadAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            _map = new(time.GetUtcNow(), map);
            return map;
        }
        finally { _gate.Release(); }
    }

    private static async Task<Dictionary<Guid, Node>> ReadAsync(BastionDbContext db, CancellationToken ct)
    {
        var agents = new List<(Node Node, Guid? Wish, List<TopoAddress> Addresses, HashSet<string> Macs)>();
        await foreach (var a in db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.OfflineMonitoring, a.SiteId, Customer = a.Site == null ? (Guid?)null : a.Site.CustomerId, a.DependsOnId, a.HardwareJson, a.NetworkJson }).AsAsyncEnumerable().WithCancellation(ct))
        {
            var (hardware, old) = (Read<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web), Read<List<NetworkAdapterDto>>(a.NetworkJson, null) ?? []);
            var watched = new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, OfflineMonitoring = a.OfflineMonitoring }.Watched;
            agents.Add((new(a.Id, a.Hostname, false, a.Customer, a.SiteId, null, null, null, watched), a.DependsOnId, [.. TopologyBuilder.AddressesOf(hardware, old).Where(n => !n.Virtual)],
                [.. (hardware?.Adapters ?? []).Where(n => !TopologyBuilder.IsVirtual(n)).Select(n => n.Mac).Concat(old.Select(n => n.Mac)).OfType<string>().Where(m => m.Length > 0).Select(m => m.ToUpperInvariant().Replace('-', ':'))]));
        }
        var network = await db.NetworkDevices.AsNoTracking().Select(d => new { d.Id, d.Name, d.CustomerId, d.SiteId, MonitorSite = d.Monitor == null ? null : d.Monitor.SiteId, d.MonitorId, d.Ip, d.Host, d.Mac, d.Kind, Asked = (d.Ping || d.Snmp || d.Tr064) && d.OfflineMonitoring, d.DependsOnId }).ToListAsync(ct);
        var walks = await SwitchPorts.AllAsync(db, null, ct);

        // Alle Suchen bleiben am Standort: Dieselben Adressen gibt es überall.
        var byIp = new Dictionary<(Guid?, string), Guid>();
        foreach (var d in network) byIp.TryAdd((d.SiteId ?? d.MonitorSite, d.Ip ?? d.Host), d.Id);
        foreach (var a in agents) foreach (var ip in a.Addresses) byIp.TryAdd((a.Node.Site, ip.Ip), a.Node.Id);
        var gates = agents.Where(a => a.Node.Site is not null).GroupBy(a => a.Node.Site).ToDictionary(g => g.Key!.Value, g => g.SelectMany(a => a.Addresses).Where(a => a.Gateway is not null).GroupBy(a => a.Gateway!).OrderByDescending(x => x.Count()).Select(x => x.Key).ToList());
        var switches = network.Where(d => NetworkDeviceKinds.Find(d.Kind).Symbol == "switch").Select(d => d.Id).ToHashSet();
        var plugged = new Dictionary<(Guid?, string), (int Count, Guid Switch)>();
        foreach (var w in walks)
            if (switches.Contains(w.Device) && network.Find(d => d.Id == w.Device) is { } s)
                foreach (var p in w.Ports)
                    foreach (var mac in p.Macs)
                        if (!plugged.TryGetValue((s.SiteId ?? s.MonitorSite, mac), out var known) || p.Count < known.Count) plugged[(s.SiteId ?? s.MonitorSite, mac)] = (p.Count, s.Id);

        Guid? Router(Guid self, Guid? site, IEnumerable<string?> ways)
        {
            foreach (var ip in ways) if (ip is not null && byIp.TryGetValue((site, ip), out var id) && id != self) return id;
            return null;
        }
        var list = new Dictionary<Guid, Node>();
        foreach (var a in agents)
        {
            var site = a.Node.Site;
            Guid? found = null;
            if (site is not null)
            {
                var way = Router(a.Node.Id, site, a.Addresses.Select(x => x.Gateway));
                // Ein Router steckt auch an einem Switch, hängt aber nicht an ihm: Er ist der Weg nach draußen.
                if (way is not null) found = a.Macs.Select(m => plugged.GetValueOrDefault((site, m))).Where(p => p.Switch != Guid.Empty).OrderBy(p => p.Count).Select(p => (Guid?)p.Switch).FirstOrDefault() ?? way;
            }
            list[a.Node.Id] = a.Node with { Found = found, Parent = Chosen(a.Wish, found) };
        }
        foreach (var d in network)
        {
            var site = d.SiteId ?? d.MonitorSite;
            var (symbol, ip) = (NetworkDeviceKinds.Find(d.Kind).Symbol, d.Ip ?? d.Host);
            var known = site is { } s && gates.TryGetValue(s, out var ways) ? ways : [];
            Guid? found = symbol is "router" or "firewall" or "modem" || known.Contains(ip) ? null : Router(d.Id, site, known);
            if (found is not null && symbol != "switch" && d.Mac is { } mac && plugged.TryGetValue((site, mac.ToUpperInvariant().Replace('-', ':')), out var place)) found = place.Switch;
            list[d.Id] = new(d.Id, d.Name, true, d.CustomerId, site, d.MonitorId, Chosen(d.DependsOnId, found), found, d.Asked);
        }
        // Was es nicht mehr gibt, zählt nicht.
        foreach (var n in list.Values.Where(n => n.Parent is { } p && !list.ContainsKey(p)).ToList()) list[n.Id] = n with { Parent = n.Found };
        return list;
    }

    private static Guid? Chosen(Guid? wish, Guid? found) => wish is null ? found : wish == Nothing ? null : wish;

    /// <summary>Alles, woran ein Gerät hängt, das nächste zuerst.</summary>
    public static IEnumerable<Node> Above(IReadOnlyDictionary<Guid, Node> map, Guid device)
    {
        HashSet<Guid> seen = [device];
        for (var at = map.GetValueOrDefault(device)?.Parent; at is { } id && seen.Count <= MaxSteps && seen.Add(id) && map.TryGetValue(id, out var node); at = node.Parent) yield return node;
    }

    public async Task<Situation> NowAsync(BastionDbContext db, CancellationToken ct)
    {
        // Mehrere Stellen fragen kurz nacheinander: jede Meldung eines Agents, die Alarmseite, das Cockpit.
        if (_now is { } fresh && time.GetUtcNow() - fresh.Item1 < TimeSpan.FromSeconds(5)) return fresh.Item2;
        var situation = await LookAsync(db, ct);
        _now = new(time.GetUtcNow(), situation);
        return situation;
    }

    private async Task<Situation> LookAsync(BastionDbContext db, CancellationToken ct)
    {
        if (await db.Settings.Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct) == "off") return Situation.Calm;
        var map = await MapAsync(ct);
        if (map.Values.All(n => n.Parent is null)) return Situation.Calm;
        var agents = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.LastSeenUtc, a.ShutdownKind }).ToDictionaryAsync(a => a.Id, a => new Contact(tracker.IsConnected(a.Id), a.LastSeenUtc, a.ShutdownKind is ShutdownKind.Shutdown or ShutdownKind.Removed), ct);
        var network = await db.NetworkDevices.AsNoTracking().Select(d => new { d.Id, d.Online, d.LastSeenUtc }).ToDictionaryAsync(d => d.Id, d => new Contact(d.Online == true, d.LastSeenUtc, false, d.Online == false), ct);
        return Judge(map, id => agents.TryGetValue(id, out var a) ? a : network.GetValueOrDefault(id), await Checks.CheckService.MaintainedAsync(db, null, time.GetUtcNow(), ct));
    }

    /// <param name="Planned">Heruntergefahren oder der Agent wurde entfernt: Das ist kein Ausfall.</param>
    /// <param name="Measured">Nur bei Netzwerkgeräten: Das überwachende Gerät hat gemerkt, dass es nicht antwortet.</param>
    internal sealed record Contact(bool Up, DateTimeOffset? Seen, bool Planned = false, bool Measured = false);

    internal static Situation Judge(IReadOnlyDictionary<Guid, Node> map, Func<Guid, Contact?> contact, IReadOnlySet<Guid> maintained)
    {
        bool Seen(Node n) => n is { Network: true, Monitor: { } m } ? contact(m)?.Up == true : !n.Network;
        bool Up(Node n) => contact(n.Id)?.Up == true && Seen(n);
        var below = new Dictionary<Guid, List<Node>>();
        foreach (var n in map.Values) foreach (var up in Above(map, n.Id)) (below.TryGetValue(up.Id, out var list) ? list : below[up.Id] = []).Add(n);
        var (down, lost) = (new Dictionary<Guid, DateTimeOffset>(), new Dictionary<Guid, DateTimeOffset>());
        foreach (var (id, children) in below)
        {
            var parent = map[id];
            // Ist dahinter noch jemand da, liegt es nicht an diesem Gerät, höchstens an seinem Agent.
            if (!parent.Speaks && !maintained.Contains(id) || contact(id) is not { } state || children.Exists(Up)) continue;
            if (!parent.Network) { if (!state.Up && !state.Planned && state.Seen is { } since) down[id] = since; continue; }
            if (Seen(parent)) { if (state.Measured && state.Seen is { } since) down[id] = since; continue; }
            // Fehlen auf einmal mindestens zwei überwachte Geräte, ist es der gemeinsame Weg.
            var gone = children.Where(c => c is { Network: false, Speaks: true }).Select(c => contact(c.Id)).Where(c => c is { Planned: false, Seen: not null }).Select(c => c!.Seen!.Value).Order().ToList();
            if (gone.Count >= 2 && gone[^1] - gone[^2] < TimeSpan.FromMinutes(5)) down[id] = lost[id] = gone[^1];
        }
        var behind = new Dictionary<Guid, Blocked>();
        foreach (var n in map.Values)
            // Das äußerste zählt: Ist der Router weg, liegt es nicht am Switch.
            if (Above(map, n.Id).LastOrDefault(a => down.ContainsKey(a.Id)) is { } by) behind[n.Id] = new(by, down[by.Id]);
        foreach (var id in behind.Keys) lost.Remove(id);
        return new(behind, lost);
    }

    private static T? Read<T>(string? json, JsonSerializerOptions? options) where T : class
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException) { return null; }
    }
}
