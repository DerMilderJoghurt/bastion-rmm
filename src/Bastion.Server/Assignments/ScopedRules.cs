using System.Collections.Immutable;
using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Eine Regel, die sich je Ebene festlegen lässt.</summary>
public interface IScopedRule<out T>
{
    bool Enabled { get; }
    /// <summary>Unsinnige Werte aus dem Browser oder einer alten Datenbank geraderücken.</summary>
    T Clean();
}

/// <summary>Die geltende Regel und woher sie kommt, für die Oberfläche in Worten.</summary>
public sealed record ScopedRule<T>(T Rule, string From);

/// <summary>Eine gespeicherte Regel, siehe <see cref="ScopedRules{T}"/> (ab 0.70.0).</summary>
public sealed class ScopeRuleEntity
{
    /// <summary>Wofür die Regel gilt, zum Beispiel „passwords“ oder „chat“.</summary>
    public string Kind { get; set; } = "";
    /// <summary>global, customer, site, device oder assignment.</summary>
    public string Scope { get; set; } = "";
    /// <summary>Kennung von Kunde, Standort, Gerät oder Zuweisung, leer bei global.</summary>
    public Guid Target { get; set; }
    public string Json { get; set; } = "";
}

/// <summary>
/// Regeln mit Vererbung (ab 0.70.0). Es gilt die genaueste: Gerät, Zuweisung, Standort, Kunde, global. Alle Regeln einer Art stehen im
/// Speicher, es sind nur so viele, wie jemand von Hand angelegt hat.
/// </summary>
public abstract class ScopedRules<T>(string kind) where T : class, IScopedRule<T>, new()
{
    public const string GlobalScope = "global", Customer = "customer", Site = "site", Device = "device", Assignment = "assignment";
    private volatile ImmutableDictionary<(string Scope, Guid Target), T> _rules = ImmutableDictionary<(string, Guid), T>.Empty;

    public T Global => Own(GlobalScope, Guid.Empty) ?? new T().Clean();
    public T? Own(string scope, Guid target) => _rules.GetValueOrDefault((scope, target));
    public IReadOnlyList<(Guid RuleId, T Rule)> Assignments => _rules.Where(r => r.Key.Scope == Assignment).Select(r => (r.Key.Target, r.Value)).ToList();
    /// <summary>Alles, was jemand je Kunde, Standort, Gerät oder Zuweisung festgelegt hat.</summary>
    public IReadOnlyList<(string Scope, Guid Target, T Rule)> All => _rules.Where(r => r.Key.Scope != GlobalScope).Select(r => (r.Key.Scope, r.Key.Target, r.Value)).ToList();
    /// <summary>Gibt es irgendwo eine Regel, die einschaltet?</summary>
    public bool Any => _rules.Values.Any(r => r.Enabled);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        // Regeln gelöschter Kunden, Standorte, Geräte und Zuweisungen räumt erst der nächste Start weg, bis dahin fragt niemand nach ihnen.
        await db.ScopeRules.IgnoreQueryFilters().Where(r => r.Kind == kind && (r.Scope == Customer && !db.Customers.Any(c => c.Id == r.Target) || r.Scope == Site && !db.Sites.Any(s => s.Id == r.Target)
            || r.Scope == Device && !db.Agents.Any(a => a.Id == r.Target))).ExecuteDeleteAsync(ct);
        var rows = await db.ScopeRules.AsNoTracking().Where(r => r.Kind == kind).ToListAsync(ct);
        if (rows.Any(r => r.Scope == Assignment))
        {
            var known = (await AssignmentTargets.LoadAsync(db, ct)).Select(t => t.Id).ToHashSet();
            var gone = rows.Where(r => r.Scope == Assignment && !known.Contains(r.Target)).ToList();
            foreach (var r in gone) await db.ScopeRules.Where(x => x.Kind == kind && x.Scope == Assignment && x.Target == r.Target).ExecuteDeleteAsync(ct);
            rows = [.. rows.Except(gone)];
        }
        _rules = rows.Select(r => (r.Scope, r.Target, Rule: Parse(r.Json))).Where(r => r.Rule is not null).ToImmutableDictionary(r => (r.Scope, r.Target), r => r.Rule!);
    }

    private static T? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)?.Clean(); }
        catch (JsonException) { return null; }
    }

    public static string ToJson(T rule) => JsonSerializer.Serialize(rule, JsonSerializerOptions.Web);

    /// <param name="rule">null entfernt die eigene Regel.</param>
    /// <returns>false, wenn sich nichts geändert hat.</returns>
    public async Task<bool> SaveAsync(BastionDbContext db, string scope, Guid target, T? rule, CancellationToken ct)
    {
        rule = rule?.Clean();
        if (Equals(Own(scope, target), rule)) return false;
        var row = await db.ScopeRules.FirstOrDefaultAsync(r => r.Kind == kind && r.Scope == scope && r.Target == target, ct);
        if (rule is null) { if (row is not null) db.ScopeRules.Remove(row); }
        else
        {
            if (row is null) db.ScopeRules.Add(row = new ScopeRuleEntity { Kind = kind, Scope = scope, Target = target });
            row.Json = ToJson(rule);
        }
        await db.SaveChangesAsync(ct);
        _rules = rule is null ? _rules.Remove((scope, target)) : _rules.SetItem((scope, target), rule);
        return true;
    }

    /// <summary>Dieselben Regeln mit einer Änderung, ohne sie zu speichern. Für Vorschauen.</summary>
    public ScopedRules<T> With(string scope, Guid target, T? rule)
    {
        var copy = (ScopedRules<T>)MemberwiseClone();
        copy._rules = rule is null ? _rules.Remove((scope, target)) : _rules.SetItem((scope, target), rule);
        return copy;
    }

    /// <summary>Die geltende Regel je Gerät.</summary>
    /// <param name="inherited">Ohne die eigene Regel des Geräts, also was es sonst erben würde.</param>
    public async Task<Dictionary<Guid, ScopedRule<T>>> ResolveAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct, bool inherited = false)
    {
        var devices = await agents.Select(a => new { a.Id, a.SiteId, Site = a.Site!.Name, CustomerId = (Guid?)a.Site.CustomerId, Customer = a.Site.Customer!.Name }).ToListAsync(ct);
        var assigned = await AssignmentPick.EvaluateAsync(db, agents, Assignments, r => r.Enabled, ct);
        var names = assigned.Count == 0 ? [] : (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id, t => t.Name);
        return devices.ToDictionary(d => d.Id, d =>
            !inherited && Own(Device, d.Id) is { } own ? new(own, "eigene Regel")
            : assigned.TryGetValue(d.Id, out var id) && Own(Assignment, id) is { } hit ? new(hit, $"Zuweisung „{names.GetValueOrDefault(id)}“")
            : ForSite(d.SiteId, d.Site, d.CustomerId, d.Customer));
    }

    public async Task<ScopedRule<T>> ForAsync(BastionDbContext db, Guid agent, CancellationToken ct, bool inherited = false)
        => (await ResolveAsync(db, db.Agents.Where(a => a.Id == agent), ct, inherited)).GetValueOrDefault(agent) ?? new(Global, "globaler Standard");

    /// <param name="inherited">Ohne die eigene Regel des Standorts.</param>
    public ScopedRule<T> ForSite(Guid? site, string? siteName, Guid? customer, string? customerName, bool inherited = false)
        => !inherited && site is { } s && Own(Site, s) is { } own ? new(own, $"Standort „{siteName}“")
            : customer is { } c && Own(Customer, c) is { } rule ? new(rule, $"Kunde „{customerName}“") : new(Global, "globaler Standard");
}
