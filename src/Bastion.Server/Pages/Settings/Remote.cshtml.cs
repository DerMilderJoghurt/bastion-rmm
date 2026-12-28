using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Erlaubte Funktionen, Frage und Meldung bei der Fernwartung, global, je Zuweisung, Kunde, Standort und Gerät (ab 0.65.0).</summary>
[RequirePermission(Permissions.SettingsRemoteView, global: true, Change = Permissions.SettingsRemote)]
public sealed class RemoteModel(BastionDbContext db, RemoteRules remoteRules, Bastion.Server.RustDesk.RustDeskService rustDesk, Background.ToolSettings tools, AuditLog audit) : PageModel
{
    /// <param name="Scope">customer, site, device oder network.</param>
    /// <param name="Groups">Gerätearten, um die es hier geht, siehe <see cref="RemoteFunctions.Groups"/>.</param>
    /// <param name="Own">Eigene Regel, null = erbt alles.</param>
    /// <param name="Now">Was hier insgesamt gilt.</param>
    /// <param name="Above">Was ohne eigene Regel gilt.</param>
    public sealed record ScopeRow(string Scope, Guid Id, string Name, string Sub, string Search, string[] Tags, string Groups, RemoteRule? Own, RemoteSource Now, RemoteSource Above);
    public sealed record AssignmentRow(Guid Id, string Name, int Priority, bool Active, int Devices, RemoteRule Rule);

    /// <summary>Die Felder einer Regel, für das globale Formular und den Dialog.</summary>
    /// <param name="Inherited">Was eine Ebene darüber gilt. null = globaler Standard, dort gibt es nichts zu erben.</param>
    public sealed record Fields(RemoteRule Rule, RemoteSource? Inherited = null, string Groups = RemoteFunctions.AllGroups);

    /// <summary>Geerbtes für den Dialog in den Einstellungen (js/agent-interface.js).</summary>
    public static string Above(RemoteSource source) => Languages.Texts.Json(new { locks = source.Locks ?? new Dictionary<string, string>(), source.Rule.Declutter, source.Rule.LockServer, source.Rule.ShowDuration, access = $"{source.From}: {source.Rule.Summary}" });

    public int ToolDays => tools.Days;
    public RemoteRule Global => remoteRules.Global;
    public IReadOnlyDictionary<string, string>? GlobalLocks => remoteRules.ForGlobal.Locks;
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
        var devices = await db.Agents.AsNoTracking().Where(a => a.RemoteRuleJson != null && a.RemovalRequestedUtc == null).Include(a => a.Site).ThenInclude(s => s!.Customer).OrderBy(a => a.Hostname).WithoutInventory().ToListAsync(ct);
        var network = await db.NetworkDevices.AsNoTracking().Where(d => d.RemoteRuleJson != null).Include(d => d.Site).Include(d => d.Customer).OrderBy(d => d.Name).ToListAsync(ct);
        var assigned = await remoteRules.AssignedAsync(db, db.Agents, ct);
        var rules = await Bastion.Server.Assignments.AssignmentTargets.LoadAsync(db, ct);

