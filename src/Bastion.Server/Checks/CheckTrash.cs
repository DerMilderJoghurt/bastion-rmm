using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>
/// Papierkorb für gelöschte Checks (ab 0.79.0). Eigene und abgekoppelte bleiben mit allen Einstellungen liegen, bis sie jemand endgültig löscht, ohne zeitliche Grenze. Alle
/// anderen Abfragen sehen sie nicht mehr (Filter in <see cref="BastionDbContext"/>), damit messen sie auch nichts und lösen keinen Alarm aus. Ein Check aus einem Paket bleibt im
/// Paket und wird am Gerät nur ausgelassen. Ihre Messungen altern nach der eingestellten Aufbewahrung.
/// </summary>
public static class CheckTrash
{
    public const string Own = "own", Detached = "detached", Auto = "auto", Package = "package";

    /// <param name="Origin">Woher der Check kam, siehe <see cref="Own"/> bis <see cref="Package"/>.</param>
    /// <param name="From">Name des Pakets.</param>
    /// <param name="Device">Nur in der Liste für alle Geräte.</param>
    public sealed record Row(Guid Id, [property: AsIs] string Name, [property: AsIs] string Sensor, string SensorTitle, [property: AsIs] string? Address, string Every, [property: AsIs] string Origin, [property: AsIs] string? From, DateTimeOffset? At, [property: AsIs] string? By, Place? Device = null);

    /// <param name="Net">Netzwerkgerät.</param>
    /// <param name="Cloud">Microsoft 365 eines Kunden.</param>
    public sealed record Place(Guid Id, [property: AsIs] string Name, [property: AsIs] string? Customer, bool Net, bool Cloud = false);

    /// <summary>Eigene, abgekoppelte und automatische Checks eines Geräts oder Netzwerkgeräts im Papierkorb.</summary>
    public static IQueryable<CheckEntity> Of(BastionDbContext db, Guid device) => db.Checks.IgnoreQueryFilters().Where(c => c.DeletedUtc != null && (c.AgentId == device || c.NetworkDeviceId == device || c.M365TenantId == device));

    /// <summary>
    /// Checks aus Paketen, die am Gerät fehlen. Gibt es zu einem einen abgekoppelten, egal ob er läuft oder selbst im Papierkorb liegt, steht nur der da: Zurück ans Paket kommt
    /// man mit ihm über „Wieder mit Paket verknüpfen“.
    /// </summary>
    /// <param name="own">Eigene Checks des Geräts im Papierkorb.</param>
    internal static IEnumerable<DeviceCheck> LeftOut(IReadOnlyList<DeviceCheck> all, IEnumerable<CheckEntity> own)
    {
        var detached = all.Select(c => c.Check).Concat(own).Select(c => c.DetachedCheckId).OfType<Guid>().ToHashSet();
        return all.Where(c => c.Removed && !detached.Contains(c.Check.Id));
    }

    public static async Task<List<DeviceCheck>> LeftOutAsync(BastionDbContext db, Guid device, IReadOnlyList<DeviceCheck> all, CancellationToken ct)
        => all.Any(c => c.Removed) ? [.. LeftOut(all, await Of(db, device).AsNoTracking().ToListAsync(ct))] : [];

    /// <summary>So viele Einträge hat der Papierkorb eines Geräts.</summary>
    public static async Task<int> CountAsync(BastionDbContext db, Guid device, IReadOnlyList<DeviceCheck> all, CancellationToken ct) => (await LeftOutAsync(db, device, all, ct)).Count + await Of(db, device).CountAsync(ct);

    /// <summary>Alles im Papierkorb eines Geräts, zuletzt Gelöschtes zuerst.</summary>
    /// <param name="all">Was für das Gerät gilt, bei einem Netzwerkgerät leer.</param>
    public static async Task<List<Row>> ReadAsync(BastionDbContext db, CheckService checks, Guid device, IReadOnlyList<DeviceCheck> all, CancellationToken ct)
    {
        var own = await Of(db, device).AsNoTracking().ToListAsync(ct);
        return [.. own.Select(c => RowOf(checks, c)).Concat(LeftOut(all, own).Select(c => RowOf(checks, c))).OrderByDescending(r => r.At)];
    }

