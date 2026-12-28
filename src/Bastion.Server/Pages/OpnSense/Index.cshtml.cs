using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Firewalls;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.OpnSense;

/// <summary>Alle OPNsense auf einen Blick (ab 0.85.0): Updates in Wellen und Vorlagen für mehrere Firewalls.</summary>
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AgentConnectionTracker tracker, OpnRuns runs, RemoteGate gate, AuditLog audit, TimeProvider time) : PageModel
{
    public bool CanManage { get; private set; }
    public bool CanUpdate { get; private set; }
    public bool CanBackup { get; private set; }

    private static JsonResult Answer(bool ok, string message) => new(new { ok, message = Texts.Say(message) });
    private string Who => User.Identity?.Name ?? "Bastion";

    private async Task<EffectiveAccess?> AccessAsync(string permission, CancellationToken ct) => await userAccess.GetAsync(ct) is var a && a.HasAny(permission) ? a : null;
    /// <summary>Updates haben ihr eigenes Recht, das an jedem Gerät gilt.</summary>
    private static string RightOf(string kind) => kind == OpnRuns.Update ? Permissions.UpdatesInstallNow : Permissions.OpnSenseManageApply;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (await AccessAsync(Permissions.DevicesViewOpnsense, ct) is not { } access) return Forbid();
        (CanManage, CanUpdate, CanBackup) = (access.HasAny(Permissions.Any.OpnSenseManage), access.HasAny(Permissions.UpdatesInstallNow), access.HasAny(Permissions.ConfigBackupCreate));
        return Page();
    }

    public async Task<IActionResult> OnGetDataAsync(CancellationToken ct)
    {
        if (await AccessAsync(Permissions.DevicesViewOpnsense, ct) is not { } access) return Forbid();
        var list = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesViewOpnsense).Join(db.Firewalls.AsNoTracking().Where(f => f.DataJson != null), a => a.Id, f => f.AgentId, (a, f) => new
        {
            a.Id, a.Hostname, CustomerId = (Guid?)a.Site!.CustomerId, Customer = a.Site.Customer!.Name, Site = a.Site.Name, a.ConfigBackupOff, f.Version, f.DataJson, f.AtUtc, f.Problem, f.PendingJson, f.Flow, Backup = db.ConfigBackups.Where(b => b.AgentId == a.Id).Max(b => (DateTimeOffset?)b.AtUtc),
        }).ToListAsync(ct);
        var ids = list.Select(f => f.Id).ToHashSet();
        var areas = (await db.AgentSnapshots.AsNoTracking().Where(s => ids.Contains(s.AgentId) && (s.Kind == "opn.system" || s.Kind == "opn.gateways" || s.Kind == "opn.vpn")).ToListAsync(ct)).ToLookup(s => (s.AgentId, s.Kind), s => AreaRows.Read(s.DataJson).ToList());
        List<Dictionary<string, object>> Area(Guid id, string kind) => areas[(id, kind)].FirstOrDefault() ?? [];
        var manage = access.HasAny(Permissions.OpnSenseManageTemplates) || access.HasAny(Permissions.OpnSenseManageApply);
        return new JsonResult(new
        {
            firewalls = list.OrderBy(f => f.Hostname, StringComparer.OrdinalIgnoreCase).Select(f =>
            {
                var (state, system, vpn) = (OpnState.Parse(f.DataJson), Area(f.Id, "opn.system"), Area(f.Id, "opn.vpn"));
                string? Value(string title) => system.FirstOrDefault(r => r.GetValueOrDefault("title") as string == title)?.GetValueOrDefault("value")?.ToString();
                return new
                {
                    id = f.Id, name = f.Hostname, customer = f.Customer, site = f.Site, version = f.Version, online = tracker.IsConnected(f.Id), at = f.AtUtc, problem = f.Problem, backup = f.Backup, backupOff = f.ConfigBackupOff, flow = f.Flow, pending = OpnPending.Parse(f.PendingJson)?.State,
                    // Steht so im Inventar der Firewall („3 verfügbar“).
                    updates = Value("Updates") is { } text ? OpnState.Number(text.Split(' ')[0]) : (long?)null, major = Value("Nächste Hauptversion"),
                    down = Area(f.Id, "opn.gateways").Where(g => g.GetValueOrDefault("tone") as string == "bad").Select(g => g.GetValueOrDefault("title")),
                    rules = state?.Part("rules")?.Rows?.Count ?? 0, legacy = state is null ? 0 : OpnPlans.LegacyRows(state).Count(), vpn = vpn.Count, connected = vpn.Count(v => v.GetValueOrDefault("tone") as string == "ok"),
                    manage = access.Has(Permissions.OpnSenseManageApply, f.CustomerId), update = access.Has(Permissions.UpdatesInstallNow, f.CustomerId), save = access.Has(Permissions.ConfigBackupCreate, f.CustomerId),
                };
            }),
            templates = manage ? (await RunTemplates.ListAsync(db.FirewallTemplates, OpnSamples.Shipped, ct, gone: true)).Select(t => new { id = t.Id, name = t.Name, description = t.Description, at = t.AtUtc, by = t.By, builtIn = t.BuiltIn, changed = t.Changed, gone = t.Gone, asked = OpnRuns.Asked(t.Body), items = Shown(OpnRuns.Items(t.Body) ?? []) }) : [],
            // Für Einträge, die jemand in einer Vorlage von Hand anlegt.
            areas = manage ? OpnCatalog.Areas.Where(a => !a.Look).Select(a => new { key = a.Key, group = a.Group, label = a.Label, fields = a.Front.Concat(a.Columns).Distinct().Where(f => !OpnCatalog.IsInner(f)).Select(f => new { key = f, label = OpnCatalog.Label(a.Key, f) }), hidden = a.Only is var (field, value) ? new Dictionary<string, string> { [field] = value } : [] }) : [],
            holders = OpnRuns.KnownHolders, runs = await RunsAsync(access, ids, ct),
        });
    }

    /// <summary>Einträge einer Vorlage mit den Namen ihrer Felder.</summary>
    private static IEnumerable<object> Shown(IEnumerable<OpnItem> items) => items.Select(i => (Item: i, Area: OpnCatalog.Find(i.Area))).Where(i => i.Area is not null).Select(i => (object)new
    {
        area = i.Item.Area, label = i.Area!.Label, name = OpnPlans.Name(i.Area, i.Item.Values), values = i.Item.Values.Where(v => i.Area.Only?.Field != v.Key).Select(v => new { key = v.Key, label = OpnCatalog.Label(i.Area.Key, v.Key), value = v.Value }), hidden = i.Item.Values.Where(v => i.Area.Only?.Field == v.Key).ToDictionary(v => v.Key, v => v.Value),
    });

    /// <summary>Aufträge, von denen der Benutzer mindestens eine Firewall sehen darf. Die anderen darin zählen nur mit.</summary>
    private async Task<IEnumerable<object>> RunsAsync(EffectiveAccess access, HashSet<Guid> visible, CancellationToken ct)
        => (await db.FirewallRuns.AsNoTracking().OrderByDescending(r => r.CreatedUtc).Take(100).ToListAsync(ct)).Select(r => (Run: r, Plan: RunPlan.Parse(r.PlanJson))).Where(r => r.Plan is not null && (access.IsFullAccess || r.Plan.Items.Any(i => visible.Contains(i.Id)))).Select(r => r.Plan!.Show(r.Run, visible, access.HasAny(RightOf(r.Run.Kind))));

    public sealed record ItemInput(string? Area, Dictionary<string, string>? Values);
    public sealed record TemplateInput(Guid? Id, string? Name, string? Description, ItemInput[]? Items);
    public async Task<IActionResult> OnPostTemplateAsync([FromBody] TemplateInput input, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.OpnSenseManageTemplates, ct) is null) return Forbid();
        var name = Validation.Clean(input.Name, 100);
        if (name.Length == 0) return Answer(false, "Bitte einen Namen angeben.");
        if (input.Items is not { Length: > 0 and <= OpnPlans.MaxItems } given) return Answer(false, input.Items is { Length: > 0 } ? $"Höchstens {OpnPlans.MaxItems} Einträge je Vorlage." : "Die Vorlage enthält keine Einträge.");
        var items = new List<OpnItem>();
        foreach (var i in given)
        {
            if (OpnCatalog.Find(i.Area) is not { Look: false } area || i.Values is not { Count: > 0 and < 200 }) return BadRequest();
            // Vorlagen gelten für alle Kunden und stehen offen in der Datenbank, darin haben Kennwörter nichts verloren.
            if (i.Values.FirstOrDefault(v => OpnPlans.IsSecret(v.Key) && v.Value.Length > 0 && Placeholders.Asked(v.Value, []).Count == 0) is { Key: { } secret }) return Answer(false, $"„{OpnCatalog.Label(area.Key, secret)}“ gehört nicht in eine Vorlage. Nimm einen Platzhalter wie {{{{Kennwort}}}}, danach fragt Bastion beim Anwenden.");
            items.Add(new(area.Key, i.Values.ToDictionary(v => v.Key, v => v.Value.Replace("\0", "").Replace("\r", ""))));
        }
        var json = JsonSerializer.Serialize(items, OpnState.Json);
        if (json.Length > 500_000) return Answer(false, "Die Vorlage ist zu groß.");
        if (await RunTemplates.PutAsync(db.FirewallTemplates, OpnSamples.Shipped, input.Id, name, Validation.Clean(input.Description, 500), json, time.GetUtcNow(), Who, ct) is { } problem) return Answer(false, problem);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("opnsense.template", null, $"„{name}“ gespeichert", ct);
        return Answer(true, "Gespeichert.");
    }

    public async Task<IActionResult> OnPostTemplateDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.OpnSenseManageTemplates, ct) is null) return Forbid();
        if (await RunTemplates.DropAsync(db.FirewallTemplates, OpnSamples.Shipped, id, time.GetUtcNow(), Who, ct) is not { } name) return Answer(false, RunTemplates.Missing);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("opnsense.template", null, $"„{name}“ gelöscht", ct);
        return Answer(true, $"„{name}“ gelöscht.");
    }

    /// <summary>Holt das Original einer mitgelieferten Vorlage zurück, auch einer gelöschten (ab 0.97.2).</summary>
    public async Task<IActionResult> OnPostTemplateResetAsync(Guid id, CancellationToken ct)
    {
        if (await AccessAsync(Permissions.OpnSenseManageTemplates, ct) is null) return Forbid();
        if (await RunTemplates.ResetAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct) is not { } name) return Answer(false, RunTemplates.Missing);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("opnsense.template", null, $"„{name}“ zurückgesetzt", ct);
        return Answer(true, "Das Original gilt wieder.");
    }

    public sealed record RunInput(string? Kind, Guid[]? Ids, Guid? Template, Dictionary<string, string>? Values, int First, int Pause, bool Stop, bool Major, DateTimeOffset? Start);
    public async Task<IActionResult> OnPostRunAsync([FromBody] RunInput input, CancellationToken ct)
    {
        if (input.Kind is not (OpnRuns.Update or OpnRuns.Template) || await AccessAsync(RightOf(input.Kind), ct) is not { } access) return Forbid();
        var (update, ids) = (input.Kind == OpnRuns.Update, (input.Ids ?? []).Distinct().ToList());
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site), access, RightOf(input.Kind)).Where(a => ids.Contains(a.Id) && db.Firewalls.Any(f => f.AgentId == a.Id)).ToListAsync(ct);
        if (agents.Count != ids.Count) return Answer(false, "Für einige der gewählten Firewalls fehlt dir das Recht.");
        if (!update) foreach (var a in agents) if (await gate.DenyAsync(a, ct, RemoteFunctions.Router) is { } locked) return Answer(false, $"{a.Hostname}: {locked}");
        var template = update ? null : await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, input.Template, ct);
        if (!update && template is null) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        // In der Reihenfolge, in der sie gewählt sind: Die erste probiert es aus.
        agents = [.. agents.OrderBy(a => ids.IndexOf(a.Id))];
        var start = input.Start is { } at && at > time.GetUtcNow() ? at.ToUniversalTime() : (DateTimeOffset?)null;
        var plan = new RunPlan([], template?.Body, PauseMinutes: Math.Clamp(input.Pause, 0, 7 * 1440), StopOnError: input.Stop, Major: update && input.Major);
        var (run, problem) = await runs.CreateAsync(db, input.Kind, template?.Name ?? (input.Major ? "Neue Hauptversion installieren" : "OPNsense aktualisieren"), agents, plan, input.Values, Math.Clamp(input.First, 1, 500), start, Who, ct);
        if (run is null) return Answer(false, problem!);
        foreach (var a in agents) await audit.WriteAsync("opnsense.run", a, $"Auftrag „{run.Title}“ für {agents.Count} Firewalls erstellt", ct);
        return Answer(true, start is null ? "Der Auftrag läuft." : "Der Auftrag ist geplant.");
    }

    public async Task<IActionResult> OnPostSwitchAsync(Guid id, string? state, CancellationToken ct)
    {
        if (state is not ("running" or "paused" or "stopped") || await MayRunAsync(id, ct) is not { } run) return Forbid();
        if (!await runs.SwitchAsync(db, id, state, ct)) return Answer(false, "Dieser Auftrag ist schon beendet.");
        await audit.WriteAsync("opnsense.run", null, $"„{run.Title}“ {(state == "running" ? "fortgesetzt" : state == "paused" ? "angehalten" : "beendet")}", ct);
        return Answer(true, state == "running" ? "Der Auftrag läuft weiter." : state == "paused" ? "Der Auftrag ist angehalten." : "Der Auftrag ist beendet.");
    }

    public async Task<IActionResult> OnPostRunDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await MayRunAsync(id, ct) is not { } run) return Forbid();
        if (run.EndedUtc is null) return Answer(false, "Beende den Auftrag zuerst.");
        await db.FirewallRuns.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return Answer(true, "Gelöscht.");
    }

    /// <summary>Einen Auftrag steuern darf, wer das Recht an allen Firewalls darin hat.</summary>
    private async Task<FirewallRunEntity?> MayRunAsync(Guid id, CancellationToken ct)
    {
        var run = await db.FirewallRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is null || RunPlan.Parse(run.PlanJson) is not { } plan || await AccessAsync(RightOf(run.Kind), ct) is not { } access) return null;
        var ids = plan.Items.Select(i => i.Id).ToList();
        var customers = await db.Agents.Where(a => ids.Contains(a.Id)).Select(a => (Guid?)a.Site!.CustomerId).Distinct().ToListAsync(ct);
        return customers.All(c => access.Has(RightOf(run.Kind), c)) ? run : null;
    }
}
