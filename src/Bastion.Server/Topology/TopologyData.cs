using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Geo;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Topology;

/// <summary>Was die Seite „Topologie“ über ein Gerät zeigt.</summary>
/// <param name="Facts">Zeilen der Leiste rechts, in dieser Reihenfolge.</param>
public sealed record TopoDevice(Guid Id, string Name, string Os, bool Online, string State, DeviceIcon Look, string Href, bool Net, string? Mac, string? Site, string Platform, IReadOnlyList<string> Acts, NetworkDeviceLink? Link, IReadOnlyList<string[]> Facts);

public sealed record TopoCustomer(string Key, Guid? Id, string Name, bool CanAdopt, IReadOnlyList<TopoSite> Sites);
/// <param name="Lines">Öffentliche IP → ungefährer Ort.</param>
/// <param name="Scans">Kennung des Geräts → wann es zuletzt gescannt hat.</param>
public sealed record TopoView(IReadOnlyList<TopoCustomer> Customers, IReadOnlyDictionary<Guid, TopoDevice> Devices, IReadOnlyDictionary<string, string> Lines, IReadOnlyDictionary<Guid, DateTimeOffset> Scans, IReadOnlyDictionary<string, int[]> Moves);

public static class TopologyData
{
    public static async Task<TopoView> LoadAsync(BastionDbContext db, EffectiveAccess access, Guid? customerId, bool scans, GeoData geo, AgentConnectionTracker tracker, OfflineSettings offline, RustDesk.RustDeskService rustDesk, Remote.RemoteRules rules, Guid? userId, CancellationToken ct)
    {
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site), access, Permissions.DevicesViewTopology)
            .Where(a => a.RemovalRequestedUtc == null && (customerId == null || a.Site != null && a.Site.CustomerId == customerId)).ToListAsync(ct);
        var network = await NetworkDeviceLink.WithDetails(NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access)).Where(d => customerId == null || d.CustomerId == customerId).ToListAsync(ct);
        var customerIds = agents.Where(a => a.Site != null).Select(a => a.Site!.CustomerId).Concat(network.Select(d => d.CustomerId)).ToHashSet();
        var customers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Where(s => customerIds.Contains(s.CustomerId)).OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name).ToListAsync(ct);
        var usable = await rustDesk.UsableAsync(db, ct);
        var locks = await rules.ResolveAsync(db, agents, ct);
        var networkLocks = await rules.NetworkLocksAsync(db, network, ct);
        var now = DateTimeOffset.UtcNow;

        var places = await SwitchPorts.PlacesAsync(db, network, ct);
        string? PlaceOf(string? mac) => mac is null ? null : places.GetValueOrDefault(mac.ToUpperInvariant().Replace('-', ':'));
        var devices = new Dictionary<Guid, TopoDevice>();
        var nodes = new List<(Guid? Customer, TopoNode Node)>();
        var macs = new Dictionary<string, Guid>();
        foreach (var a in agents)
        {
            var hardware = Read<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web);
            var old = Read<List<NetworkAdapterDto>>(a.NetworkJson, null) ?? [];
            var view = DeviceOverview.From(a, hardware, old);
            var online = tracker.IsConnected(a.Id);
            var nic = hardware?.Adapters?.FirstOrDefault(n => view.PrivateIp is not null && n.Addresses.Contains(view.PrivateIp));
            foreach (var mac in (hardware?.Adapters ?? []).Select(n => n.Mac).Concat(old.Select(n => (string?)n.Mac))) if (mac is { Length: > 0 }) macs.TryAdd(mac.ToUpperInvariant(), a.Id);
            devices[a.Id] = new(a.Id, a.Hostname, a.OsDescription, online, DeviceState.For(a, online, false, now, offline.Current).Label, NetworkDeviceKinds.ForAgent(a).View, $"/devices/{a.Id}", false, view.Mac, a.SiteId?.ToString(), a.OsPlatform,
                Pages.IndexModel.ActsFor(access, a.Site?.CustomerId, a, locks[a.Id], usable.Contains(a.Id)), null,
                Facts(("Betriebssystem", a.OsDescription), ("Netzwerkkarte", nic is null ? null : nic.SpeedBps > 0 ? $"{nic.Name}, {Speed(nic.SpeedBps)}" : nic.Name), ("IP-Adresse", view.PrivateIp), ("MAC", view.Mac), ("Switch-Port", PlaceOf(view.Mac)), ("Gateway", view.Gateway), ("DNS", view.DnsServers), ("Öffentliche IP", view.PublicIp)));
            nodes.Add((a.Site?.CustomerId, new(a.Id, a.SiteId, true, online, a.IsNotebook, view.PublicIp, view.Mac, TopologyBuilder.AddressesOf(hardware, old))));
        }

        var siteOf = agents.ToDictionary(a => a.Id, a => a.SiteId);
        foreach (var d in network)
        {
            var link = NetworkDeviceLink.For(d, access, tracker, networkLocks[d.Id]);
            var kind = NetworkDeviceKinds.Find(d.Kind);
            var online = d.Online == true && link.MonitorOnline;
            var ip = d.Ip ?? d.Host;
            devices[d.Id] = new(d.Id, d.Name, kind.Label, online, online ? "Online" : d.Online == false ? "Offline" : "Unbekannt", kind.View, NetworkDeviceLink.HrefOf(d.Id), true, d.Mac, d.SiteId?.ToString(), NetworkDeviceKinds.Platform, link.Acts, link,
                Facts(("Kategorie", kind.Label), ("IP-Adresse", ip), ("MAC", d.Mac), ("Switch-Port", PlaceOf(d.Mac)), ("Hersteller", MacVendors.Find(d.Mac)), ("Überwacht von", link.MonitorName), ("Antwortzeit", d.PingMs is { } ms && online ? $"{ms:0.#} ms" : null)));
            nodes.Add((d.CustomerId, new(d.Id, d.SiteId ?? Near(d, siteOf, sites), false, online, false, null, d.Mac, [new(ip, 0, null, false, "")], kind.Symbol is "router" or "firewall")));
        }

        var (finds, scanned) = scans ? await FindsAsync(db, access, agents, network, macs, ct) : ([], []);
        var result = new List<TopoCustomer>();
        foreach (var c in customers)
        {
            var theirs = nodes.Where(n => n.Customer == c.Id).Select(n => n.Node).ToList();
            var list = new List<TopoSite>();
            foreach (var s in sites.Where(s => s.CustomerId == c.Id))
                if (theirs.Where(n => n.Site == s.Id).ToList() is { Count: > 0 } here) list.AddRange(TopologyBuilder.Sites(s.Id, s.Id.ToString("N"), s.Name, here, finds.GetValueOrDefault(s.Id) ?? []));
            if (theirs.Where(n => n.Site is null || !sites.Exists(s => s.Id == n.Site)).ToList() is { Count: > 0 } none) list.AddRange(TopologyBuilder.Sites(null, c.Id.ToString("N"), "Ohne Standort", none, []));
            result.Add(new(c.Id.ToString("N"), c.Id, c.Name, access.Has(Permissions.DevicesEditNetcreate, c.Id), [.. list.OrderBy(s => s.Away)]));
        }
        // Noch keinem Kunden zugeordnet: Wer über denselben Anschluss kommt, steht zusammen.
        var loose = nodes.Where(n => n.Customer is null).Select(n => n.Node).GroupBy(n => n.PublicIp).OrderBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g => TopologyBuilder.Sites(null, "x" + g.Key, "Nicht zugeordnet", [.. g], [])).ToList();
        if (loose.Count > 0) result.Add(new("x", null, "Noch ohne Kunde", false, loose));

        var lines = result.SelectMany(c => c.Sites).Select(s => s.Line).OfType<string>().Distinct().ToDictionary(ip => ip, ip => geo.Rules.Ip ? geo.OfIp(ip)?.Place ?? "" : "");
        var moves = userId is { } uid ? TopologyMoves.Parse(await db.Users.Where(u => u.Id == uid).Select(u => u.TopologyJson).FirstOrDefaultAsync(ct)).GetValueOrDefault(customerId?.ToString("N") ?? "all") : null;
        return new(result, devices, lines, scanned, moves ?? []);
    }

    private static List<string[]> Facts(params (string Name, string? Value)[] all) => [.. all.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new[] { f.Name, f.Value! })];
    private static T? Read<T>(string? json, JsonSerializerOptions? options) where T : class { try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, options); } catch (JsonException) { return null; } }
    internal static string Speed(long bps) => (bps >= 1_000_000_000 ? $"{bps / 1e9:0.#} GBit/s" : $"{bps / 1e6:0.#} MBit/s").Replace('.', ',');

    /// <summary>Ein Netzwerkgerät ohne Standort steht dort, wo das überwachende Gerät steht, sonst am Hauptsitz.</summary>
    private static Guid? Near(NetworkDeviceEntity d, Dictionary<Guid, Guid?> siteOf, List<SiteEntity> sites)
    {
        var theirs = sites.Where(s => s.CustomerId == d.CustomerId).ToList();
        return d.MonitorId is { } m && siteOf.GetValueOrDefault(m) is { } near && theirs.Exists(s => s.Id == near) ? near : theirs.FirstOrDefault()?.Id;
    }

    /// <summary>Was die gespeicherten Netzwerkscans gefunden haben und Bastion noch nicht kennt, je Standort.</summary>
    private static async Task<(Dictionary<Guid, List<TopoFind>>, Dictionary<Guid, DateTimeOffset>)> FindsAsync(BastionDbContext db, EffectiveAccess access, List<AgentEntity> agents, List<NetworkDeviceEntity> network, Dictionary<string, Guid> macs, CancellationToken ct)
    {
        var allowed = agents.Where(a => a.Site is not null && access.Has(Permissions.VpnNetworkScan, a.Site.CustomerId)).ToDictionary(a => a.Id);
        var ids = allowed.Keys.ToList();
        var rows = await db.AgentSnapshots.AsNoTracking().Where(s => ids.Contains(s.AgentId) && s.Kind == AgentActions.NetScan).Select(s => new { s.AgentId, s.DataJson }).ToListAsync(ct);
        var result = new Dictionary<Guid, List<TopoFind>>();
        var at = new Dictionary<Guid, DateTimeOffset>();
        foreach (var (agent, scan) in rows.Select(r => (Agent: allowed[r.AgentId], Scan: Read<StoredScan>(r.DataJson, null)?.Scan)).Where(x => x.Scan?.FinishedUtc is not null).OrderByDescending(x => x.Scan!.FinishedUtc))
        {
            at[agent.Id] = scan!.FinishedUtc!.Value;
            var site = agent.SiteId!.Value;
            var list = result.TryGetValue(site, out var l) ? l : result[site] = [];
            var theirs = network.Where(d => d.CustomerId == agent.Site!.CustomerId).ToList();
            foreach (var h in scan.Hosts)
            {
                if (h.Self || h.Mac is not null && (macs.ContainsKey(h.Mac) || theirs.Exists(d => string.Equals(d.Mac, h.Mac, StringComparison.OrdinalIgnoreCase))) || theirs.Exists(d => (d.Ip ?? d.Host) == h.Ip)
                    || list.Exists(f => f.Ip == h.Ip || h.Mac is not null && f.Mac == h.Mac && !f.Gateway)) continue;
                var vendor = MacVendors.Find(h.Mac);
                var kind = NetworkScans.Kind(h, vendor);
                var web = h.Ports.Contains(443) ? (443, "https") : h.Ports.Contains(80) ? (80, "http") : ((int, string)?)null;
                list.Add(new(h.Ip, h.Name?.Split('.')[0], h.Mac, vendor, kind, NetworkDeviceKinds.FromScan(kind), agent.Id, web?.Item1, web?.Item2, h.Gateway));
            }
        }
        // Die Adressen der Geräte mit Agent sind auch ohne MAC bekannt.
        foreach (var (site, list) in result)
        {
            var own = agents.Where(a => a.SiteId == site).SelectMany(a => TopologyBuilder.AddressesOf(Read<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web), Read<List<NetworkAdapterDto>>(a.NetworkJson, null) ?? [])).Select(a => a.Ip).ToHashSet();
            list.RemoveAll(f => f.Mac is null && own.Contains(f.Ip));
        }
        return (result, at);
    }
}

