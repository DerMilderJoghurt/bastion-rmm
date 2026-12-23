using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Frage und Meldung bei der Fernwartung, global, je Zuweisung, Kunde, Standort und Gerät (ab 0.65.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class RemoteModel(BastionDbContext db, RemoteRules remoteRules, AuditLog audit) : PageModel
{
    /// <param name="Scope">customer, site oder device.</param>
    /// <param name="Rule">Geltende Regel dieser Ebene, eigene oder geerbte.</param>
    /// <param name="From">Woher die geerbte Regel kommt.</param>
    public sealed record ScopeRow(string Scope, Guid Id, string Name, string Sub, string Search, string[] Tags, bool Own, RemoteRule Rule, string From);
    public sealed record AssignmentRow(Guid Id, string Name, int Priority, bool Active, int Devices, RemoteRule Rule);

    /// <summary>Die Felder einer Regel, für das globale Formular und den Dialog.</summary>
    public sealed record Fields(RemoteRule Rule, bool SameAsRustDesk);

    public bool SameAsRustDesk => remoteRules.SameAsRustDesk;
    public RemoteRule Global => remoteRules.Global;
    public IReadOnlyList<ScopeRow> Rows { get; private set; } = [];
    public IReadOnlyList<AssignmentRow> Assigned { get; private set; } = [];
    /// <summary>Zuweisungen, die sich noch hinzufügen lassen.</summary>
    public IReadOnlyList<(Guid Id, string Name)> Available { get; private set; } = [];
    public IReadOnlyList<string> AllTags { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Include(s => s.Customer).OrderBy(s => s.Name).ToListAsync(ct);
        var devices = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).Where(a => a.RemoteRuleJson != null && a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).ToListAsync(ct);
        var assigned = await remoteRules.AssignedAsync(db, db.Agents, ct);
        var rules = await db.AssignmentRules.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, r.Type, r.Priority, r.Active }).ToListAsync(ct);

        List<ScopeRow> rows = [];
        foreach (var c in customers)
            rows.Add(Row("customer", c.Id, c.Name, "", c.Number, c.Tags, c.RemoteRuleJson, new(Global, "globaler Standard")));
        foreach (var s in sites)
            rows.Add(Row("site", s.Id, s.Name, s.Customer!.Name, s.Customer.Name + " " + s.Customer.Number, s.Customer.Tags, s.RemoteRuleJson, remoteRules.ForSite(s, inherited: true)));
        foreach (var d in devices)
        {
            var inherited = assigned.TryGetValue(d.Id, out var rule) && remoteRules.Assignments.FirstOrDefault(a => a.RuleId == rule) is { } hit
                ? new RemoteSource(hit.Rule, $"Zuweisung „{rules.FirstOrDefault(r => r.Id == rule)?.Name}“") : d.Site is { } site ? remoteRules.ForSite(site) : new(Global, "globaler Standard");
            var place = d.Site is { } at ? $"{at.Customer!.Name} · {at.Name}" : "Nicht zugeordnet";
            rows.Add(Row("device", d.Id, d.Hostname, place, place, d.Site?.Customer?.Tags ?? [], d.RemoteRuleJson, inherited));
        }
        Rows = rows;
        Assigned = rules.Join(remoteRules.Assignments, r => r.Id, a => a.RuleId, (r, a) => new AssignmentRow(r.Id, r.Name, r.Priority, r.Active, assigned.Values.Count(v => v == r.Id), a.Rule))
            .OrderByDescending(r => r.Priority).ThenBy(r => r.Name).ToList();
        Available = rules.Where(r => r.Type is "remote" or "all" && remoteRules.Assignments.All(a => a.RuleId != r.Id)).Select(r => (r.Id, r.Name)).ToList();
        AllTags = customers.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static ScopeRow Row(string scope, Guid id, string name, string sub, string search, string[] tags, string? json, RemoteSource inherited)
        => new(scope, id, name, sub, search, tags, RemoteRule.Parse(json) is not null, RemoteRule.Parse(json) ?? inherited.Rule, $"{inherited.From}: {inherited.Rule.Summary}");

    /// <summary>Felder, die gerade von RustDesk kommen, sind ausgegraut und fehlen im Formular. Ihr bisheriger Wert bleibt.</summary>
    private RemoteRule Rule(RemoteRule before, string? access, string? serverAccess, int seconds, string? timeout, bool nobody, bool notice)
        => new RemoteRule { Access = access ?? before.Access, ServerAccess = serverAccess ?? before.ServerAccess, Seconds = seconds, Timeout = timeout ?? "", Nobody = nobody, Notice = notice }.Clean();

    public async Task<IActionResult> OnPostAsync(bool sameAsRustDesk, string? access, string? serverAccess, int seconds, string? timeout, bool nobody, bool notice, CancellationToken ct)
    {
        var rule = Rule(Global, access, serverAccess, seconds, timeout, nobody, notice);
        if (rule.ToJson() != Global.ToJson() || sameAsRustDesk != SameAsRustDesk)
        {
            await remoteRules.SaveAsync(db, rule, sameAsRustDesk, ct);
            await audit.WriteAsync("settings.remote", null, (sameAsRustDesk ? "Zugriff wie bei RustDesk, sonst " : "") + rule.Describe(), ct);
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Eigene Regel eines Kunden, Standorts, Geräts oder einer Zuweisung setzen oder entfernen.</summary>
    public async Task<IActionResult> OnPostScopeAsync(string? scope, Guid id, bool own, string? access, string? serverAccess, int seconds, string? timeout, bool nobody, bool notice, string? back, CancellationToken ct)
    {
        string name;
        string? before;
        AuditTarget? target;
        Action<string?>? store = null;
        switch (scope)
        {
            case "customer" when await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct) is { } c:
                (name, target, before, store) = (c.Name, c, c.RemoteRuleJson, json => c.RemoteRuleJson = json);
                break;
            case "site" when await db.Sites.Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s:
                (name, target, before, store) = (s.Name, s, s.RemoteRuleJson, json => s.RemoteRuleJson = json);
                break;
            case "device" when await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct) is { } d:
                (name, target, before, store) = (d.Hostname, d, d.RemoteRuleJson, json => d.RemoteRuleJson = json);
                break;
            case "assignment" when await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) is { } r:
                (name, target, before) = (r.Name, r, remoteRules.Assignments.FirstOrDefault(a => a.RuleId == id)?.Rule.ToJson());
                break;
            default: return NotFound();
        }
        var rule = own ? Rule(RemoteRule.Parse(before) ?? Global, access, serverAccess, seconds, timeout, nobody, notice) : null;
        if (before != rule?.ToJson())
        {
            if (store is null) await remoteRules.SaveAssignmentAsync(db, id, rule, ct);
            else
            {
                store(rule?.ToJson());
                await db.SaveChangesAsync(ct);
            }
            await audit.WriteAsync(scope + ".remote", target, rule is null ? store is null ? "entfernt" : "erbt" : $"eigene Regel: {rule.Describe()}", ct);
        }
        Message = rule is not null ? $"Fernwartung für „{name}“ gespeichert." : store is null ? $"Regel für die Zuweisung „{name}“ entfernt." : $"„{name}“ erbt die Einstellungen der Fernwartung.";
        return Url.IsLocalUrl(back) ? LocalRedirect(back!) : RedirectToPage();
    }
}
