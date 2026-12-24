using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>Wert eines Felds, der von weiter oben kommt.</summary>
/// <param name="Scope">site oder customer.</param>
public sealed record InheritedValue(string Value, string Scope, Guid Id, string Name);

/// <summary>
/// „Vererben“ (ab 0.70.2): Was beim Kunden steht, gilt auch an seinen Standorten und Geräten, was am Standort steht, an dessen Geräten.
/// Welche davon erben, wählt man am Feld. Ein Gerät erbt auch dann vom Kunden, wenn der Standort dazwischen es nicht tut.
/// Der nähere Wert gewinnt, ein eigener geht immer vor. Felder ohne den Schalter vererben nichts.
/// </summary>
public static class FieldInheritance
{
    private sealed record Place(Guid Id, string Kind, Guid? Site, Guid? Customer);

    /// <param name="scope">Art der Ziele: device oder site. Beim Kunden kommt nichts von oben.</param>
    public static async Task<Dictionary<(Guid Target, Guid Field), InheritedValue>> LoadAsync(BastionDbContext db, IEnumerable<CustomFieldEntity> fields, string scope, IReadOnlyCollection<Guid> targets, CancellationToken ct)
    {
        Dictionary<(Guid, Guid), InheritedValue> result = [];
        var giving = fields.Where(f => f.InheritTo.Count > 0).ToList();
        if (giving.Count == 0 || targets.Count == 0 || scope == "customer") return result;
        List<Place> places = scope == "site"
            ? await db.Sites.AsNoTracking().Where(s => targets.Contains(s.Id)).Select(s => new Place(s.Id, "site", null, s.CustomerId)).ToListAsync(ct)
            : [.. (await db.Agents.AsNoTracking().Where(a => targets.Contains(a.Id) && a.SiteId != null).Select(a => new { a.Id, a.OsPlatform, a.DeviceType, a.DeviceTypeOverride, a.SiteId, a.Site!.CustomerId }).ToListAsync(ct))
                    .Select(a => new Place(a.Id, CustomFieldRules.KindOf(new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride }), a.SiteId, a.CustomerId)),
                .. await db.NetworkDevices.AsNoTracking().Where(d => targets.Contains(d.Id)).Select(d => new Place(d.Id, "network", d.SiteId, d.CustomerId)).ToListAsync(ct)];
        var sites = places.Select(p => p.Site).OfType<Guid>().Distinct().ToList();
        var customers = places.Select(p => p.Customer).OfType<Guid>().Distinct().ToList();
        var ids = giving.Select(f => f.Id).ToList();
        var values = (await db.CustomFieldValues.AsNoTracking().Where(v => ids.Contains(v.FieldId) && (sites.Contains(v.TargetId) || customers.Contains(v.TargetId))).ToListAsync(ct))
            .ToDictionary(v => (v.TargetId, v.FieldId), v => v.Value);
        if (values.Count == 0) return result;
        var names = await db.Sites.AsNoTracking().Where(s => sites.Contains(s.Id)).Select(s => new { s.Id, s.Name })
            .Concat(db.Customers.Where(c => customers.Contains(c.Id)).Select(c => new { c.Id, c.Name })).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var (siteReach, customerReach) = (await FieldReach.LoadAsync(db, giving, "site", sites, ct), await FieldReach.LoadAsync(db, giving, "customer", customers, ct));
        foreach (var place in places)
            foreach (var f in giving.Where(f => CustomFieldRules.Inherits(f, place.Kind)))
                if ((From("site", place.Site, siteReach, f) ?? From("customer", place.Customer, customerReach, f)) is { } value) result[(place.Id, f.Id)] = value;
        return result;

        // Ein Wert an einer Ebene, die beim Feld inzwischen aus ist, zählt auch darunter nicht mehr.
        InheritedValue? From(string level, Guid? at, FieldReach reach, CustomFieldEntity f)
            => at is { } id && CustomFieldRules.SettableAt(f, level) && reach.Covers(f, id) && values.TryGetValue((id, f.Id), out var value) ? new(value, level, id, names[id]) : null;
    }
}
