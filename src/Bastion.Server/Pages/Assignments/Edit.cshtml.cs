using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Regel-Editor (ab 0.28.0): Name, Priorität, Typ, Kunden/Standorte, Filterbaum und Vorschau.</summary>
[RequirePermission(Permissions.AssignmentsView)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, AuditLog audit) : PageModel
{
    public const int PreviewLimit = 5000;
    public const int AffectedShown = 8;

    public AssignmentRuleEntity Rule { get; private set; } = new();
    public bool CanEdit { get; private set; }
    public int Matched { get; private set; }
    public IReadOnlyList<PreviewDevice> Affected { get; private set; } = [];
    public string DataJson { get; private set; } = "{}";

    public sealed record PreviewDevice(Guid Id, string Name, string? Customer, string? Site, string? Class);

    /// <summary>Stand des Editors, wie ihn der Browser schickt.</summary>
    public sealed record RuleInput(string? Name, int Priority, string? Type, bool Active, bool AllCustomers,
        List<Guid>? CustomerIds, List<Guid>? SiteIds, FilterNode? Filter);

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var rule = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return NotFound();
        Rule = rule;
        var access = await userAccess.GetAsync(ct);
        CanEdit = access.HasGlobal(Permissions.AssignmentsEdit);

        var rules = await AssignmentLoader.RulesAsync(db, ct);
        var (matched, _, devices) = await EvaluateAsync(RuleDefinition.From(rule), rules, access, ct);
        Matched = matched;
        Affected = devices.Take(AffectedShown).ToList();

        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new { id = c.Id, name = c.Name, sites = c.Sites.OrderBy(s => s.Name).Select(s => new { id = s.Id, name = s.Name }).ToList() })
            .ToListAsync(ct);
        var visible = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var suggest = await SuggestionsAsync(visible, ct);
        DataJson = JsonSerializer.Serialize(new
        {
            rule = new
            {
                id = rule.Id, name = rule.Name, priority = rule.Priority, type = rule.Type, active = rule.Active,
                allCustomers = rule.AllCustomers, customerIds = rule.CustomerIds, siteIds = rule.SiteIds,
                filter = AssignmentFilter.Parse(rule.FilterJson),
            },
            catalog = AssignmentFilter.Catalog(),
            types = AssignmentFilter.Types.Select(kv => new { key = kv.Key, label = kv.Value.Label, description = kv.Value.Description }),
            customers,
            rules = rules.Values.Where(r => r.Id != rule.Id).OrderBy(r => r.Name).Select(r => new { id = r.Id, name = r.Name }),
            suggest,
            canEdit = CanEdit,
        }, new JsonSerializerOptions(JsonSerializerOptions.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        return Page();
    }

    public async Task<IActionResult> OnPostPreviewAsync(Guid id, [FromBody] RuleInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        FilterNode filter;
        try { filter = AssignmentFilter.Sanitize(input.Filter); }
        catch (ArgumentException e) { return new JsonResult(new { ok = false, message = e.Message }); }
        var rules = await AssignmentLoader.RulesAsync(db, ct);
        var def = new RuleDefinition(id, input.Name ?? "", input.AllCustomers, (input.CustomerIds ?? []).ToHashSet(),
            ScopeSites(input).ToHashSet(), filter);
        var (matched, total, devices) = await EvaluateAsync(def, rules, access, ct);
        return new JsonResult(new { ok = true, matched, total, devices = devices.Take(PreviewLimit) });
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromBody] RuleInput input, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEdit)) return Forbid();
        var rule = await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return new JsonResult(new { ok = false, message = "Die Regel gibt es nicht mehr." });
        var name = Validation.Clean(input.Name, 200);
        if (name.Length == 0) return new JsonResult(new { ok = false, message = "Bitte einen Namen angeben." });
        if (input.Priority is < 0 or > 1000) return new JsonResult(new { ok = false, message = "Die Priorität muss zwischen 0 und 1000 liegen." });
        var type = input.Type is { } t && AssignmentFilter.Types.ContainsKey(t) ? t : "all";
        FilterNode filter;
        try { filter = AssignmentFilter.Sanitize(input.Filter); }
        catch (ArgumentException e) { return new JsonResult(new { ok = false, message = e.Message }); }
        if (filter.Descendants().Any(n => n.Field == "rule" && n.Value == id.ToString()))
            return new JsonResult(new { ok = false, message = "Eine Regel kann nicht Mitglied von sich selbst sein." });

        var customerIds = (input.CustomerIds ?? []).Distinct().Take(500).ToList();
        var known = await db.Customers.Where(c => customerIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        customerIds = customerIds.Where(known.Contains).ToList();
        if (!input.AllCustomers && customerIds.Count == 0)
            return new JsonResult(new { ok = false, message = "Bitte mindestens einen Kunden wählen oder „Für alle Kunden“ einschalten." });
        var siteIds = input.AllCustomers || customerIds.Count != 1 ? [] : (input.SiteIds ?? []).Distinct().Take(500).ToList();
        if (siteIds.Count > 0)
        {
            var only = customerIds[0];
            var okSites = await db.Sites.Where(s => s.CustomerId == only && siteIds.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
            siteIds = siteIds.Where(okSites.Contains).ToList();
        }

        var changes = Describe(rule, name, input.Priority, type, input.Active, input.AllCustomers, customerIds, siteIds, filter);
        rule.Name = name;
        rule.Priority = input.Priority;
        rule.Type = type;
        rule.Active = input.Active;
        rule.AllCustomers = input.AllCustomers;
        rule.CustomerIds = input.AllCustomers ? [] : customerIds;
        rule.SiteIds = siteIds;
        rule.FilterJson = AssignmentFilter.Serialize(filter);
        rule.UpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("assignment.update", rule.Name, changes, ct);
        return new JsonResult(new { ok = true, message = "Gespeichert." });
    }

    private static string Describe(AssignmentRuleEntity r, string name, int priority, string type, bool active, bool all,
        List<Guid> customers, List<Guid> sites, FilterNode filter)
    {
        var parts = new List<string>();
        if (r.Name != name) parts.Add($"Name: {r.Name} → {name}");
        if (r.Priority != priority) parts.Add($"Priorität: {r.Priority} → {priority}");
        if (r.Type != type) parts.Add($"Typ: {r.Type} → {type}");
        if (r.Active != active) parts.Add(active ? "aktiviert" : "deaktiviert");
        if (r.AllCustomers != all || !r.CustomerIds.Order().SequenceEqual(customers.Order()) || !r.SiteIds.Order().SequenceEqual(sites.Order()))
            parts.Add(all ? "Kunden: alle" : $"Kunden: {customers.Count}, Standorte: {(sites.Count == 0 ? "alle" : sites.Count)}");
        var conditions = filter.Descendants().Count(n => !n.IsGroup);
        if (AssignmentFilter.Serialize(AssignmentFilter.Parse(r.FilterJson)) != AssignmentFilter.Serialize(filter)) parts.Add($"Filter: {conditions} Bedingungen");
        return string.Join(", ", parts);
    }

    private static IEnumerable<Guid> ScopeSites(RuleInput input)
        => input.AllCustomers || (input.CustomerIds?.Count ?? 0) != 1 ? [] : input.SiteIds ?? [];

    /// <summary>Wertet die Regel gegen die Geräte aus, die der Benutzer sehen darf.</summary>
    private async Task<(int Matched, int Total, List<PreviewDevice> Devices)> EvaluateAsync(RuleDefinition rule,
        Dictionary<Guid, RuleDefinition> rules, EffectiveAccess access, CancellationToken ct)
    {
        if (!access.HasAny(Permissions.DevicesView)) return (0, 0, []);
        rules[rule.Id] = rule;
        var fields = AssignmentLoader.UsedFields(rules.Values);
        var devices = await AssignmentLoader.DevicesAsync(UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView), fields, ct);
        var evaluator = new AssignmentEvaluator(rules);
        var hits = devices.Where(d => evaluator.Matches(rule, d))
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .Select(d => new PreviewDevice(d.Id, d.Name, d.Customer, d.Site, d.Class)).ToList();
        return (hits.Count, devices.Count, hits);
    }

    /// <summary>Vorschläge für die Eingabefelder aus den sichtbaren Geräten.</summary>
    private async Task<Dictionary<string, List<string>>> SuggestionsAsync(IQueryable<AgentEntity> agents, CancellationToken ct)
    {
        var rows = await agents.Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new { a.OsDescription, a.Manufacturer, a.Model, a.Domain, a.Tags, Site = a.Site != null ? a.Site.Name : null, Customer = a.Site != null ? a.Site.Customer!.Name : null })
            .ToListAsync(ct);
        static List<string> D(IEnumerable<string?> v) => v.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(300).ToList();
        return new()
        {
            ["os"] = D(rows.Select(r => r.OsDescription)),
            ["manufacturer"] = D(rows.Select(r => r.Manufacturer)),
            ["model"] = D(rows.Select(r => r.Model)),
            ["domain"] = D(rows.Select(r => r.Domain)),
            ["tags"] = D(rows.SelectMany(r => r.Tags)),
            ["site"] = D(rows.Select(r => r.Site)),
            ["customer"] = D(rows.Select(r => r.Customer)),
        };
    }
}
