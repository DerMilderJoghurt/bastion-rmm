using Bastion.Server.AdminPasswords;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Auf welchen Geräten Bastion ein Admin-Konto verwaltet, global, je Zuweisung, Kunde, Standort und Gerät (ab 0.70.0).</summary>
[RequirePermission(Permissions.SettingsPasswordsView, global: true, Change = Permissions.SettingsPasswords)]
public sealed class AdminPasswordsModel(BastionDbContext db, PasswordRules rules, PasswordVault vault, AdminPasswordService service, AuditLog audit) : PageModel
{
    public sealed record ScopeRow(string Scope, Guid Id, string Name, string Sub, string Search, string[] Tags, bool Own, PasswordRule Rule, string From);
    public sealed record AssignmentRow(Guid Id, string Name, int Priority, bool Active, int Devices, PasswordRule Rule);

    public PasswordRule Global => rules.Global;
    public PasswordVault Vault => vault;
    public IReadOnlyList<ScopeRow> Rows { get; private set; } = [];
    public IReadOnlyList<AssignmentRow> Assigned { get; private set; } = [];
    public IReadOnlyList<(Guid Id, string Name)> Available { get; private set; } = [];
    public IReadOnlyList<string> AllTags { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var customers = await db.Customers.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var sites = await db.Sites.AsNoTracking().Include(s => s.Customer).OrderBy(s => s.Name).ToListAsync(ct);
        var devices = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).Where(a => a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Site = a.Site!.Name, Customer = a.Site.Customer!.Name, a.Site.Customer.Tags }).ToListAsync(ct);
        var inherited = await rules.ResolveAsync(db, db.Agents, ct, inherited: true);
        var assigned = await AssignmentPick.EvaluateAsync(db, db.Agents, rules.Assignments, r => r.Enabled, ct);
        var known = await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct);

        List<ScopeRow> rows = [];
        rows.AddRange(customers.Select(c => Row(PasswordRules.Customer, c.Id, c.Name, "", c.Number, c.Tags, new(Global, "globaler Standard"))));
        rows.AddRange(sites.Select(s => Row(PasswordRules.Site, s.Id, s.Name, s.Customer!.Name, s.Customer.Name + " " + s.Customer.Number, s.Customer.Tags, rules.ForSite(s.Id, s.Name, s.CustomerId, s.Customer.Name, inherited: true))));
        foreach (var d in devices.Where(d => rules.Own(PasswordRules.Device, d.Id) is not null))
        {
            var place = d.Site is null ? "Nicht zugeordnet" : $"{d.Customer} · {d.Site}";
            rows.Add(Row(PasswordRules.Device, d.Id, d.Hostname, place, place, d.Tags ?? [], inherited.GetValueOrDefault(d.Id) ?? new(Global, "globaler Standard")));
        }
        Rows = rows;
        Assigned = known.Join(rules.Assignments, r => r.Id, a => a.RuleId, (r, a) => new AssignmentRow(r.Id, r.Name, r.Priority, r.Active, assigned.Values.Count(v => v == r.Id), a.Rule))
            .OrderByDescending(r => r.Priority).ThenBy(r => r.Name).ToList();
        Available = known.Where(r => r.Type is "passwords" or "all" && rules.Assignments.All(a => a.RuleId != r.Id)).Select(r => (r.Id, r.Name)).ToList();
        AllTags = customers.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private ScopeRow Row(string scope, Guid id, string name, string sub, string search, string[] tags, ScopedRule<PasswordRule> inherited)
        => new(scope, id, name, sub, search, tags, rules.Own(scope, id) is not null, rules.Own(scope, id) ?? inherited.Rule, $"{inherited.From}: {(inherited.Rule.Enabled ? "an" : "aus")}");

    public async Task<IActionResult> OnPostAsync(PasswordRule rule, CancellationToken ct)
    {
        if (Invalid(rule) is { } problem) return Problem(problem);
        var before = Describe(rules.Global);
        if (await rules.SaveAsync(db, PasswordRules.GlobalScope, Guid.Empty, rule, ct))
        {
            await audit.Compare("Globaler Standard", before, Describe(rules.Global)).WriteAsync("settings.passwords", null, Describe(rules.Global), ct);
            service.Wake();
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Eigene Regel eines Kunden, Standorts, Geräts oder einer Zuweisung setzen oder entfernen.</summary>
    public async Task<IActionResult> OnPostScopeAsync(string? scope, Guid id, bool own, PasswordRule rule, string? back, CancellationToken ct)
    {
        if (own && Invalid(rule) is { } problem) return Problem(problem);
        (string Name, AuditTarget Target)? found = scope switch
        {
            PasswordRules.Customer when await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } c => (c.Name, c),
            PasswordRules.Site when await db.Sites.AsNoTracking().Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s => (s.Name, s),
            PasswordRules.Device when await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } d => (d.Hostname, d),
            PasswordRules.Assignment when await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, id, ct) is { } r => (r.Name, r.Entity),
            _ => null,
        };
        if (found is not { } hit) return NotFound();
        var assignment = scope == PasswordRules.Assignment;
        var before = rules.Own(scope!, id) is { } was ? Describe(was) : "erbt";
        if (await rules.SaveAsync(db, scope!, id, own ? rule : null, ct))
        {
            await audit.Compare("Admin-Kennwörter", before, own ? Describe(rule.Clean()) : "erbt").WriteAsync(scope + ".passwords", hit.Target, own ? $"eigene Regel: {Describe(rule.Clean())}" : assignment ? "entfernt" : "erbt", ct);
            service.Wake();
        }
        Message = own ? $"Admin-Kennwörter für „{hit.Name}“ gespeichert." : assignment ? $"Regel für die Zuweisung „{hit.Name}“ entfernt." : $"„{hit.Name}“ erbt die Regel für Admin-Kennwörter.";
        return Url.IsLocalUrl(back) ? LocalRedirect(back!) : RedirectToPage();
    }

    internal static string? Invalid(PasswordRule rule)
        => rule.Mode != PasswordRule.Existing ? AdminAccountStates.IsOwnName(rule.OwnName?.Trim()) ? null
                : "Diesen Namen kann das eigene Admin-Konto nicht haben. Erlaubt sind bis zu 20 Buchstaben ohne Umlaute, Ziffern, - und _, vorne ein Buchstabe. Namen wie Administrator, admin oder root gehen nicht."
            : string.IsNullOrWhiteSpace(rule.Account) ? "Nenne das vorhandene Konto, dessen Kennwort wechseln soll."
            : rule.Account.Trim() is var a && (a.Length > 20 || a.Any(c => c < ' ' || "\"/\\[]:;|=,+*?<>@".Contains(c))) ? "Der Name des Kontos enthält unerlaubte Zeichen oder ist länger als 20 Zeichen." : null;

    private RedirectToPageResult Problem(string message) { TempData["Problem"] = message; return RedirectToPage(); }

    internal static string Describe(PasswordRule r)
        => !r.Enabled ? "aus" : $"ein, Konto: {(r.Mode == PasswordRule.Existing ? $"„{r.Account}“ unter Windows" : $"eigenes „{r.OwnName}“")}, regelmäßig: {PasswordRule.DaysText(r.Days)}, nach dem Ansehen: {PasswordRule.HoursText(r.Hours)}, {r.Length} Zeichen, Grund angeben: {(r.AskReason ? "ja" : "nein")}"
            + (r.Mode == PasswordRule.Existing || !r.Hide && !r.OnDemand ? "" : $", {(r.Hide ? "ausgeblendet" : "")}{(r.Hide && r.OnDemand ? " und " : "")}{(r.OnDemand ? "nur bei Bedarf aktiv" : "")}, Freigabe {PasswordRule.MinutesText(r.OpenMinutes)}, ohne Verbindung: {(r.OfflineMinutes == 0 ? "nie" : "nach " + PasswordRule.MinutesText(r.OfflineMinutes))}");
}
