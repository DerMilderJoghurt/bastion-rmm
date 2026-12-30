using Bastion.Server.Checks;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Kunde oder Standort, der sich scharfschalten und stilllegen lässt (ab 0.80.0).</summary>
public interface ICommissioned
{
    /// <summary>In Einrichtung: Checks laufen nicht und nichts löst einen Alarm aus. Vorgabe ist scharfgeschaltet.</summary>
    bool InSetup { get; set; }
    /// <summary>Seit wann, null = seit der Anlage.</summary>
    DateTimeOffset? SetupUtc { get; set; }
    string? SetupBy { get; set; }
}

/// <summary>
/// Inbetriebnahme (ab 0.80.0). Ein Kunde ist scharfgeschaltet oder in Einrichtung, ein Standort ebenso. Ist der Kunde in Einrichtung, sind es alle seine Standorte.
/// An den Checks selbst ändert das nichts, deshalb laufen nach dem Scharfschalten genau die wieder, die vorher eingeschaltet waren.
/// </summary>
public sealed class Commissioning(CheckService checks, TimeProvider time)
{
    public const string Label = "In Einrichtung";
    /// <summary>Warum ein Alarm zu Ende ging, siehe <see cref="CheckAlarmEntity.EndReason"/>.</summary>
    public const string EndReason = "setup";

    /// <summary>Standorte, die selbst oder über ihren Kunden in Einrichtung sind.</summary>
    public static async Task<HashSet<Guid>> SitesAsync(BastionDbContext db, CancellationToken ct)
        => [.. await db.Sites.AsNoTracking().Where(s => s.InSetup || s.Customer!.InSetup).Select(s => s.Id).ToListAsync(ct)];

    /// <summary>Geräte und Netzwerkgeräte in Einrichtung.</summary>
    /// <param name="devices">Nur diese, null = alle.</param>
    public static async Task<HashSet<Guid>> DevicesAsync(BastionDbContext db, IReadOnlyCollection<Guid>? devices, CancellationToken ct)
    {
        var agents = db.Agents.Where(a => a.Site!.InSetup || a.Site.Customer!.InSetup).Select(a => a.Id);
        var networks = db.NetworkDevices.Where(d => d.Customer!.InSetup || d.Site != null && d.Site.InSetup).Select(d => d.Id);
        var tenants = db.M365Tenants.Where(t => t.Customer!.InSetup).Select(t => t.Id);
        if (devices is not null) (agents, networks, tenants) = (agents.Where(id => devices.Contains(id)), networks.Where(id => devices.Contains(id)), tenants.Where(id => devices.Contains(id)));
        return [.. await agents.ToListAsync(ct), .. await networks.ToListAsync(ct), .. await tenants.ToListAsync(ct)];
    }

    /// <summary>Wo die Einrichtung herkommt, für den Hinweis am Gerät. null = scharfgeschaltet.</summary>
    public static string? Origin(SiteEntity? site, CustomerEntity? customer)
        => customer?.InSetup == true ? $"Der Kunde „{customer.Name}“ ist in Einrichtung. Checks laufen nicht und es gibt keine Alarme."
            : site?.InSetup == true ? $"Der Standort „{site.Name}“ ist in Einrichtung. Checks laufen nicht und es gibt keine Alarme." : null;

    /// <param name="Inactive">Checks, die gerade nicht laufen.</param>
    /// <param name="Ready">Davon die, die mit dem Scharfschalten wieder laufen.</param>
    public sealed record Numbers(int Devices, int Inactive, int Ready);

    private static (IQueryable<AgentEntity> Agents, IQueryable<NetworkDeviceEntity> Networks) Of(BastionDbContext db, Guid customer, Guid? site)
        => (db.Agents.Where(a => a.Site!.CustomerId == customer && (site == null || a.SiteId == site) && a.RemovalRequestedUtc == null), db.NetworkDevices.Where(d => d.CustomerId == customer && (site == null || d.SiteId == site)));

