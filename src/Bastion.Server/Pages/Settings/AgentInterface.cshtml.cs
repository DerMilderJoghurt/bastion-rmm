using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Was das Agent-Fenster auf den Geräten zeigt, global, je Zuweisung, Kunde, Standort und Gerät (ab 0.54.0).</summary>
[RequirePermission(Permissions.SettingsAgentuiView, global: true, Change = Permissions.SettingsAgentui)]
public sealed class AgentInterfaceModel(BastionDbContext db, InterfaceSettings interfaces, AuditLog audit) : PageModel
{
    /// <param name="Scope">customer, site oder device.</param>
    /// <param name="Rule">Geltende Regel dieser Ebene, eigene oder geerbte.</param>
    /// <param name="From">Woher die geerbte Regel kommt.</param>
    public sealed record ScopeRow(string Scope, Guid Id, string Name, string Sub, string Search, string[] Tags, bool Own, InterfaceRule Rule, string From);
    public sealed record AssignmentRow(Guid Id, string Name, int Priority, bool Active, int Devices, InterfaceRule Rule);

    public static readonly IReadOnlyList<(string Key, string Label, string Hint)> Areas =
    [
        (InterfaceSections.Device, "Ihr Gerät", "System, Netzwerk und Agent, mit „Jetzt inventarisieren“"),
        (InterfaceSections.Hardware, "Hardware", "Prozessor, Arbeitsspeicher, Grafik und Laufwerke"),
        (InterfaceSections.Software, "Software", "Installierte Programme mit Suche"),
        (InterfaceSections.Search, "Dateisuche", "Findet Dateien nach dem Namen, nur dort, wo der Benutzer selbst Zugriff hat (ab Agent 0.66.0)"),
        (InterfaceSections.Tools, "Tools", "Öffnet Werkzeuge des Systems mit den Rechten des Benutzers"),
        (InterfaceSections.Updates, "Updates", "Windows und Linux: ausstehende Updates und Verlauf. Mac: Verlauf und der Weg zur Softwareupdate-Seite"),
        (InterfaceSections.Remote, "Fernwartung", "Zeigt, wer den Bildschirm sieht, und kann das beenden"),
        (InterfaceSections.Vpn, "VPN", "Nur auf PCs, von denen aus schon eine Verbindung aufgebaut wurde, nie auf Terminalservern"),
    ];

    /// <summary>Die Schalter einer Regel, für das globale Formular und den Dialog.</summary>
    public sealed record Switches(InterfaceRule Rule);

