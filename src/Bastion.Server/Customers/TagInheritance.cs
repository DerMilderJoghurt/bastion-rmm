using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Customers;

/// <summary>Ein Tag, das von woanders kommt.</summary>
/// <param name="Kind">site, customer oder rule.</param>
public sealed record InheritedTag(string Name, string Kind, Guid Id, string From)
{
    public string Source => Kind switch { "site" => "Standort", "customer" => "Kunde", _ => "Zuweisung" };
    public string Text => $"Vererbt von {Source} „{From}“";
    public string Href => Kind == "rule" ? $"/assignments/{Id}" : $"/{Kind}s/{Id}";
}

/// <summary>
/// Vererbte Tags (ab 0.70.2): Kunde → Standort → Gerät und Netzwerkgerät, dazu von einer Zuweisung an alle betroffenen Geräte. Ob ein Tag
/// vererbt, entscheidet ein Schalter an dem Tag. Gespeichert wird nur, wo es herkommt, am Gerät steht es also immer passend zum heutigen Stand.
/// </summary>
public static class TagInheritance
{
    private sealed record Place(Guid Id, IReadOnlyList<string> Own, Guid? SiteId, string? Site, string[]? FromSite, Guid? CustomerId, string? Customer, string[]? FromCustomer);

    /// <summary>Fügt Tags zusammen, jedes nur einmal.</summary>
    public static IReadOnlyList<string> Join(params IEnumerable<string>?[] lists) => [.. lists.SelectMany(l => l ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Was Geräte oder Standorte erben. Was sie selbst schon haben, fehlt hier. Kommt ein Tag von mehreren Stellen, zählt die nächste:
    /// Standort vor Kunde vor Zuweisung.
    /// </summary>
    /// <param name="scope">device oder site.</param>
    /// <param name="ids">Um welche es geht, null = alle.</param>
    public static async Task<ILookup<Guid, InheritedTag>> LoadAsync(BastionDbContext db, string scope, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        List<Place> places = scope == "site"
            ? await db.Sites.AsNoTracking().Where(s => ids == null || ids.Contains(s.Id)).Select(s => new Place(s.Id, s.Tags, null, null, null, s.CustomerId, s.Customer!.Name, s.Customer.InheritedTags)).ToListAsync(ct)
            : [.. await db.Agents.AsNoTracking().Where(a => ids == null || ids.Contains(a.Id)).Select(a => new Place(a.Id, a.Tags, a.SiteId, a.Site!.Name, a.Site.InheritedTags, a.Site.CustomerId, a.Site.Customer!.Name, a.Site.Customer.InheritedTags)).ToListAsync(ct),
                .. await db.NetworkDevices.AsNoTracking().Where(d => ids == null || ids.Contains(d.Id)).Select(d => new Place(d.Id, d.Tags, d.SiteId, d.Site!.Name, d.Site.InheritedTags, d.CustomerId, d.Customer!.Name, d.Customer.InheritedTags)).ToListAsync(ct)];
        var given = scope == "site" ? null : await FromRulesAsync(db, ids, ct);
        return places.SelectMany(p => (p.FromSite ?? []).Select(t => new InheritedTag(t, "site", p.SiteId!.Value, p.Site!))
                .Concat((p.FromCustomer ?? []).Select(t => new InheritedTag(t, "customer", p.CustomerId!.Value, p.Customer!)))
                .Concat(given?[p.Id] ?? [])
                .Where(t => !p.Own.Contains(t.Name, StringComparer.OrdinalIgnoreCase)).DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Select(t => (p.Id, Tag: t)))
            .ToLookup(x => x.Id, x => x.Tag);
    }

    /// <summary>Tags der Zuweisungen, die auf die Geräte zutreffen.</summary>
    private static async Task<ILookup<Guid, InheritedTag>?> FromRulesAsync(BastionDbContext db, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        if (!await db.AssignmentRules.AnyAsync(r => r.Active && r.PilotOf == null && r.InheritedTags.Count > 0, ct)) return null;
        var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => ids == null || ids.Contains(a.Id)), ct);
        facts.AddRange(await AssignmentLoader.NetworkAsync(db, db.NetworkDevices.Where(d => ids == null || ids.Contains(d.Id)), AssignmentLoader.UsedFields(entities), ct));
        return facts.SelectMany(d => evaluator.GivingTo(d).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).SelectMany(r => r.Gives!.Select(t => (d.Id, Tag: new InheritedTag(t, "rule", r.Id, r.Name))))).ToLookup(x => x.Id, x => x.Tag);
    }

    /// <summary>Kennungen aller Geräte mit mindestens einem dieser Tags, eigene und geerbte.</summary>
    public static async Task<HashSet<Guid>> DevicesWithAsync(BastionDbContext db, IReadOnlyCollection<string> tags, CancellationToken ct)
    {
        var own = await db.Agents.AsNoTracking().Where(a => a.Tags.Any(t => tags.Contains(t))).Select(a => a.Id).ToListAsync(ct);
        return [.. own, .. (await LoadAsync(db, "device", null, ct)).Where(d => d.Any(t => tags.Contains(t.Name, StringComparer.OrdinalIgnoreCase))).Select(d => d.Key)];
    }

    /// <summary>Alle Tags, die an diesen Geräten stehen, für Auswahllisten.</summary>
    public static async Task<List<string>> NamesAsync(BastionDbContext db, IQueryable<AgentEntity> agents, IQueryable<NetworkDeviceEntity>? network, CancellationToken ct)
    {
        var own = await agents.Select(a => new { a.Id, a.Tags }).ToListAsync(ct);
        if (network is not null) own.AddRange(await network.Select(d => new { d.Id, d.Tags }).ToListAsync(ct));
        var inherited = await LoadAsync(db, "device", null, ct);
        return [.. own.SelectMany(d => d.Tags.Concat(inherited[d.Id].Select(t => t.Name))).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
    }
}