        List<ScopeRow> rows = [];
        foreach (var c in customers)
            rows.Add(new("customer", c.Id, c.Name, "", c.Number, c.Tags, RemoteFunctions.AllGroups, RemoteRule.Parse(c.RemoteRuleJson), remoteRules.ForCustomer(c), remoteRules.ForGlobal));
        foreach (var s in sites)
            rows.Add(new("site", s.Id, s.Name, s.Customer!.Name, s.Customer.Name + " " + s.Customer.Number, s.Customer.Tags, RemoteFunctions.AllGroups, RemoteRule.Parse(s.RemoteRuleJson), remoteRules.ForSite(s), remoteRules.ForSite(s, inherited: true)));
        var (now, above) = (await remoteRules.ResolveAsync(db, devices, ct), await remoteRules.ResolveAsync(db, devices, ct, inherited: true));
        foreach (var d in devices)
        {
            var place = d.Site is { } at ? $"{at.Customer!.Name} · {at.Name}" : "Nicht zugeordnet";
            rows.Add(new("device", d.Id, d.Hostname, place, place, d.Site?.Customer?.Tags ?? [], RemoteFunctions.GroupOf(d).ToString(), RemoteRule.Parse(d.RemoteRuleJson), now[d.Id], above[d.Id]));
        }
        (now, above) = (await remoteRules.ResolveAsync(db, network, ct), await remoteRules.ResolveAsync(db, network, ct, inherited: true));
        foreach (var d in network)
        {
            var place = string.Join(" · ", new[] { "Netzwerkgerät", d.Customer?.Name, d.Site?.Name }.OfType<string>());
            rows.Add(new("network", d.Id, d.Name, place, place, d.Customer?.Tags ?? [], "n", RemoteRule.Parse(d.RemoteRuleJson), now[d.Id], above[d.Id]));
        }
        Rows = rows;
        Assigned = rules.Join(remoteRules.Assignments, r => r.Id, a => a.RuleId, (r, a) => new AssignmentRow(r.Id, r.Name, r.Priority, r.Active, assigned.Values.Count(v => v == r.Id), a.Rule))
            .OrderByDescending(r => r.Priority).ThenBy(r => r.Name).ToList();
        Available = rules.Where(r => r.Type is "remote" or "all" && remoteRules.Assignments.All(a => a.RuleId != r.Id)).Select(r => (r.Id, r.Name)).ToList();
        AllTags = customers.SelectMany(c => c.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Liest das Formular aus _RemoteRule.cshtml. Was fehlt, weil es ausgegraut ist, behält seinen bisherigen Wert.</summary>
    /// <param name="global">Globaler Standard: Schalter statt „Erbt“.</param>
    internal static RemoteRule Read(IFormCollection form, RemoteRule before, bool global)
    {
        string? Text(string name) => form[name].FirstOrDefault();
        bool On(string name) => form[name].Contains("true");
        bool? Own(string name, bool? old) => global ? On(name) : !form.ContainsKey(name) ? old : Text(name) switch { "1" => true, "0" => false, _ => null };
        // Eine Seite von vor dem Update kennt die Funktionen oder die Spalte für Netzwerkgeräte mit Agent noch nicht, sie soll nicht alles sperren.
        var known = form.ContainsKey("functions");
        var all = Text("functions") == "2";
        Dictionary<string, bool> allow = [];
        foreach (var key in RemoteFunctions.Keys)
        {
            bool? old = before.Allow?.TryGetValue(key, out var v) == true ? v : null;
            if ((known && (all || key[0] != RemoteFunctions.AgentNetwork) ? Own("fn." + key, old) : old) is { } value) allow[key] = value;
        }
        var inherit = !global && On("inheritAccess");
        var rule = inherit ? before with { InheritAccess = true } : before with
        {
            InheritAccess = false, Access = Text("access") ?? before.Access, ServerAccess = Text("serverAccess") ?? before.ServerAccess, Seconds = int.TryParse(Text("seconds"), out var seconds) ? seconds : before.Seconds,
            Timeout = Text("timeout") ?? before.Timeout, Nobody = On("nobody"), Notice = On("notice"),
        };
        return (rule with { Allow = allow, Declutter = known ? Own("declutter", before.Declutter) : before.Declutter, LockServer = known ? Own("lockServer", before.LockServer) : before.LockServer, ShowDuration = known ? Own("showDuration", before.ShowDuration) : before.ShowDuration }).Clean();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var rule = Read(await Request.ReadFormAsync(ct), Global, global: true).AsGlobal();
        if (rule.ToJson() != Global.ToJson())
        {
            var before = Global.Describe();
            await remoteRules.SaveAsync(db, rule, ct);
            await rustDesk.RemoteChangedAsync(db, ct);
            await audit.Compare("Globaler Standard", before, rule.Describe()).WriteAsync("settings.remote", null, rule.Describe(), ct);
        }
        Message = "Globaler Standard gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Wie oft Geräte nach neueren Fassungen der Werkzeuge im Hintergrundmodus sehen.</summary>
    public async Task<IActionResult> OnPostToolsAsync(int toolDays, CancellationToken ct)
    {
        if (!Background.ToolSettings.IsValid(toolDays)) return BadRequest();
        if (toolDays != tools.Days)
        {
            var before = tools.Days;
            await tools.SaveAsync(db, toolDays, ct);
            await audit.Compare("Tools aktualisieren", Background.ToolSettings.Text(before), Background.ToolSettings.Text(toolDays)).WriteAsync("settings.background", null, Background.ToolSettings.Text(toolDays), ct);
        }
        Message = "Tool-Updates gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Eigene Regel eines Kunden, Standorts, Geräts, Netzwerkgeräts oder einer Zuweisung setzen oder entfernen.</summary>
    public async Task<IActionResult> OnPostScopeAsync(string? scope, Guid id, bool own, string? back, CancellationToken ct)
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
            case "network" when await db.NetworkDevices.FirstOrDefaultAsync(d => d.Id == id, ct) is { } n:
                (name, target, before, store) = (n.Name, n, n.RemoteRuleJson, json => n.RemoteRuleJson = json);
                break;
            case "assignment" when await Bastion.Server.Assignments.AssignmentTargets.FindAsync(db, id, ct) is { } r:
                (name, target, before) = (r.Name, r.Entity, remoteRules.Assignments.FirstOrDefault(a => a.RuleId == id)?.Rule.ToJson());
                break;
            default: return NotFound();
        }
        var rule = own ? Read(await Request.ReadFormAsync(ct), RemoteRule.Parse(before) ?? Global.AsNew(), global: false) : null;
        // Eine Regel, die alles erbt, ist keine.
        if (store is not null && rule?.SaysNothing == true) rule = null;
        if (before != rule?.ToJson())
        {
            if (store is null) await remoteRules.SaveAssignmentAsync(db, id, rule, ct);
            else
            {
                store(rule?.ToJson());
                await db.SaveChangesAsync(ct);
            }
            await rustDesk.RemoteChangedAsync(db, ct);
            await audit.WriteAsync((scope == "network" ? "netdevice" : scope) + ".remote", target, rule is null ? store is null ? "entfernt" : "erbt" : $"eigene Regel: {rule.Describe()}", ct);
        }
        Message = rule is not null ? $"Fernwartung für „{name}“ gespeichert." : store is null ? $"Regel für die Zuweisung „{name}“ entfernt." : $"„{name}“ erbt die Einstellungen der Fernwartung.";
        return Url.IsLocalUrl(back) ? LocalRedirect(back!) : RedirectToPage();
    }
}