    public InterfaceRule Global => interfaces.Global;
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
        var devices = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).Where(a => a.AgentInterfaceJson != null && a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname).WithoutInventory().ToListAsync(ct);
        var assigned = await interfaces.AssignedAsync(db, db.Agents, ct);
        var rules = await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct);

        List<ScopeRow> rows = [];
        foreach (var c in customers)
            rows.Add(Row("customer", c.Id, c.Name, "", c.Number, c.Tags, c.AgentInterfaceJson, new(Global, "globaler Standard")));
        foreach (var s in sites)
            rows.Add(Row("site", s.Id, s.Name, s.Customer!.Name, s.Customer.Name + " " + s.Customer.Number, s.Customer.Tags, s.AgentInterfaceJson, interfaces.ForSite(s, inherited: true)));
        foreach (var d in devices)
        {
            var inherited = assigned.TryGetValue(d.Id, out var rule) && interfaces.Assignments.FirstOrDefault(a => a.RuleId == rule) is { } hit
                ? new InterfaceSource(hit.Rule, $"Zuweisung „{rules.FirstOrDefault(r => r.Id == rule)?.Name}“") : d.Site is { } site ? interfaces.ForSite(site) : new(Global, "globaler Standard");
            var place = d.Site is { } at ? $"{at.Customer!.Name} · {at.Name}" : "Nicht zugeordnet";
            rows.Add(Row("device", d.Id, d.Hostname, place, place, d.Site?.Customer?.Tags ?? [], d.AgentInterfaceJson, inherited));
        }
        Rows = rows;
        Assigned = rules.Join(interfaces.Assignments, r => r.Id, a => a.RuleId, (r, a) => new AssignmentRow(r.Id, r.Name, r.Priority, r.Active, assigned.Values.Count(v => v == r.Id), a.Rule))
            .OrderByDescending(r => r.Priority).ThenBy(r => r.Name).ToList();
        Available = rules.Where(r => r.Type is "interface" or "all" && interfaces.Assignments.All(a => a.RuleId != r.Id)).Select(r => (r.Id, r.Name)).ToList();
        AllTags = customers.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static ScopeRow Row(string scope, Guid id, string name, string sub, string search, string[] tags, string? json, InterfaceSource inherited)
        => new(scope, id, name, sub, search, tags, InterfaceRule.Parse(json) is not null, InterfaceRule.Parse(json) ?? inherited.Rule, $"{inherited.From}: {(inherited.Rule.Enabled ? "an" : "aus")}");

    public async Task<IActionResult> OnPostAsync(bool enabled, bool servers, bool terminals, bool userUpdates, bool pinned, bool desktop, bool startMenu, string[]? sections, string[]? order, CancellationToken ct)
    {
        var rule = Rule(enabled, servers, terminals, userUpdates, pinned, desktop, startMenu, sections, order);
        if (rule.ToJson() != Global.ToJson())
        {
            var before = Describe(Global);
            await interfaces.SaveAsync(db, rule, ct);
            await audit.Compare("Globaler Standard", before, Describe(rule)).WriteAsync("settings.interface", null, Describe(rule), ct);
            // Wo etwas Genaueres eingestellt ist, bleibt es dabei. Die Geräte bekommen dann nur noch einmal denselben Stand.
            await interfaces.PushAsync(db, db.Agents.Where(a => a.Site == null || a.Site.Customer!.AgentInterfaceJson == null), ct);
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Eigene Regel eines Kunden, Standorts, Geräts oder einer Zuweisung setzen oder entfernen.</summary>
    public async Task<IActionResult> OnPostScopeAsync(string? scope, Guid id, bool own, bool enabled, bool servers, bool terminals, bool userUpdates, bool pinned, bool desktop, bool startMenu, string[]? sections, string[]? order, string? back, CancellationToken ct)
    {
        var rule = own ? Rule(enabled, servers, terminals, userUpdates, pinned, desktop, startMenu, sections, order) : null;
        var json = rule?.ToJson();
        string name;
        AuditTarget? target;
        bool changed;
        IQueryable<AgentEntity>? affected = null;
        switch (scope)
        {
            case "customer" when await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct) is { } c:
                (name, target, changed) = (c.Name, c, c.AgentInterfaceJson != json);
                c.AgentInterfaceJson = json;
                affected = db.Agents.Where(a => a.Site != null && a.Site.CustomerId == id);
                break;
            case "site" when await db.Sites.Include(s => s.Customer).FirstOrDefaultAsync(s => s.Id == id, ct) is { } s:
                (name, target, changed) = (s.Name, s, s.AgentInterfaceJson != json);
                s.AgentInterfaceJson = json;
                affected = db.Agents.Where(a => a.SiteId == id);
                break;
            case "device" when await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct) is { } d:
                (name, target, changed) = (d.Hostname, d, d.AgentInterfaceJson != json);
                d.AgentInterfaceJson = json;
                affected = db.Agents.Where(a => a.Id == id);
                break;
            case "assignment" when await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, id, ct) is { } r:
                (name, target, changed) = (r.Name, r.Entity, interfaces.Assignments.FirstOrDefault(a => a.RuleId == id)?.Rule.ToJson() != json);
                break;
            default: return NotFound();
        }
        if (changed)
        {
            if (affected is null) await interfaces.SaveAssignmentAsync(db, id, rule, ct);
            else await db.SaveChangesAsync(ct);
            await audit.WriteAsync(scope + ".interface", target, rule is null ? affected is null ? "entfernt" : "erbt" : $"eigene Regel: {Describe(rule)}", ct);
            if (affected is not null) await interfaces.PushAsync(db, affected, ct);
        }
        Message = rule is not null ? $"Agent-Oberfläche für „{name}“ gespeichert." : affected is null ? $"Regel für die Zuweisung „{name}“ entfernt." : $"„{name}“ erbt die Agent-Oberfläche.";
        return Url.IsLocalUrl(back) ? LocalRedirect(back!) : RedirectToPage();
    }

    internal static InterfaceRule Rule(bool enabled, bool servers, bool terminals, bool userUpdates, bool pinned, bool desktop, bool startMenu, string[]? sections, string[]? order)
        => new InterfaceRule { Enabled = enabled, Servers = servers, Terminals = terminals, UserUpdates = userUpdates, Pinned = pinned, Desktop = desktop, StartMenu = startMenu, Sections = sections ?? [], Order = order }.Clean();

    internal static string Describe(InterfaceRule r)
        => $"{(r.Enabled ? "ein" : "aus")}, Server: {(r.Servers ? "ja" : "nein")}, Terminalserver: {(r.Terminals ? "ja" : "nein")}, Updates installieren: {(r.UserUpdates ? "ja" : "nein")}, Symbol immer sichtbar: {(r.Pinned ? "ja" : "nein")}, Verknüpfung auf dem Desktop: {(r.Desktop ? "ja" : "nein")}, im Startmenü: {(r.StartMenu ? "ja" : "nein")}, Bereiche: "
           + (r.Sections.Count == 0 ? "keine" : string.Join(", ", r.Sections.Select(s => Areas.First(a => a.Key == s).Label)));
}