/// <summary>Von Hand verschobene Kästen je Benutzer: Ansicht (Kunde oder „all“) → Kasten → Versatz in Bildpunkten.</summary>
public static class TopologyMoves
{
    private const int MaxViews = 100, MaxNodes = 400, MaxShift = 20000;
    /// <param name="Moves">null oder leer = alles wieder an seinen Platz.</param>
    public sealed record Request(string? View, Dictionary<string, int[]>? Moves);

    public static Dictionary<string, Dictionary<string, int[]>> Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int[]>>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    internal static string? Set(string? json, string view, Dictionary<string, int[]>? moves)
    {
        var all = Parse(json);
        all.Remove(view);
        var clean = (moves ?? []).Where(m => m.Key.Length is > 0 and <= 160 && m.Value is { Length: 2 } && m.Value is not [0, 0]).Take(MaxNodes).ToDictionary(m => m.Key, m => m.Value.Select(v => Math.Clamp(v, -MaxShift, MaxShift)).ToArray());
        if (clean.Count > 0 && all.Count < MaxViews) all[view] = clean;
        return all.Count == 0 ? null : JsonSerializer.Serialize(all);
    }

    public static void MapTopology(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/topology", async (Guid? customer, bool? scans, UserAccess users, BastionDbContext db, GeoData geo, AgentConnectionTracker tracker, OfflineSettings offline, RustDesk.RustDeskService rustDesk, Remote.RemoteRules rules, CancellationToken ct) =>
        {
            var access = await users.GetAsync(ct);
            return access.HasAny(Permissions.DevicesViewTopology) ? Results.Json(await TopologyData.LoadAsync(db, access, customer, scans == true, geo, tracker, offline, rustDesk, rules, users.UserId, ct)) : Results.Forbid();
        }).RequireAuthorization();

        app.MapPost("/api/me/topology", async (Request req, HttpContext http, IAntiforgery antiforgery, UserAccess users, BastionDbContext db, CancellationToken ct) =>
        {
            try { await antiforgery.ValidateRequestAsync(http); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            if (req.View != "all" && !Guid.TryParseExact(req.View, "N", out _)) return Results.BadRequest();
            if (users.UserId is not { } uid || await db.Users.FirstOrDefaultAsync(u => u.Id == uid, ct) is not { } user) return Results.Unauthorized();
            user.TopologyJson = Set(user.TopologyJson, req.View!, req.Moves);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization();
    }
}
