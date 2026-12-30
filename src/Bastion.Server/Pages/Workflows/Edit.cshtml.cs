using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Pages.Workflows;

/// <summary>Ein Workflow oder Baustein im Editor. „/workflows/new“ legt einen neuen an, auf Wunsch aus einer Vorlage. Gezeichnet wird in workflow-edit.js.</summary>
[RequirePermission(Permissions.WorkflowsView)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, WorkflowStore store, WorkflowVault vault, ScriptIndex scripts, ConditionLists lists, Updates.ExtensionCatalog extensions, AuditLog audit, TimeProvider time, Ai.AiStore ai, WorkflowInboxStore inbox) : PageModel
{
    public Guid? Id { get; private set; }
    public bool Block { get; private set; }
    public bool CanEdit { get; private set; }
    public string Name { get; private set; } = "";
    public string DataJson { get; private set; } = "{}";

    private static JsonResult Answer(bool ok, string message, object? extra = null) => IndexModel.Answer(ok, message, extra);
    private static Raw Say(string text) => new(text);

    /// <param name="template">Schlüssel einer Vorlage, nur bei „new“.</param>
    /// <param name="kind">„block“ legt einen Baustein an.</param>
    public async Task<IActionResult> OnGetAsync(string id, string? template, string? kind, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        CanEdit = access.HasGlobal(Permissions.WorkflowsEdit);
        WorkflowEntity? w = null;
        WorkflowTemplate? from = null;
        if (id == "new")
        {
            if (!CanEdit) return Forbid();
            from = WorkflowTemplates.List().FirstOrDefault(t => t.Key == template);
            Block = kind == WorkflowEntity.Block;
        }
        else
        {
            if (!Guid.TryParse(id, out var known) || (w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == known, ct)) is null) return NotFound();
            (Id, Block, Name) = (w.Id, w.Kind == WorkflowEntity.Block, w.Name);
        }
        var options = await lists.LoadAsync(null, access, ct);
        var owner = w?.OwnerId is { } o ? await db.Users.AsNoTracking().Where(u => u.Id == o).Select(u => u.Username).FirstOrDefaultAsync(ct) : null;
        object KindOf(WorkflowKind k) => new
        {
            k.Key, label = Texts.Say(k.Label), text = Texts.Say(k.Text), group = Texts.Say(k.Group), k.Icon, k.Disturbs, k.Device, locked = k.Rights?.FirstOrDefault(r => !access.HasAny(r)) is { } right ? Texts.Say(Permissions.LabelOf(right)) : null,
            // Ohne Anbieter lässt sich der KI-Schritt nicht wählen, ohne Postfach der Auslöser nicht.
            missing = k.Key == WorkflowCatalog.Ai && !ai.Ready ? Texts.Say("Dafür muss der KI-Chat eingerichtet sein.") : k.Key == WorkflowCatalog.Mail && !inbox.Current.Mail ? Texts.Say("Dafür muss unter Einstellungen › Workflows ein Postfach eingerichtet sein.") : null,
            asking = k.Ready is { } b ? Blocks.BlockCatalog.Asking(b) : null,
            fields = k.Fields.Select(f => new { f.Key, label = Texts.Say(f.Label), f.Type, f.Required, hint = Texts.Say(f.Hint), f.Usual, @if = f.If, choices = f.Choices?.Select(c => new[] { c.Value, Texts.Say(c.Label) }) }),
        };
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.Name != "").OrderBy(j => j.Name).Select(j => new { j.Id, j.Name }).ToListAsync(ct);
        var others = await db.Workflows.AsNoTracking().Where(x => w == null || x.Id != w.Id).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Kind, x.Tags }).ToListAsync(ct);
        DataJson = JsonSerializer.Serialize(new
        {
            id = Id, block = Block, canEdit = CanEdit, may = new { @switch = access.HasGlobal(Permissions.WorkflowsSwitch), run = access.HasAny(Permissions.WorkflowsRun), hook = access.HasGlobal(Permissions.WorkflowsHook) },
            state = w is null
                ? new { name = from is null ? "" : Texts.Say(from.Name), description = from is null ? "" : Texts.Say(from.Text), tags = from?.Tags.Select(Texts.Say).ToList() ?? [], minutes = from?.Minutes ?? 0, enabled = false, number = 0, definition = from is null ? new() : Translated(from.Definition), problem = (string?)null, @unchecked = false, origin = "own", updated = (long?)null, by = "", owner = "", hook = (long?)null, todo = from is null ? "" : Texts.Say(from.Todo) }
                : new { name = w.Name, description = w.Description, tags = w.Tags, minutes = w.Minutes, enabled = w.Enabled, number = w.Number, definition = store.Shown(w.DefinitionJson), problem = w.Problem is null ? null : Texts.Say(w.Problem), @unchecked = w.Unchecked, origin = w.Origin, updated = IndexModel.Ms((DateTimeOffset?)w.UpdatedUtc), by = w.UpdatedBy, owner = owner ?? "", hook = IndexModel.Ms(w.HookUtc), todo = "" },
            triggers = WorkflowCatalog.Triggers.Select(KindOf), steps = WorkflowCatalog.Steps.Where(k => !Block || k.Key != WorkflowCatalog.Each).Select(KindOf),
            placeholders = WorkflowCatalog.Placeholders.Select(p => new { p.Key, text = Texts.Say(p.Text) }),
            catalog = AssignmentFilter.Catalog(), customers = options.Customers, devices = options.Devices, rules = options.Rules, customFields = options.CustomFields, conditionScripts = options.Scripts, tags = options.Tags,
            lists = new
            {
                job = jobs, field = options.CustomFields.Select(f => new { f.Id, f.Name, f.Type, f.Options }), assignment = options.Rules.Select(r => new { r.Id, r.Name }), site = options.Customers.SelectMany(c => c.Sites.Select(s => new { s.Id, Name = $"{c.Name}, {s.Name}" })),
                role = await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name }).ToListAsync(ct), user = await db.Users.AsNoTracking().OrderBy(u => u.Username).Select(u => new { u.Id, Name = u.Username }).ToListAsync(ct),
                workflow = others.Where(x => x.Kind == WorkflowEntity.Whole).Select(x => new { x.Id, x.Name }), block = others.Where(x => x.Kind == WorkflowEntity.Block).Select(x => new { x.Id, x.Name }),
                script = scripts.All.Where(s => ScriptIndex.UnusableInWorkflow(s) is null).Select(s => new { s.Id, s.Name, outputs = s.Definition!.Outputs.Select(x => new { x.Name, x.Label }), secrets = s.Definition.Inputs.Where(x => x.Type == ScriptTypes.Password).Select(x => x.Name) }),
                model = ai.Active.SelectMany(p => Ai.AiStore.Read(p).Models.Select(m => new { Id = $"{p.Id}|{m}", Name = $"{p.Name}: {m}" })),
                controller = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.RolesJson != null).OrderBy(a => a.Hostname).Select(a => new { a.Id, Name = a.Hostname, a.RolesJson }).ToListAsync(ct)).Where(a => a.RolesJson!.Contains("AD-Domain-Services")).Select(a => new { a.Id, a.Name }),
                operation = access.HasGlobal(Permissions.WorkflowsEdit) ? Api.Operations.Rest.Where(WorkflowRules.Offers).Where(x => x.Permission is null || access.HasAny(x.Permission)).Select(x => new { Id = x.Id, Name = Texts.Say(x.Summary), danger = x.Danger }).OrderBy(x => x.Name).ToList() : [],
            },
            ownTags = others.SelectMany(x => x.Tags).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase), zone = TimeZoneInfo.Local.Id, direct = WorkflowCatalog.Direct, packageSources = Packages.PackageRules.Shown(extensions),
        }, WorkflowDefinition.Options);
        return Page();
    }

    /// <summary>Texte einer Vorlage in der Sprache des Benutzers, danach gehören sie ihm.</summary>
    private static WorkflowDefinition Translated(WorkflowDefinition d)
    {
        foreach (var s in d.Steps)
            foreach (var f in WorkflowCatalog.StepOf(s.Kind)?.Fields.Where(f => f.Fills) ?? [])
                if (s.With.GetValueOrDefault(f.Key) is { Length: > 0 } text) s.With[f.Key] = Texts.Say(text);
        foreach (var t in d.Triggers.Where(t => t.Kind == WorkflowCatalog.Button)) foreach (var key in t.With.Keys.ToList()) t.With[key] = Texts.Say(t.With[key]);
        foreach (var q in d.Questions) (q.Label, q.Choices) = (Texts.Say(q.Label), [.. q.Choices.Select(Texts.Say)]);
        return d;
    }

    public async Task<IActionResult> OnGetSuggestAsync(string? field, string? key, string? q, CancellationToken ct) => new JsonResult(await lists.SuggestAsync(field, key, q, ct));

    /// <summary>Der gespeicherte Stand für API und KI, Geheimnisse sind verdeckt.</summary>
    public async Task<IActionResult> OnGetStateAsync(string id, CancellationToken ct)
        => !Guid.TryParse(id, out var known) || await db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == known, ct) is not { } w ? Answer(false, WorkflowStore.Missing)
            : new JsonResult(new { ok = true, w.Id, w.Kind, w.Name, w.Description, w.Tags, w.Minutes, w.Enabled, @unchecked = w.Unchecked, w.Number, updated = w.UpdatedUtc, by = w.UpdatedBy, problem = w.Problem is null ? null : Texts.Say(w.Problem), definition = store.Shown(w.DefinitionJson) });

    private async Task<Guid?> KnownAsync(string id, CancellationToken ct) => Guid.TryParse(id, out var known) && await db.Workflows.AnyAsync(w => w.Id == known, ct) ? known : null;

    /// <param name="enable">Gleich einschalten.</param>
    public async Task<IActionResult> OnPostSaveAsync(string id, bool? enable, [FromBody] WorkflowInput? input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.WorkflowsEdit)) return IndexModel.Denied(Permissions.WorkflowsEdit);
        if (input?.Definition is null) return Answer(false, "Die Angaben fehlen.");
        var known = await KnownAsync(id, ct);
        if (known is null && id != "new") return Answer(false, WorkflowStore.Missing);
        // Was ein API-Key oder eine KI schreibt, ist ein Entwurf: aus und ungeprüft, bis es ein Mensch hier einschaltet.
        var draft = userAccess.ApiKeyId is not null ? "ai" : null;
        if (draft is not null) enable = null;
        if (enable is not null && !access.HasGlobal(Permissions.WorkflowsSwitch)) return IndexModel.Denied(Permissions.WorkflowsSwitch);
        try
        {
            // Wer beim Speichern ausschaltet, darf Unfertiges speichern.
            if (enable == false && known is { } off) await store.SwitchAsync(off, false, access, userAccess.UserId, userAccess.UserName, ct);
            var w = await store.SaveAsync(known, input, access, userAccess.UserId, userAccess.UserName, draft, ct);
            await audit.WriteAsync(known is null ? "workflow.created" : "workflow.changed", IndexModel.Target(w.Id, w.Name), $"Fassung {w.Number}", ct);
            string? problem = null;
            if (enable == true && !w.Enabled && w.Kind == WorkflowEntity.Whole)
                try { w = await store.SwitchAsync(w.Id, true, access, userAccess.UserId, userAccess.UserName, ct); await audit.WriteAsync("workflow.on", IndexModel.Target(w.Id, w.Name), ct: ct); }
                catch (ArgumentException e) { problem = e.Message; }
            return Answer(problem is null, problem is null ? draft is null ? "Gespeichert." : "Als Entwurf gespeichert. Einschalten geht nur in der Oberfläche." : $"Gespeichert, aber noch aus: {problem}", new { w.Id, w.Number, w.Enabled, definition = store.Shown(w.DefinitionJson), updated = IndexModel.Ms(w.UpdatedUtc), by = w.UpdatedBy });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    /// <summary>In Worten, wie viele Geräte passen, was fehlt und welche anderen Workflows widersprechen. Nimmt auch Unfertiges.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(string id, [FromBody] WorkflowInput? input, CancellationToken ct)
    {
        if (input?.Definition is null) return Answer(false, "Die Angaben fehlen.");
        var access = await userAccess.GetAsync(ct);
        var words = await WorkflowWords.LoadAsync(db, ct);
        try
        {
            var block = input.Kind == WorkflowEntity.Block;
            var d = WorkflowRules.Clean(input.Definition, block, input.Definition, vault, await AssignmentLoader.CustomTypesAsync(db, ct), false);
            var me = new WorkflowEntity { Id = await KnownAsync(id, ct) ?? Guid.Empty };
            var all = (await db.Workflows.AsNoTracking().ToListAsync(ct)).Select(w => (w, WorkflowDefinition.Parse(w.DefinitionJson)));
            int? hits = null, total = null;
            if (!block)
            {
                var filter = d.If ?? FilterNode.EmptyGroup();
                var matcher = await WorkflowMatcher.LoadAsync(db, [filter], UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => a.RemovalRequestedUtc == null), null, ct);
                (hits, total) = (matcher.Devices.Count(x => matcher.Matches(filter, x.Id)), matcher.Devices.Count());
            }
            object Item((string Title, string More) x) => new { title = Texts.Say(x.Title), more = Texts.Say(x.More) };
            var needs = WorkflowRules.Rights(d, await store.OthersAsync(ct));
            var plan = d.Triggers.Find(t => t.Kind == WorkflowCatalog.Schedule) is { } s ? WorkflowSchedule.Parse(s.With.GetValueOrDefault("plan")) : null;
            return new JsonResult(new
            {
                ok = true, words = Texts.Say(words.Whole(d, block)), hits, total, missing = WorkflowRules.Missing(d, words).Select(Texts.Say), conflicts = WorkflowRules.Conflicts(me, d, all, words).Select(c => new { c.Other.Id, text = Texts.Say(c.Text) }),
                lacks = needs.Where(n => !access.HasAny(n.Right)).Select(n => Texts.Say(Permissions.LabelOf(n.Right))), rights = needs.Select(n => Texts.Say(Permissions.LabelOf(n.Right))), next = plan is null ? null : IndexModel.Ms(plan.Next(time.GetUtcNow(), TimeZoneInfo.Local)),
                triggers = d.Triggers.Select(t => Item(words.Trigger(t))), steps = d.Steps.Select(x => new { x.Id, item = Item(words.Step(x)) }),
            });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    public sealed record TestInput(string? Name, WorkflowDefinition? Definition, List<Guid>? Devices, int Days = 30);

    public async Task<IActionResult> OnPostTestAsync(string id, [FromBody] TestInput? input, CancellationToken ct)
    {
        if (input?.Definition is null) return Answer(false, "Die Angaben fehlen.");
        try
        {
            var (rows, then, other, total) = await store.TestAsync(input.Definition, input.Name ?? "", input.Devices, await userAccess.GetAsync(ct), ct);
            return new JsonResult(new
            {
                ok = true, then, @else = other, total, rows = rows.Select(r => new { r.Id, name = Say(r.Name), place = Say(r.Place), r.Online, r.Branch, why = Texts.Say(r.Why), steps = r.Steps.Select(s => new { s.Number, s.Kind, title = Texts.Say(s.Title), text = Texts.Say(s.Text), note = s.Note is null ? null : Texts.Say(s.Note), s.Bad }) }),
            });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    /// <summary>Was in den letzten Tagen passiert wäre.</summary>
    public async Task<IActionResult> OnPostPastAsync(string id, [FromBody] TestInput? input, CancellationToken ct)
    {
        if (input?.Definition is null) return Answer(false, "Die Angaben fehlen.");
        try
        {
            var (rows, runs, unknown, cut) = await store.PastAsync(input.Definition, input.Days, await userAccess.GetAsync(ct), ct);
            return new JsonResult(new { ok = true, runs, devices = rows.Select(r => r.Device).Distinct().Count(), unknown = unknown.Select(Texts.Say), cut, rows = rows.Take(500).Select(r => new { at = IndexModel.Ms(r.At), r.Device, name = Say(r.Name), place = Say(r.Place), reason = Texts.Say(r.Reason), r.Hit }) });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    public async Task<IActionResult> OnGetVersionsAsync(string id, CancellationToken ct)
    {
        if (await KnownAsync(id, ct) is not { } known) return Answer(false, WorkflowStore.Missing);
        var words = await WorkflowWords.LoadAsync(db, ct);
        var list = await db.WorkflowVersions.AsNoTracking().Where(v => v.WorkflowId == known).OrderByDescending(v => v.Number).ToListAsync(ct);
        return new JsonResult(new { ok = true, versions = list.Select((v, i) => new { v.Id, v.Number, name = Say(v.Name), note = Say(v.Note), saved = IndexModel.Ms(v.SavedUtc), by = Say(v.SavedBy), current = i == 0, words = Texts.Say(words.Whole(WorkflowDefinition.Parse(v.DefinitionJson), v.Id == Guid.Empty)), definition = store.Shown(v.DefinitionJson) }) });
    }

    /// <summary>Holt eine frühere Fassung zurück, als neue Fassung. Eingeschaltet bleibt der Workflow nur, wenn sie vollständig ist.</summary>
    public async Task<IActionResult> OnPostRestoreAsync(string id, Guid version, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.WorkflowsEdit)) return IndexModel.Denied(Permissions.WorkflowsEdit);
        if (await KnownAsync(id, ct) is not { } known || await db.Workflows.AsNoTracking().FirstOrDefaultAsync(w => w.Id == known, ct) is not { } w) return Answer(false, WorkflowStore.Missing);
        if (await db.WorkflowVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == version && v.WorkflowId == known, ct) is not { } old) return Answer(false, "Diese Fassung gibt es nicht mehr.");
        try
        {
            // Geheimes der alten Fassung bleibt, wie es darin steht.
            w = await store.SaveAsync(known, new(w.Name, w.Description, w.Tags, w.Minutes, WorkflowDefinition.Parse(old.DefinitionJson), Note: $"Fassung {old.Number} zurückgeholt"), access, userAccess.UserId, userAccess.UserName, null, ct, WorkflowDefinition.Parse(old.DefinitionJson));
            await audit.WriteAsync("workflow.restored", IndexModel.Target(w.Id, w.Name), $"Fassung {old.Number}", ct);
            return Answer(true, $"Fassung {old.Number} gilt wieder.");
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }

    /// <summary>Neuer Schlüssel für die Webadresse. Bastion zeigt die Adresse nur dieses eine Mal.</summary>
    public async Task<IActionResult> OnPostHookAsync(string id, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.WorkflowsHook)) return IndexModel.Denied(Permissions.WorkflowsHook);
        if (await KnownAsync(id, ct) is not { } known) return Answer(false, "Speichere den Workflow zuerst.");
        try
        {
            var path = await store.HookAsync(known, ct);
            await audit.WriteAsync("workflow.hook", IndexModel.Target(known, (await db.Workflows.AsNoTracking().FirstAsync(w => w.Id == known, ct)).Name), ct: ct);
            Response.Headers.CacheControl = "no-store";
            return Answer(true, "Neue Webadresse erstellt. Die alte gilt nicht mehr.", new { path });
        }
        catch (ArgumentException e) { return Answer(false, e.Message); }
    }
}
