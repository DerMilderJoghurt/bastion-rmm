using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Editor einer Zuweisung (ab 0.28.0, mit mehreren Regeln und „Dann“ ab 0.70.2).</summary>
[RequirePermission(Permissions.AssignmentsView)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, ConditionLists lists, AssignmentUsage usage, AssignmentStore store, AssignmentActions actions, AssignmentReview review, AssignmentTransfer transfer, TemplateStore templates) : PageModel
{
    public const int PreviewLimit = 5000;

    public AssignmentRuleEntity Rule { get; private set; } = new();
    /// <summary>Schlüssel der Vorlage, die der Editor zeigt (ab 0.83.0), null = eine richtige Zuweisung.</summary>
    [BindProperty(SupportsGet = true)] public string? Template { get; set; }
    public bool CanEdit { get; private set; }
    public bool CanPilot { get; private set; }
    public bool CanGlobals { get; private set; }
    public bool IsGlobal { get; private set; }
    public bool CanScan { get; private set; }
    /// <summary>Wo diese Zuweisung verwendet wird, nach Art.</summary>
    public IReadOnlyList<UseGroup> UsedIn { get; private set; } = [];
    /// <summary>Zuweisungen, die von allen abhängen, also auch von dieser.</summary>
    public IReadOnlyList<AssignmentUse> Loose { get; private set; } = [];
    /// <summary>Zuweisungen, nach denen diese selbst fragt.</summary>
    public IReadOnlyList<AssignmentUse> Used { get; private set; } = [];
    public AssignmentPilot? Pilot { get; private set; }
    public IReadOnlyList<string> PilotDevices { get; private set; } = [];
    /// <summary>Der gespeicherte Stand, auch für die API (ab 0.93.0).</summary>
    public AssignmentState? State { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private string By => User.Identity?.Name ?? "";
    private static JsonResult Json(object value) => new(value, AssignmentState.Options);
    private static JsonResult Problem(string message) => Json(new { ok = false, message });

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        AssignmentState? draft = null;
        AssignmentRuleEntity? rule;
        if (Template is null) rule = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        else
        {
            if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEditTemplatelist)) return Forbid();
            if (await templates.FindAsync(TemplateStore.Assignment, Template, ct) is not var (title, _, json) || AssignmentState.Parse(json) is not { } saved) return NotFound();
            draft = saved with { Name = title };
            rule = new() { Name = title, Priority = draft.Priority, Type = draft.Type ?? "all", Active = draft.Active };
        }
        if (rule is null || rule.PilotOf is not null)
            // Die Einstellungsseiten kennen nur die Regel, nicht die Zuweisung.
            return await AssignmentTargets.FindAsync(db, id, ct) is { } target ? Redirect(target.Href) : rule?.PilotOf is { } original ? Redirect($"/assignments/{original}") : NotFound();
        Rule = rule;
        var access = await userAccess.GetAsync(ct);
        (CanEdit, CanPilot, CanGlobals) = (access.HasGlobal(Template is null ? Permissions.AssignmentsEditChange : Permissions.AssignmentsEditTemplates), Template is null && access.HasGlobal(Permissions.AssignmentsEditPilot), access.HasGlobal(Permissions.AssignmentsEditExceptions));
        CanScan = access.HasAny(Permissions.VulnerabilitiesManageScan);
        var uses = (await usage.LoadAsync(ct))[id].ToList();
        (UsedIn, Loose) = (AssignmentUsage.Grouped(uses), uses.Where(u => u.Loose).ToList());
        Used = await usage.UsedByAsync(id, ct);
        var (state, pilot) = draft is null ? await store.CurrentAsync(rule, ct) : (draft, null);
        State = state;
        var visible = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var options = await lists.LoadAsync(id, access, ct);
        if (pilot is not null)
        {
            Pilot = AssignmentPilot.Of(pilot);
            PilotDevices = [.. pilot.PilotDevices.Select(d => options.Devices.FirstOrDefault(x => x.Id == d)?.Name ?? "(gelöscht)").Order(StringComparer.CurrentCultureIgnoreCase)];
        }

        var globals = await GlobalExceptions.LoadAsync(db, ct);
        IsGlobal = globals.Any(e => e.Kind == "rule" && e.Id == id && (e.InRules || e.InPackages));
        DataJson = JsonSerializer.Serialize(new
        {
            id,
            template = Template,
            state,
            catalog = AssignmentFilter.Catalog(),
            types = AssignmentFilter.Types.Select(kv => new { key = kv.Key, label = Texts.Say(kv.Value.Label), description = Texts.Say(kv.Value.Description) }),
            kinds = actions.Kinds.Select(k => new { key = k.Key, label = Texts.Say(k.Label), hint = Texts.Say(k.Hint), type = k.Type, href = k.Href, here = k.Partial is not null, allowed = CanEdit && access.HasGlobal(k.Permission) }),
            customers = options.Customers,
            devices = options.Devices,
            rules = options.Rules,
            customFields = options.CustomFields, scripts = options.Scripts,
            tags = options.Tags,
            ownTags = (await db.AssignmentRules.AsNoTracking().Select(r => new { r.Tags, r.InheritedTags }).ToListAsync(ct)).SelectMany(r => r.Tags.Concat(r.InheritedTags)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase),
            globals = globals.Where(e => e.InRules).Select(e => new { kind = e.Kind, id = e.Id, tag = e.Tag, note = e.Note, forRules = e.InRules, forPackages = e.InPackages }),
            // Diese Zuweisung ist selbst eine globale Ausnahme, für sie gelten die anderen nicht.
            isGlobal = IsGlobal,
            canEdit = CanEdit,
            canPilot = CanPilot,
            canGlobals = CanGlobals,
            today = AssignmentBranches.Today,
            zone = ScheduleZone.Name(TimeZoneInfo.Local),
        }, AssignmentState.Options);
        return Page();
    }

    /// <summary>Beide Richtungen für die API (ab 0.98.0): wo die Zuweisung verwendet wird und welche anderen sie selbst verwendet.</summary>
    public async Task<IActionResult> OnGetLinksAsync(Guid id, CancellationToken ct)
    {
        if (!await db.AssignmentRules.AnyAsync(r => r.Id == id && r.PilotOf == null, ct)) return NotFound();
        var uses = (await usage.LoadAsync(ct))[id].ToList();
        static object View(AssignmentUse u) => new { u.Name, u.Href, u.Note, u.Type, u.Active, any = u.Loose };
        return Json(new { usedIn = AssignmentUsage.Grouped(uses).Select(g => new { kind = g.Label, places = g.Places }), dependsOnAll = uses.Where(u => u.Loose).Select(View), uses = (await usage.UsedByAsync(id, ct)).Select(View) });
    }

    private async Task<(AssignmentRuleEntity? Rule, AssignmentState? State, IActionResult? Denied)> InputAsync(Guid id, AssignmentState? input, string? right, CancellationToken ct)
    {
        if (right is not null && !(await userAccess.GetAsync(ct)).HasGlobal(right)) return (null, null, Forbid());
        var rule = Template is not null ? new() :  await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct);
        if (rule is null) return (null, null, Problem("Die Zuweisung gibt es nicht mehr."));
        var (state, problem) = await store.CheckAsync(id, input, By, ct);
        return state is null ? (null, null, Problem(problem!)) : (rule, state, null);
    }

    public async Task<IActionResult> OnPostPreviewAsync(Guid id, [FromBody] AssignmentState input, CancellationToken ct)
    {
        // Ein leerer Name stört die Vorschau nicht.
        var (_, state, denied) = await InputAsync(id, string.IsNullOrWhiteSpace(input.Name) ? input with { Name = "?" } : input, null, ct);
        if (state is null) return denied!;
        var result = await review.PreviewAsync(id, state, ct);
        return Json(new { ok = true, matched = result.Matched, total = result.Total, devices = (Template is null ? result.Devices : result.Devices.Select(d => d with { Change = null })).OrderBy(d => d.Change is null).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Take(PreviewLimit), rules = result.Rules, conflicts = result.Conflicts });
    }

    /// <summary>„Gerät prüfen“ mit dem Stand im Editor.</summary>
    public async Task<IActionResult> OnPostWhyAsync(Guid id, Guid device, [FromBody] AssignmentState input, CancellationToken ct)
    {
        var (_, state, denied) = await InputAsync(id, string.IsNullOrWhiteSpace(input.Name) ? input with { Name = "?" } : input, null, ct);
        if (state is null) return denied!;
        return await review.WhyAsync(id, state, device, ct) is { } why ? Json(new { ok = true, why }) : Problem("Das Gerät gibt es nicht oder du darfst es nicht sehen.");
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromBody] AssignmentState input, CancellationToken ct)
    {
        if (Template is not null)
            return !(await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEditTemplates) ? Forbid()
                : await templates.SaveAsync(Template, input, By, ct) is { } wrong ? Problem(wrong) : Json(new { ok = true, message = "Gespeichert. Zuweisungen, die es schon gibt, bleiben, wie sie sind." });
        var (rule, state, denied) = await InputAsync(id, input, Permissions.AssignmentsEditChange, ct);
        if (rule is null) return denied!;
        var access = await userAccess.GetAsync(ct);
        // Läuft eine Testphase, zeigt der Editor die neue Fassung. Gespeichert wird dann auch nur sie, die Testgeräte und die Frist bleiben.
        if (await store.PilotAsync(id, ct) is { } pilot && AssignmentPilot.Of(pilot) is { } info)
        {
            var left = Math.Clamp((int)Math.Ceiling((info.EndUtc - DateTimeOffset.UtcNow).TotalDays), 1, AssignmentPilot.MaxDays);
            if (await store.StartPilotAsync(rule, state!, [.. pilot.PilotDevices], left, access, By, ct) is { } failed) return Problem(failed);
            return Json(new { ok = true, message = "Gespeichert. Die Änderung gilt weiter nur auf den Testgeräten." });
        }
        return await store.SaveAsync(rule, state!, access, By, ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = "Gespeichert." });
    }

    public sealed record PilotInput(AssignmentState? State, List<Guid>? Devices, int Days);

    public async Task<IActionResult> OnPostPilotAsync(Guid id, [FromBody] PilotInput input, CancellationToken ct)
    {
        var (rule, state, denied) = await InputAsync(id, input.State, Permissions.AssignmentsEditPilot, ct);
        if (rule is null) return denied!;
        return await store.StartPilotAsync(rule, state!, input.Devices ?? [], input.Days, await userAccess.GetAsync(ct), By, ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = "Die Testphase läuft." });
    }

    public async Task<IActionResult> OnPostEndPilotAsync(Guid id, bool keep, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.AssignmentsEditPilot)) return Forbid();
        if (await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } rule) return Problem("Die Zuweisung gibt es nicht mehr.");
        return await store.EndPilotAsync(rule, keep, access, By, ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = keep ? "Die Änderung gilt jetzt für alle Geräte." : "Testphase abgebrochen, die bisherige Fassung gilt wieder überall." });
    }

    // ---- „Dann“ ----
    /// <summary>Formular einer Aktion, dasselbe wie auf ihrer Einstellungsseite.</summary>
    public async Task<IActionResult> OnPostActionFormAsync(string kind, string? json, CancellationToken ct)
        => actions.Find(kind) is { Partial: { } partial } action && (await userAccess.GetAsync(ct)).HasGlobal(action.Permission) ? Partial(partial, action.Model(json)) : NotFound();

    /// <summary>Prüft die Angaben aus dem Formular. Gespeichert wird erst mit der Zuweisung.</summary>
    public async Task<IActionResult> OnPostActionReadAsync(string kind, string? before, CancellationToken ct)
    {
        if (actions.Find(kind) is not { Partial: not null } action || !(await userAccess.GetAsync(ct)).HasGlobal(action.Permission)) return NotFound();
        var (json, problem) = action.Read(Request.Form, before);
        return json is null ? Problem(problem!) : Json(new { ok = true, json, summary = action.Summary(json) });
    }

    // ---- Verlauf und Datei ----
    public async Task<IActionResult> OnGetVersionsAsync(Guid id, CancellationToken ct)
        => Json((await db.AssignmentVersions.AsNoTracking().Where(v => v.AssignmentId == id).OrderByDescending(v => v.SavedUtc).ThenByDescending(v => v.Id).Take(AssignmentStore.KeepVersions).ToListAsync(ct))
            .Select(v => new { id = v.Id, at = v.SavedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), by = v.SavedBy, summary = v.Summary, state = AssignmentState.Parse(v.Json) }));

    public async Task<IActionResult> OnGetExportAsync(Guid id, CancellationToken ct)
        => await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct) is { } rule
            ? File(Encoding.UTF8.GetBytes(await transfer.ExportAsync([rule], ct)), "application/json", FileName(rule.Name)) : NotFound();

    internal static string FileName(string name) => $"zuweisung-{string.Concat(name.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')).Trim('-')}.json";

    /// <summary>Felder, für die es beim Tippen Vorschläge gibt.</summary>

    public async Task<IActionResult> OnGetSuggestAsync(string? field, string? key, string? q, CancellationToken ct) => new JsonResult(await lists.SuggestAsync(field, key, q, ct));
}
