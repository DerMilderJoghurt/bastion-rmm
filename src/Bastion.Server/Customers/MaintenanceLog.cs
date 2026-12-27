using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Merkt sich, wann etwas in Wartung war (ab 0.76.0): Fehlt ein Gerät in dieser Zeit, ist das kein Ausfall.</summary>
public static class MaintenanceLog
{
    public readonly record struct Span(DateTimeOffset Start, DateTimeOffset End);

    /// <summary>Bei jeder Änderung an der Wartung von Kunde, Standort oder Gerät.</summary>
    /// <param name="until">Geplantes Ende, null = die Wartung ist vorbei.</param>
    public static async Task RecordAsync(BastionDbContext db, MaintenanceWindows.Target target, DateTimeOffset? until, DateTimeOffset now, CancellationToken ct)
    {
        Guid? Is(MaintenanceWindows.Level level) => target.Level == level ? target.Id : null;
        MaintenancePeriodEntity fresh = new() { StartUtc = now, AgentId = Is(MaintenanceWindows.Level.Agent), NetworkDeviceId = Is(MaintenanceWindows.Level.Network), SiteId = Is(MaintenanceWindows.Level.Site), CustomerId = Is(MaintenanceWindows.Level.Customer) };
        await db.MaintenancePeriods.Where(p => p.EndUtc > now && (p.AgentId != null && p.AgentId == fresh.AgentId || p.NetworkDeviceId != null && p.NetworkDeviceId == fresh.NetworkDeviceId || p.SiteId != null && p.SiteId == fresh.SiteId || p.CustomerId != null && p.CustomerId == fresh.CustomerId))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.EndUtc, now), ct);
        if (until is not { } end) return;
        fresh.EndUtc = end;
        db.MaintenancePeriods.Add(fresh);
    }

    /// <summary>Wartungen je Gerät ab einem Zeitpunkt, auch vom Standort und Kunden geerbte. Maßgeblich ist, wohin das Gerät heute gehört.</summary>
    public static async Task<ILookup<Guid, Span>> ForAsync(BastionDbContext db, IQueryable<AgentEntity> agents, DateTimeOffset from, CancellationToken ct)
    {
        var periods = await db.MaintenancePeriods.AsNoTracking().Where(p => p.EndUtc > from && p.EndUtc > p.StartUtc).OrderBy(p => p.StartUtc).ToListAsync(ct);
        if (periods.Count == 0) return Array.Empty<Guid>().ToLookup(x => x, _ => default(Span));
        var by = periods.ToLookup(p => (p.AgentId ?? p.NetworkDeviceId ?? p.SiteId ?? p.CustomerId)!.Value, p => new Span(p.StartUtc, p.EndUtc));
        return (await agents.AsNoTracking().Select(a => new { a.Id, a.SiteId, CustomerId = a.Site == null ? (Guid?)null : a.Site.CustomerId }).ToListAsync(ct))
            .SelectMany(a => by[a.Id].Concat(a.SiteId is { } site ? by[site] : []).Concat(a.CustomerId is { } customer ? by[customer] : []).Select(p => (a.Id, p))).ToLookup(x => x.Id, x => x.p);
    }

    /// <summary>War das Gerät zu diesem Zeitpunkt in Wartung?</summary>
    public static Task<bool> CoversAsync(BastionDbContext db, Guid device, Guid? site, Guid? customer, DateTimeOffset at, CancellationToken ct)
        => db.MaintenancePeriods.AnyAsync(p => p.StartUtc <= at && p.EndUtc >= at && (p.AgentId == device || p.NetworkDeviceId == device || site != null && p.SiteId == site || customer != null && p.CustomerId == customer), ct);

    /// <summary>Ohne Überschneidungen, nach Beginn sortiert.</summary>
    public static List<Span> Merge(IEnumerable<Span> spans)
    {
        List<Span> list = [];
        foreach (var s in spans.Where(s => s.End > s.Start).OrderBy(s => s.Start))
            if (list.Count > 0 && s.Start <= list[^1].End) { if (s.End > list[^1].End) list[^1] = list[^1] with { End = s.End }; }
            else list.Add(s);
        return list;
    }
}
