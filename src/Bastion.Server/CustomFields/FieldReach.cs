using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.CustomFields;

/// <summary>
/// „Nur bei“ eines Felds (ab 0.70.2): Kunden, Standorte, Geräte, Tags und Zuweisungen, auf die es beschränkt ist. Einer davon genügt.
/// Welche Art von Ziel das Feld überhaupt hat, sagt <see cref="CustomFieldRules.SettableAt"/>, beides muss passen.
/// </summary>
public sealed class FieldReach
{
    private sealed record Place(Guid Id, Guid? Customer, Guid? Site, IReadOnlyList<string> Tags);

    private readonly HashSet<(Guid Field, Guid Target)> _inside = [];
    private FieldReach() { }

    public static List<AssignmentException> Of(CustomFieldEntity field) => AssignmentException.Parse(field.OnlyJson);

    /// <summary>Gibt es das Feld bei diesem Ziel? Es muss beim Laden dabei gewesen sein.</summary>
    public bool Covers(CustomFieldEntity field, Guid target) => field.OnlyJson is null || _inside.Contains((field.Id, target));

    /// <param name="scope">device, site oder customer.</param>
    /// <param name="targets">Um welche Ziele es geht, null = alle.</param>
    public static async Task<FieldReach> LoadAsync(BastionDbContext db, IEnumerable<CustomFieldEntity> fields, string scope, IReadOnlyCollection<Guid>? targets, CancellationToken ct)
    {
        var reach = new FieldReach();
        var limited = fields.Where(f => f.OnlyJson is not null).Select(f => (f.Id, Only: Of(f))).ToList();
        if (limited.Count == 0) return reach;
        var places = await PlacesAsync(db, scope, targets, limited.Exists(f => f.Only.Exists(e => e.Kind == "tag")), ct);
        var rules = limited.SelectMany(f => f.Only).Where(e => e.Kind == "rule").Select(e => e.Id).ToHashSet();
        var members = rules.Count == 0 ? [] : await MembersAsync(db, rules, scope, targets, ct);
        foreach (var (id, only) in limited)
            foreach (var p in places)
                if (only.Any(e => e.Kind switch
                {
                    "device" => scope == "device" && e.Id == p.Id,
                    "customer" => e.Id == p.Customer,
                    "site" => e.Id == p.Site,
                    "tag" => p.Tags.Contains(e.Tag?.Trim() ?? "", StringComparer.OrdinalIgnoreCase),
                    "rule" => members.Contains((e.Id, p.Id)),
                    _ => false,
                })) reach._inside.Add((id, p.Id));
        return reach;
    }

    /// <summary>Mit allen Tags, auch den vererbten.</summary>
    private static async Task<List<Place>> PlacesAsync(BastionDbContext db, string scope, IReadOnlyCollection<Guid>? ids, bool tags, CancellationToken ct)
    {
        List<Place> list = scope switch
        {
            "site" => await db.Sites.AsNoTracking().Where(s => ids == null || ids.Contains(s.Id)).Select(s => new Place(s.Id, s.CustomerId, s.Id, s.Tags)).ToListAsync(ct),
            "customer" => await db.Customers.AsNoTracking().Where(c => ids == null || ids.Contains(c.Id)).Select(c => new Place(c.Id, c.Id, null, c.Tags)).ToListAsync(ct),
            _ => [.. await db.Agents.AsNoTracking().Where(a => ids == null || ids.Contains(a.Id)).Select(a => new Place(a.Id, a.Site == null ? null : (Guid?)a.Site.CustomerId, a.SiteId, a.Tags)).ToListAsync(ct),
                .. await db.NetworkDevices.AsNoTracking().Where(d => ids == null || ids.Contains(d.Id)).Select(d => new Place(d.Id, d.CustomerId, d.SiteId, d.Tags)).ToListAsync(ct)],
        };
        if (!tags || scope == "customer") return list;
        var inherited = await TagInheritance.LoadAsync(db, scope, ids, ct);
        return [.. list.Select(p => p with { Tags = TagInheritance.Join(p.Tags, inherited[p.Id].Select(t => t.Name)) })];
    }

    /// <summary>Welche Ziele zu den Zuweisungen gehören. Ein Kunde oder Standort zählt dazu, sobald eins seiner Geräte Mitglied ist.</summary>
    private static async Task<HashSet<(Guid Rule, Guid Target)>> MembersAsync(BastionDbContext db, IReadOnlyCollection<Guid> rules, string scope, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var (agents, network) = (db.Agents.AsQueryable(), db.NetworkDevices.AsQueryable());
        if (ids is not null)
            (agents, network) = scope switch
            {
                "site" => (agents.Where(a => ids.Contains(a.SiteId!.Value)), network.Where(d => ids.Contains(d.SiteId!.Value))),
                "customer" => (agents.Where(a => ids.Contains(a.Site!.CustomerId)), network.Where(d => ids.Contains(d.CustomerId))),
                _ => (agents.Where(a => ids.Contains(a.Id)), network.Where(d => ids.Contains(d.Id))),
            };
        var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, agents, ct);
        facts.AddRange(await AssignmentLoader.NetworkAsync(db, network, AssignmentLoader.UsedFields(entities), ct));
        HashSet<(Guid, Guid)> members = [];
        foreach (var d in facts)
            if ((scope switch { "site" => d.SiteId, "customer" => d.CustomerId, _ => d.Id }) is { } target)
                foreach (var rule in rules)
                    if (!members.Contains((rule, target)) && evaluator.IsMember(rule, d)) members.Add((rule, target));
        return members;
    }
}
