using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Editor einer Zuweisung (ab 0.28.0, mit mehreren Regeln und „Dann“ ab 0.70.2).</summary>
[RequirePermission(Permissions.AssignmentsView)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, IMemoryCache cache, AssignmentUsage usage, AssignmentStore store, AssignmentActions actions, AssignmentReview review, AssignmentTransfer transfer) : PageModel
{
    public const int PreviewLimit = 5000;
    public const int MaxPicks = 20000;

    public AssignmentRuleEntity Rule { get; private set; } = new();
    public bool CanEdit { get; private set; }
    public bool IsGlobal { get; private set; }
    public bool CanScan { get; private set; }
    /// <summary>Andere Zuweisungen, die nach dieser fragen.</summary>
    public IReadOnlyList<AssignmentUse> Uses { get; private set; } = [];
    /// <summary>Zuweisungen, nach denen diese selbst fragt.</summary>
    public IReadOnlyList<AssignmentUse> Used { get; private set; } = [];
    public AssignmentPilot? Pilot { get; private set; }
    public IReadOnlyList<string> PilotDevices { get; private set; } = [];
    public string DataJson { get; private set; } = "{}";

    private string By => User.Identity?.Name ?? "";
    private static JsonResult Json(object value) => new(value, AssignmentState.Options);
    private static JsonResult Problem(string message) => Json(new { ok = false, message });

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var rule = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null || rule.PilotOf is not null)
            // Die Einstellungsseiten kennen nur die Regel, nicht die Zuweisung.
            return await AssignmentTargets.FindAsync(db, id, ct) is { } target ? Redirect(target.Href) : rule?.PilotOf is { } original ? Redirect($"/assignments/{original}") : NotFound();
        Rule = rule;
        var access = await userAccess.GetAsync(ct);
        CanEdit = access.HasGlobal(Permissions.AssignmentsEdit);
        CanScan = access.HasAny(Permissions.VulnerabilitiesManage);
        Uses = (await usage.LoadAsync(ct))[id].Where(u => u.Type is not null).ToList();
        Used = await usage.UsedByAsync(id, ct);
        var (state, pilot) = await store.CurrentAsync(rule, ct);
        var visible = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        var devices = (await visible.Select(a => new { id = a.Id, name = a.Hostname, sub = a.Site == null ? null : a.Site.Customer!.Name }).Take(MaxPicks).ToListAsync(ct))
            .Concat(await NetworkDeviceService.Filter(db.NetworkDevices, access).AsNoTracking().Select(d => new { id = d.Id, name = d.Name, sub = d.Customer == null ? null : d.Customer.Name }).Take(MaxPicks).ToListAsync(ct))
            .OrderBy(d => d.name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (pilot is not null)
        {
            Pilot = AssignmentPilot.Of(pilot);
            PilotDevices = [.. pilot.PilotDevices.Select(d => devices.FirstOrDefault(x => x.id == d)?.name ?? "(gelöscht)").Order(StringComparer.CurrentCultureIgnoreCase)];
        }

        var customers = (await db.Customers.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new { id = c.Id, name = c.Name, number = (string?)c.Number, sites = c.Sites.OrderBy(s => s.Name).Select(s => new { id = s.Id, name = s.Name }).ToList() })
            .ToListAsync(ct))
            // Die Nummer gehört zu den Kundendaten.
            .Select(c => c with { number = access.Has(Permissions.CustomersView, c.id) ? c.number : null }).ToList();
        var customFields = await db.CustomFields.AsNoTracking().Where(f => f.Type != "password").OrderBy(f => f.Name)
            .Select(f => new { id = f.Id, name = f.Name, type = f.Type, options = f.Options }).ToListAsync(ct);
        var globals = await GlobalExceptions.LoadAsync(db, ct);
        IsGlobal = globals.Any(e => e.Kind == "rule" && e.Id == id);
        DataJson = JsonSerializer.Serialize(new
        {
            id,
            state,
            catalog = AssignmentFilter.Catalog(),
            types = AssignmentFilter.Types.Select(kv => new { key = kv.Key, label = kv.Value.Label, description = kv.Value.Description }),
            kinds = actions.Kinds.Select(k => new { key = k.Key, label = k.Label, hint = k.Hint, type = k.Type, href = k.Href, here = k.Partial is not null, allowed = CanEdit && access.HasGlobal(k.Permission) }),
            planned = AssignmentActions.Planned.Select(p => new { label = p.Label, hint = p.Hint }),
            customers,
            devices,
            rules = await db.AssignmentRules.AsNoTracking().Where(r => r.Id != id && r.PilotOf == null).OrderBy(r => r.Name).Select(r => new { id = r.Id, name = r.Name, active = r.Active }).ToListAsync(ct),
            customFields,
            tags = await Bastion.Server.Customers.TagInheritance.NamesAsync(db, visible, NetworkDeviceService.Filter(db.NetworkDevices, access).AsNoTracking(), ct),
            ownTags = (await db.AssignmentRules.AsNoTracking().Select(r => new { r.Tags, r.InheritedTags }).ToListAsync(ct)).SelectMany(r => r.Tags.Concat(r.InheritedTags)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase),
            globals = globals.Select(e => new { kind = e.Kind, id = e.Id, tag = e.Tag, note = e.Note }),
            // Diese Zuweisung ist selbst eine globale Ausnahme, für sie gelten die anderen nicht.
            isGlobal = IsGlobal,
            canEdit = CanEdit,
            today = AssignmentBranches.Today,
            zone = ScheduleZone.Name(TimeZoneInfo.Local),
        }, AssignmentState.Options);
        return Page();
    }

    private async Task<(AssignmentRuleEntity? Rule, AssignmentState? State, IActionResult? Denied)> InputAsync(Guid id, AssignmentState? input, bool write, CancellationToken ct)
    {
        if (write && !(await userAccess.GetAsync(ct)).HasGlobal(Permissions.AssignmentsEdit)) return (null, null, Forbid());
        var rule = await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct);
        if (rule is null) return (null, null, Problem("Die Zuweisung gibt es nicht mehr."));
        var (state, problem) = await store.CheckAsync(id, input, By, ct);
        return state is null ? (null, null, Problem(problem!)) : (rule, state, null);
    }

    public async Task<IActionResult> OnPostPreviewAsync(Guid id, [FromBody] AssignmentState input, CancellationToken ct)
    {
        // Ein leerer Name stört die Vorschau nicht.
        var (_, state, denied) = await InputAsync(id, string.IsNullOrWhiteSpace(input.Name) ? input with { Name = "?" } : input, false, ct);
        if (state is null) return denied!;
        var result = await review.PreviewAsync(id, state, ct);
        return Json(new { ok = true, matched = result.Matched, total = result.Total, devices = result.Devices.OrderBy(d => d.Change is null).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Take(PreviewLimit), rules = result.Rules, conflicts = result.Conflicts });
    }

    /// <summary>„Gerät prüfen“ mit dem Stand im Editor.</summary>
    public async Task<IActionResult> OnPostWhyAsync(Guid id, Guid device, [FromBody] AssignmentState input, CancellationToken ct)
    {
        var (_, state, denied) = await InputAsync(id, string.IsNullOrWhiteSpace(input.Name) ? input with { Name = "?" } : input, false, ct);
        if (state is null) return denied!;
        return await review.WhyAsync(id, state, device, ct) is { } why ? Json(new { ok = true, why }) : Problem("Das Gerät gibt es nicht oder du darfst es nicht sehen.");
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromBody] AssignmentState input, CancellationToken ct)
    {
        var (rule, state, denied) = await InputAsync(id, input, true, ct);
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
        var (rule, state, denied) = await InputAsync(id, input.State, true, ct);
        if (rule is null) return denied!;
        return await store.StartPilotAsync(rule, state!, input.Devices ?? [], input.Days, await userAccess.GetAsync(ct), By, ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = "Die Testphase läuft." });
    }

    public async Task<IActionResult> OnPostEndPilotAsync(Guid id, bool keep, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.AssignmentsEdit)) return Forbid();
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
    private static readonly HashSet<string> SuggestFields =
        ["name", "os", "manufacturer", "model", "domain", "ou", "tags", "customer", "customerNumber", "customerTags", "site", "software", "softwareVersion", "service", "role", "ruleName", "custom"];

    /// <summary>
    /// Vorschläge beim Tippen: Werte des Felds aus den Geräten, die der Benutzer sehen darf. Treffer am Anfang zuerst.
    /// Die Werteliste wird pro Benutzer und Feld zwei Minuten zwischengespeichert.
    /// </summary>
    public async Task<IActionResult> OnGetSuggestAsync(string? field, string? key, string? q, CancellationToken ct)
    {
        if (field is null || !SuggestFields.Contains(field)) return new JsonResult(Array.Empty<string>());
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return new JsonResult(Array.Empty<string>());
        var cacheKey = $"asg-suggest:{userAccess.UserId}:{field}:{key}";
        var values = await cache.GetOrCreateAsync(cacheKey, async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return await ValuesAsync(field, key, access, ct);
        }) ?? [];
        var t = (q ?? "").Trim();
        // Bei „ist eines von“ zählt nur der Teil nach dem letzten Komma.
        if (t.Contains(',')) t = t[(t.LastIndexOf(',') + 1)..].Trim();
        var hits = t.Length == 0 ? values.Take(50)
            : values.Where(v => v.StartsWith(t, StringComparison.OrdinalIgnoreCase))
                .Concat(values.Where(v => !v.StartsWith(t, StringComparison.OrdinalIgnoreCase) && v.Contains(t, StringComparison.OrdinalIgnoreCase)))
                .Take(50);
        return new JsonResult(hits.ToList());
    }

    private async Task<List<string>> ValuesAsync(string field, string? key, EffectiveAccess access, CancellationToken ct)
    {
        static List<string> D(IEnumerable<string?> v) => v.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(5000).ToList();
        if (field == "ruleName") return D(await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).Select(r => r.Name).ToListAsync(ct));
        if (field == "custom")
        {
            if (!Guid.TryParse(key, out var fid)) return [];
            var f = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fid, ct);
            if (f is null || f.Type == "password") return [];
            if (f.Type == "list") return f.Options;
            if (f.Type == "user") return D((await CustomFields.CustomFieldService.UsersAsync(db, ct)).Values);
            var used = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == fid).Select(v => v.Value).Distinct().Take(5000).ToListAsync(ct);
            return D(used.Append(f.DefaultValue).Select(v => v.Length == 0 ? v : CustomFields.CustomFieldRules.Display(f, v)));
        }
        if (field is "customerNumber" or "customerTags")
        {
            var customers = await UserAccess.FilterCustomers(db.Customers, access, Permissions.CustomersView).AsNoTracking()
                .Select(c => new { c.Number, c.Tags }).ToListAsync(ct);
            return field == "customerNumber" ? D(customers.Select(c => c.Number)) : D(customers.SelectMany(c => c.Tags));
        }
        var agents = UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView);
        var devices = await AssignmentLoader.DevicesAsync(db, agents, new HashSet<string> { field }, ct);
        devices.AddRange(await AssignmentLoader.NetworkAsync(db, Bastion.Server.NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices, access), new HashSet<string> { field }, ct));
        return field switch
        {
            "name" => D(devices.Select(d => d.Name)),
            "os" => D(devices.Select(d => d.Os)),
            "manufacturer" => D(devices.Select(d => d.Manufacturer)),
            "model" => D(devices.Select(d => d.Model)),
            "domain" => D(devices.Select(d => d.Domain)),
            "ou" => D(devices.Select(d => d.AdOu)),
            "tags" => D(devices.SelectMany(d => d.Tags)),
            "customer" => D(devices.Select(d => d.Customer)),
            "site" => D(devices.Select(d => d.Site)),
            "software" or "softwareVersion" => D(devices.SelectMany(d => d.Software).Select(s => s.Name)),
            "service" => D(devices.SelectMany(d => d.Services)),
            "role" => D(devices.SelectMany(d => d.Roles ?? [])),
            _ => [],
        };
    }
}