    /// <param name="site">null = der ganze Kunde.</param>
    public async Task<Numbers> CountAsync(BastionDbContext db, Guid customer, Guid? site, CancellationToken ct)
    {
        var (agents, networks) = Of(db, customer, site);
        var own = await checks.ForAsync(db, agents, ct);
        var more = await checks.ForNetworkAsync(db, networks, ct);
        // Ein Microsoft 365 hängt am Kunden, nicht an einem Standort.
        var cloud = site is not null ? [] : (await checks.ForTenantsAsync(db, db.M365Tenants.Where(t => t.CustomerId == customer), ct)).Values.SelectMany(c => c).ToList();
        var all = own.Values.SelectMany(c => c).Concat(more.Values.SelectMany(n => n.Checks)).Concat(cloud).Where(c => !c.Removed).ToList();
        // Bleibt eine andere Ebene in Einrichtung, laufen ihre Checks auch danach nicht.
        var above = site is not null && await db.Customers.AnyAsync(c => c.Id == customer && c.InSetup, ct);
        var below = site is null ? (await db.Sites.Where(s => s.CustomerId == customer && s.InSetup).Select(s => s.Id).ToListAsync(ct)).ToHashSet() : [];
        var stay = below.Count == 0 ? [] : (await agents.Where(a => below.Contains(a.SiteId!.Value)).Select(a => a.Id).Concat(networks.Where(d => d.SiteId != null && below.Contains(d.SiteId.Value)).Select(d => d.Id)).ToListAsync(ct)).ToHashSet();
        var ready = above ? 0 : own.Where(d => !stay.Contains(d.Key)).SelectMany(d => d.Value).Concat(more.Where(d => !stay.Contains(d.Key)).SelectMany(d => d.Value.Checks)).Concat(cloud).Count(c => c is { Removed: false, Enabled: true, Setup: true, Problem: null });
        return new(own.Count + more.Count, all.Count(c => !c.Enabled || c.Setup), ready);
    }

    /// <summary>Schaltet scharf oder legt still.</summary>
    /// <param name="site">null = der Kunde selbst.</param>
    /// <returns>So viele offene Alarme wurden dabei geschlossen. null = es war schon so.</returns>
    public async Task<int?> SetAsync(BastionDbContext db, ICommissioned place, Guid customer, Guid? site, bool armed, string by, CancellationToken ct)
    {
        if (place.InSetup == !armed) return null;
        var now = time.GetUtcNow();
        (place.InSetup, place.SetupUtc, place.SetupBy) = (!armed, now, by);
        await db.SaveChangesAsync(ct);
        var (agents, networks) = Of(db, customer, site);
        var ids = (await agents.Select(a => a.Id).Concat(networks.Select(d => d.Id)).ToListAsync(ct)).ToHashSet();
        if (site is null) ids.UnionWith(await db.M365Tenants.Where(t => t.CustomerId == customer).Select(t => t.Id).ToListAsync(ct));
        var closed = 0;
        if (!armed)
        {
            closed = await db.CheckAlarms.Where(a => a.EndedUtc == null && ids.Contains(a.DeviceId)).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now).SetProperty(a => a.EndReason, EndReason), ct);
            closed += await db.JobAlarms.Where(a => a.EndedUtc == null && ids.Contains(a.AgentId)).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now).SetProperty(a => a.EndReason, EndReason), ct);
        }
        else
        {
            // Ein neuer Anfang: Was vor dem Stilllegen schlecht war, soll nicht als alte Störung weiterlaufen, sondern neu gemeldet werden, wenn es noch so ist.
            ids.ExceptWith(await DevicesAsync(db, ids, ct));
            await db.CheckStates.Where(s => ids.Contains(s.DeviceId)).ExecuteDeleteAsync(ct);
        }
        await checks.RefreshAsync(db, ct);
        return closed;
    }
}
