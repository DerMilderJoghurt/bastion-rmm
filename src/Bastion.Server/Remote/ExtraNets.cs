using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Weitere Netze für das VPN ins Agent-Netzwerk (ab 0.80.0). Kunde, Standort und Gerät werden zusammengezählt, jedes Netz gilt einmal.
/// Was von oben kommt, lässt sich darunter ausschalten, der Eintrag oben bleibt dabei stehen.
/// </summary>
public static class ExtraNets
{
    public const string Customer = "customer", Site = "site", Device = "device";

    /// <param name="From">Ebene des Eintrags. Bei mehreren gleichen die unterste.</param>
    /// <param name="Source">Name des Kunden oder Standorts.</param>
    /// <param name="OffAt">Ebene, auf der es ausgeschaltet ist, null = gilt.</param>
    public sealed record Net(string Cidr, string Description, string From, string Source, string? OffAt)
    {
        public bool On => OffAt is null;
    }

    /// <summary>Kunde, Standort und Gerät, die über einer Stelle stehen, samt ihr selbst.</summary>
    public sealed record Place(string Scope, Guid Id, string Name, Guid? CustomerId, string CustomerName, Guid? SiteId, string SiteName, Guid? AgentId, AuditTarget Audit);

    public static async Task<Place?> FindAsync(BastionDbContext db, string scope, Guid id, CancellationToken ct) => scope switch
    {
        Customer when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => new(scope, id, c.Name, c.Id, c.Name, null, "", null, c),
        Site when await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => new(scope, id, s.Name, s.CustomerId, s.Customer!.Name, s.Id, s.Name, null, s),
        Device when await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).FirstOrDefaultAsync(a => a.Id == id, ct) is { } a
            => new(scope, id, a.Hostname, a.Site?.CustomerId, a.Site?.Customer?.Name ?? "", a.SiteId, a.Site?.Name ?? "", a.Id, a),
        _ => null,
    };

    public static async Task<IReadOnlyList<Net>> ForAsync(BastionDbContext db, Place place, CancellationToken ct)
    {
        var rows = await db.ExtraNetworks.AsNoTracking().Where(n => place.CustomerId != null && n.CustomerId == place.CustomerId || place.SiteId != null && n.SiteId == place.SiteId || place.AgentId != null && n.AgentId == place.AgentId)
            .OrderBy(n => n.CreatedUtc).ThenBy(n => n.Net).ToListAsync(ct);
        return Resolve(rows, place.CustomerName, place.SiteName);
    }

    /// <param name="rows">Einträge vom Kunden, einem seiner Standorte und einem Gerät darin.</param>
    internal static IReadOnlyList<Net> Resolve(IEnumerable<ExtraNetworkEntity> rows, string customer = "", string site = "")
    {
        var nets = new Dictionary<string, Net>();
        foreach (var level in rows.GroupBy(LevelOf).OrderBy(g => g.Key))
            foreach (var row in level)
                if (!row.Off) nets[row.Net] = new(row.Net, row.Description, ScopeOf(row), level.Key switch { 0 => customer, 1 => site, _ => "" }, null);
                else if (nets.TryGetValue(row.Net, out var above)) nets[row.Net] = above with { OffAt = above.OffAt ?? ScopeOf(row) };
        return [.. nets.Values];
    }

    private static int LevelOf(ExtraNetworkEntity n) => n.CustomerId is not null ? 0 : n.SiteId is not null ? 1 : 2;
    private static string ScopeOf(ExtraNetworkEntity n) => n.CustomerId is not null ? Customer : n.SiteId is not null ? Site : Device;

    public static IQueryable<ExtraNetworkEntity> Own(BastionDbContext db, Place place) => place.Scope switch
    {
        Customer => db.ExtraNetworks.Where(n => n.CustomerId == place.Id),
        Site => db.ExtraNetworks.Where(n => n.SiteId == place.Id),
        _ => db.ExtraNetworks.Where(n => n.AgentId == place.Id),
    };

    public static ExtraNetworkEntity Entry(Place place, string net, string description, bool off, string by, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), CustomerId = place.Scope == Customer ? place.Id : null, SiteId = place.Scope == Site ? place.Id : null, AgentId = place.Scope == Device ? place.Id : null,
        Net = net, Description = description, Off = off, By = by, CreatedUtc = now,
    };

    /// <summary>Name der ersten Stelle, an der mit den neuen Einträgen mehr als <see cref="ExtraNetworks.Max"/> Netze gelten würden. Der Kunde sieht sonst nicht, dass ein Gerät voll ist.</summary>
    public static async Task<string?> FullAsync(BastionDbContext db, Place place, IReadOnlyList<ExtraNetworkEntity> added, CancellationToken ct)
    {
        var sites = place.CustomerId is null ? [] : await db.Sites.AsNoTracking().Where(s => s.CustomerId == place.CustomerId && (place.SiteId == null || s.Id == place.SiteId)).Select(s => new { s.Id, s.Name }).ToListAsync(ct);
        var ids = sites.ConvertAll(s => s.Id);
        var rows = (await db.ExtraNetworks.AsNoTracking().Where(n => n.CustomerId == place.CustomerId && n.CustomerId != null || n.SiteId != null && ids.Contains(n.SiteId.Value)
            || n.AgentId != null && (n.AgentId == place.AgentId || place.AgentId == null && db.Agents.Any(a => a.Id == n.AgentId && a.SiteId != null && ids.Contains(a.SiteId.Value)))).ToListAsync(ct)).Concat(added).ToList();
        var agents = rows.Where(r => r.AgentId is not null).Select(r => r.AgentId!.Value).Distinct().ToList();
        var devices = await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id)).Select(a => new { a.Id, a.Hostname, a.SiteId }).ToListAsync(ct);
        bool Full(Guid? site, Guid? agent) => Resolve(rows.Where(r => r.CustomerId is not null || r.SiteId is not null && r.SiteId == site || r.AgentId is not null && r.AgentId == agent)).Count(n => n.On) > ExtraNetworks.Max;
        if (Full(null, null)) return place.CustomerName;
        return sites.FirstOrDefault(s => Full(s.Id, null))?.Name ?? devices.FirstOrDefault(d => Full(d.SiteId, d.Id))?.Hostname;
    }

    /// <summary>
    /// Was der Agent zulassen soll. Der Browser nennt die gewählten Netze: eigene des Geräts mit =, das prüft der Agent, weitere mit +. Die müssen
    /// hier eingetragen und eingeschaltet sein.
    /// </summary>
    /// <param name="chosen">null = alle.</param>
    /// <returns>null, wenn ein Netz dabei ist, das hier nicht gilt.</returns>
    internal static string? Scope(string? chosen, IReadOnlyList<Net> nets)
    {
        var on = nets.Where(n => n.On).Select(n => n.Cidr).ToHashSet();
        if (chosen is null) return on.Count == 0 ? RemoteNetProtocol.ScopeNetwork : $"{RemoteNetProtocol.ScopeNetworks}{RemoteNetProtocol.Own},{string.Join(',', on.Select(n => RemoteNetProtocol.Extra + n))}";
        var parts = chosen.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
        if (parts.Count is 0 or > 64) return null;
        foreach (var part in parts)
            if (!(part[0] == RemoteNetProtocol.Own && (part.Length == 1 || System.Net.IPNetwork.TryParse(part[1..], out _)) || part[0] == RemoteNetProtocol.Extra && on.Contains(part[1..]))) return null;
        return RemoteNetProtocol.ScopeNetworks + string.Join(',', parts);
    }

    /// <summary>Die eingetragenen Netze aus einem Auftrag an den Agent.</summary>
    internal static IReadOnlyList<string> In(string? scope)
        => scope?.StartsWith(RemoteNetProtocol.ScopeNetworks, StringComparison.Ordinal) != true ? [] : scope[RemoteNetProtocol.ScopeNetworks.Length..].Split(',').Where(p => p.Length > 1 && p[0] == RemoteNetProtocol.Extra).Select(p => p[1..]).ToList();

    /// <summary>Eingetragenes Netz, in dem eine Adresse liegt.</summary>
    internal static string? Containing(string host, IReadOnlyList<Net> nets)
        => System.Net.IPAddress.TryParse(host, out var ip) ? nets.Where(n => n.On && ExtraNetworks.Read(n.Cidr)?.ContainsHost(ip) == true).Select(n => n.Cidr).FirstOrDefault() : null;

    public static bool Supported(AgentEntity agent) => AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ExtraNetsMinVersion);
}