    /// <summary>Der Papierkorb aller Geräte und Netzwerkgeräte zusammen, für die Einstellungen.</summary>
    /// <param name="all">Was für welches Gerät gilt.</param>
    public static async Task<List<Row>> ReadAllAsync(BastionDbContext db, CheckService checks, IReadOnlyDictionary<Guid, List<DeviceCheck>> all, CancellationToken ct)
    {
        var own = await db.Checks.IgnoreQueryFilters().AsNoTracking().Where(c => c.DeletedUtc != null).ToListAsync(ct);
        var mine = own.ToLookup(c => c.AgentId);
        var left = all.SelectMany(d => LeftOut(d.Value, mine[d.Key]).Select(c => (Device: d.Key, Check: c))).ToList();
        var agents = own.Select(c => c.AgentId).OfType<Guid>().Concat(left.Select(l => l.Device)).ToHashSet();
        var networks = own.Select(c => c.NetworkDeviceId).OfType<Guid>().ToHashSet();
        var tenants = own.Select(c => c.M365TenantId).OfType<Guid>().ToHashSet();
        var places = (await db.Agents.AsNoTracking().Where(a => agents.Contains(a.Id) && a.RemovalRequestedUtc == null).Select(a => new Place(a.Id, a.Hostname, a.Site == null ? null : a.Site.Customer!.Name, false, false)).ToListAsync(ct))
            .Concat(await db.NetworkDevices.AsNoTracking().Where(d => networks.Contains(d.Id)).Select(d => new Place(d.Id, d.Name, d.Customer!.Name, true, false)).ToListAsync(ct))
            .Concat(await db.M365Tenants.AsNoTracking().Where(t => tenants.Contains(t.Id)).Select(t => new Place(t.Id, t.Name, t.Customer!.Name, false, true)).ToListAsync(ct)).ToDictionary(p => p.Id);
        return [.. own.Select(c => RowOf(checks, c) with { Device = places.GetValueOrDefault(c.AgentId ?? c.NetworkDeviceId ?? c.M365TenantId ?? default) }).Concat(left.Select(l => RowOf(checks, l.Check) with { Device = places.GetValueOrDefault(l.Device) }))
            .Where(r => r.Device is not null).OrderByDescending(r => r.At)];
    }

    private static Row RowOf(CheckService checks, CheckEntity c) => RowOf(checks, c, c.Auto ? Auto : c.DetachedFrom is null ? Own : Detached, c.DetachedFrom, c.DeletedUtc, c.DeletedBy);
    private static Row RowOf(CheckService checks, DeviceCheck c) => RowOf(checks, c.Check, Package, c.Package!.Name, c.Override!.AtUtc, c.Override.By);
    private static Row RowOf(CheckService checks, CheckEntity c, string origin, string? from, DateTimeOffset? at, string? by)
    {
        var sensor = checks.Sensors.Find(c.Sensor);
        return new(c.Id, c.Name, c.Sensor, sensor?.Name ?? c.Sensor, CheckViews.Subject(sensor, c), CheckService.Every(c), origin, from, at, by);
    }

    /// <summary>Legt Checks in den Papierkorb und lässt solche aus einem Paket am Gerät aus. Der letzte Stand und offene Alarme enden, der Verlauf bleibt.</summary>
    /// <param name="packed">Davon die aus einem Paket.</param>
    public static async Task PutAsync(BastionDbContext db, CheckService checks, Guid device, IReadOnlyCollection<Guid> ids, IReadOnlyCollection<Guid> packed, string by, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Löscht jemand den abgekoppelten später endgültig, steht das Original an seiner Stelle, mit diesem Zeitpunkt.
        var originals = await db.Checks.Where(c => (c.AgentId == device || c.NetworkDeviceId == device || c.M365TenantId == device) && ids.Contains(c.Id) && c.DetachedCheckId != null).Select(c => c.DetachedCheckId!.Value).ToListAsync(ct);
        foreach (var id in packed) (await checks.OverrideAsync(db, id, device, by, ct)).Removed = true;
        foreach (var row in await db.CheckOverrides.Where(o => o.AgentId == device && o.Removed && originals.Contains(o.CheckId)).ToListAsync(ct)) (row.AtUtc, row.By) = (now, by);
        await db.SaveChangesAsync(ct);
        await db.CheckStates.Where(s => s.DeviceId == device && ids.Contains(s.CheckId)).ExecuteDeleteAsync(ct);
        await db.CheckAlarms.Where(a => a.DeviceId == device && a.EndedUtc == null && a.CheckId != null && ids.Contains(a.CheckId.Value)).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now), ct);
        await db.Checks.Where(c => (c.AgentId == device || c.NetworkDeviceId == device || c.M365TenantId == device) && ids.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedUtc, now).SetProperty(c => c.DeletedBy, by), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Holt eigene und abgekoppelte Checks zurück. Zu einem abgekoppelten bleibt das Original im Paket ausgelassen, sonst liefen beide.</summary>
    /// <returns>Was daran nicht geht, sonst null.</returns>
    public static async Task<string?> RestoreAsync(BastionDbContext db, Guid device, IReadOnlyList<CheckEntity> chosen, CancellationToken ct)
    {
        if (await db.Checks.CountAsync(c => c.AgentId == device || c.NetworkDeviceId == device || c.M365TenantId == device, ct) + chosen.Count > CheckDto.MaxPerDevice) return $"Mehr als {CheckDto.MaxPerDevice} Checks gehen an einem Gerät nicht.";
        foreach (var check in chosen) (check.DeletedUtc, check.DeletedBy) = (null, null);
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Löscht endgültig, samt Messungen und Alarmen. Trifft nur, was schon im Papierkorb liegt.</summary>
    public static Task<int> PurgeAsync(BastionDbContext db, Guid device, IReadOnlyCollection<Guid> ids, CancellationToken ct) => Of(db, device).Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync(ct);
}
