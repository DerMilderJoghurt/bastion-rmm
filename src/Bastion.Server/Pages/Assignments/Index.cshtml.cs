using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Assignments;

/// <summary>Zuweisungen (ab 0.28.0): Liste.</summary>
[RequirePermission(Permissions.AssignmentsView)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, AuditLog audit, AssignmentActions actions, AssignmentUsage usage, AssignmentStore store, AssignmentTransfer transfer, AssignmentReview review, TemplateStore templates) : PageModel
{
    /// <param name="Then">Was die Zuweisung auslöst, in Worten.</param>
    /// <param name="Uses">An so vielen Orten wird sie verwendet.</param>
    /// <param name="Where">Die Orte in Worten.</param>
    public sealed record Row(Guid Id, string Name, int Priority, string Type, bool Active, int Uses, int Rules, string Then, bool Pilot, int Devices, IReadOnlyList<string> Tags, string Where);

    public IReadOnlyList<TemplateInfo> Templates { get; private set; } = [];
    public IReadOnlyList<Row> Rules { get; private set; } = [];
    public bool CanEdit { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? section, CancellationToken ct)
    {
        // Bis zur 0.76.0 standen die Check-Pakete auf dieser Seite.
        if (section == "packages") return Redirect("/check-packages");
        CanEdit = await MayAsync(Permissions.Any.AssignmentsEdit, ct);
        if (CanEdit) Templates = await templates.ListAsync(TemplateStore.Assignment, ct);
        var used = await usage.LoadAsync(ct);
        var all = actions.All();
        // Dieselbe Zahl wie auf der Seite der Zuweisung unter „Wird verwendet in“.
        IReadOnlyList<UseGroup> Where(Guid id) => AssignmentUsage.Grouped(used[id]);
        var rules = await db.AssignmentRules.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct);
        var pilots = rules.Where(r => r.PilotOf is not null).Select(r => r.PilotOf!.Value).ToHashSet();
        var counts = await review.CountsAsync(ct);
        Rules = [.. rules.Where(r => r.PilotOf is null).Select(r => new Row(r.Id, r.Name, r.Priority, r.Type, r.Active, Where(r.Id).Sum(g => g.Places.Count), AssignmentBranches.Of(r).Rules.Count,
            string.Join(", ", AssignmentTargets.Of(r).SelectMany(t => all[t.Id]).Select(x => actions.Find(x.Kind)!.Label).Distinct()), pilots.Contains(r.Id), counts.GetValueOrDefault(r.Id), r.Tags,
            string.Join(" · ", Where(r.Id).Select(g => $"{Texts.Say(g.Label)}: {string.Join(", ", g.Places.Select(p => p.Name))}"))))];
        return Page();
    }

    /// <summary>Die Geräte hinter der Zahl in der Liste.</summary>
    public async Task<IActionResult> OnGetDevicesAsync(Guid id, CancellationToken ct) => new JsonResult(await review.DevicesOfAsync(id, ct));

    private static string TypeLabel(string type) => AssignmentFilter.Types.TryGetValue(type, out var t) ? t.Label : type;

    /// <summary>Reiter „Zuweisungen“ am Gerät.</summary>
    public async Task<IActionResult> OnGetDeviceAsync(Guid id, CancellationToken ct)
    {
        if (await review.ForDeviceAsync(id, ct) is not { } found) return NotFound();
        return new JsonResult(new
        {
            canEdit = await MayAsync(Permissions.AssignmentsEditChange, ct),
            device = new { id, name = found.Device.Name, customerId = found.Device.CustomerId, customer = found.Device.Customer, siteId = found.Device.SiteId, site = found.Device.Site },
            list = found.List.Select(w => new { w.Id, w.Name, w.Href, w.Active, w.Type, typeLabel = TypeLabel(w.Type), w.Applies, w.Verdict, w.Exempt, w.Rules, w.Actions, siteCount = found.Counts.GetValueOrDefault(w.Id).Site, customerCount = found.Counts.GetValueOrDefault(w.Id).Customer }),
        });
    }

    /// <summary>Reiter „Zuweisungen“ beim Kunden und am Standort.</summary>
    public async Task<IActionResult> OnGetCustomerAsync(Guid id, Guid? site, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.CustomersView, id) || await db.Customers.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Name, Sites = c.Sites.OrderBy(s => s.Name).Select(s => new { s.Id, s.Name }).ToList() }).FirstOrDefaultAsync(ct) is not { } customer) return NotFound();
        return new JsonResult(new { canEdit = await MayAsync(Permissions.AssignmentsEditChange, ct), id, name = customer.Name, sites = customer.Sites,
            list = (await review.ForCustomerAsync(id, [.. customer.Sites.Select(s => s.Id)], site, ct)).Select(p => new { p.Id, p.Name, p.Type, typeLabel = TypeLabel(p.Type), p.Active, p.Count, p.Sites, p.Exempt }) });
    }

    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);

    private static JsonResult Result(bool ok, string message, object? extra = null) => new(new { ok, message, extra });

    public async Task<IActionResult> OnPostCreateAsync(string? name, string? template, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditChange, ct)) return Forbid();
        var clean = Validation.Clean(name, 200);
        if (clean.Length == 0) return Result(false, "Bitte einen Namen angeben.");
        if (await templates.NewAssignmentAsync(template, clean, true, ct) is not { } state) return Result(false, "Die Vorlage gibt es nicht mehr.");
        var (rule, _) = await store.CreateAsync(state, await userAccess.GetAsync(ct), User.Identity?.Name ?? "", "assignment.create", "", ct);
        return Result(true, "Angelegt.", new { id = rule.Id });
    }

    public async Task<IActionResult> OnPostDuplicateAsync(Guid id, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditChange, ct)) return Forbid();
        var src = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.PilotOf == null, ct);
        if (src is null) return Result(false, "Die Zuweisung gibt es nicht mehr.");
        var state = store.Read(src) with { Name = Validation.Clean($"{src.Name} (Kopie)", 200), Active = false };
        var (copy, skipped) = await store.CreateAsync(state, await userAccess.GetAsync(ct), User.Identity?.Name ?? "", "assignment.duplicate", $"Vorlage: {src.Name}", ct);
        return Result(true, $"„{copy.Name}“ angelegt (inaktiv).{(skipped.Count == 0 ? "" : $" Nicht kopiert, weil dir das Recht fehlt: {string.Join(", ", skipped)}.")}", new { id = copy.Id });
    }

    // ---- Datei ----
    public async Task<IActionResult> OnGetExportAsync(string? ids, CancellationToken ct)
    {
        var list = ParseIds(ids);
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null && (list.Count == 0 || list.Contains(r.Id))).OrderBy(r => r.Name).ToListAsync(ct);
        if (rules.Count == 0) return NotFound();
        return File(System.Text.Encoding.UTF8.GetBytes(await transfer.ExportAsync(rules, ct)), "application/json", rules.Count == 1 ? EditModel.FileName(rules[0].Name) : "zuweisungen.json");
    }

    public sealed record ImportInput(string? Json, Dictionary<string, string>? Map);

    /// <summary>Erster Schritt: zeigt, was in der Datei steht und was sich hier nicht von selbst findet.</summary>
    public async Task<IActionResult> OnPostAnalyzeAsync([FromBody] ImportInput input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditImport, ct)) return Forbid();
        var (file, problem) = AssignmentTransfer.Parse(input.Json ?? "");
        if (file is null) return Result(false, problem!);
        var (references, options) = await transfer.AnalyzeAsync(file, ct);
        return Result(true, "", new { items = file.Items!.Select(i => new { name = i.Name, rules = i.Rules!.Count, other = i.HasElse }), references, options });
    }

    public async Task<IActionResult> OnPostImportAsync([FromBody] ImportInput input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditImport, ct)) return Forbid();
        var (file, problem) = AssignmentTransfer.Parse(input.Json ?? "");
        if (file is null) return Result(false, problem!);
        var (created, notes, failed) = await transfer.ImportAsync(file, input.Map ?? [], await userAccess.GetAsync(ct), User.Identity?.Name ?? "", ct);
        return failed is not null ? Result(false, failed) : Result(true, created.Count == 1 ? $"„{created[0].Name}“ importiert, noch inaktiv." : $"{created.Count} Zuweisungen importiert, noch inaktiv.", new { id = created.Count == 1 ? created[0].Id : (Guid?)null, notes });
    }

    public sealed record ExemptInput(Guid Rule, string? Kind, Guid Id, string? Tag, string? Note, bool Remove);

    /// <summary>„Ausnehmen“ am Gerät, beim Kunden und im Fenster der betroffenen Geräte.</summary>
    public async Task<IActionResult> OnPostExemptAsync([FromBody] ExemptInput input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditChange, ct)) return Forbid();
        if (await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == input.Rule && r.PilotOf == null, ct) is not { } rule) return Result(false, "Die Zuweisung gibt es nicht mehr.");
        var exception = new AssignmentException(input.Id, input.Note, Kind: input.Kind ?? "device", Tag: input.Tag);
        return await store.ExemptAsync(rule, exception, input.Remove, await userAccess.GetAsync(ct), User.Identity?.Name ?? "", ct) is { } problem ? Result(false, problem)
            : Result(true, input.Remove ? $"„{rule.Name}“ gilt hier wieder." : $"Aus „{rule.Name}“ ausgenommen.");
    }

    /// <summary>Verwendungen der markierten Zuweisungen. Welche, die mit gelöscht werden, zählen nicht.</summary>
    private async Task<List<AssignmentUse>> UsesAsync(List<Guid> ids, CancellationToken ct)
    {
        var uses = await usage.LoadAsync(ct);
        var together = ids.Select(id => $"/assignments/{id}").ToHashSet();
        return ids.SelectMany(id => uses[id]).Where(u => u.Href is null || !together.Contains(u.Href)).ToList();
    }

    /// <summary>Für den Dialog vor dem Löschen: Wo werden die Zuweisungen verwendet und was fällt mit ihnen weg?</summary>
    public async Task<IActionResult> OnGetUsesAsync(string? ids, CancellationToken ct)
    {
        var uses = await UsesAsync(ParseIds(ids), ct);
        var targets = uses.Select(u => u.Target).ToHashSet();
        var names = await db.AssignmentRules.AsNoTracking().Where(r => targets.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        return new JsonResult(uses.Select(u => new { target = names.GetValueOrDefault(u.Target), u.Name, u.Note, u.Href, rule = u.Type is not null, u.Loose, blocks = u.Blocks, group = u.Group }));
    }

    /// <param name="confirmed">Der Benutzer hat gesehen, was mit ihnen wegfällt und wer allgemein von anderen Zuweisungen abhängt.</param>
    public async Task<IActionResult> OnPostDeleteAsync(string? ids, bool confirmed, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditDelete, ct)) return Forbid();
        var list = ParseIds(ids);
        if (list.Count == 0) return Result(false, "Keine Zuweisung markiert.");
        var all = await db.AssignmentRules.Where(r => r.PilotOf == null).ToListAsync(ct);
        var doomed = all.Where(r => list.Contains(r.Id)).ToList();
        // Andere Zuweisungen träfen sonst still mehr oder weniger Geräte.
        var uses = await UsesAsync(list, ct);
        if (uses.FirstOrDefault(u => u.Blocks) is { } use)
            return Result(false, $"„{all.First(r => r.Id == use.Target).Name}“ wird noch verwendet: {use.Name}.");
        if (uses.Count > 0 && !confirmed)
            return Result(false, "Daran hängen Einstellungen oder andere Zuweisungen. Bitte die Seite neu laden und das Löschen bestätigen.");
        if (await store.DeleteAsync(doomed, await userAccess.GetAsync(ct), ct) is { } problem) return Result(false, problem);
        return Result(true, doomed.Count == 1 ? $"„{doomed[0].Name}“ gelöscht." : $"{doomed.Count} Zuweisungen gelöscht.");
    }

    public async Task<IActionResult> OnPostActiveAsync(string? ids, bool active, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.AssignmentsEditSwitch, ct)) return Forbid();
        var list = ParseIds(ids);
        var rules = await db.AssignmentRules.Where(r => (list.Contains(r.Id) || r.PilotOf != null && list.Contains(r.PilotOf.Value)) && r.Active != active).ToListAsync(ct);
        foreach (var r in rules) { r.Active = active; r.UpdatedUtc = DateTimeOffset.UtcNow; }
        await db.SaveChangesAsync(ct);
        if (rules.Count > 0) await actions.RefreshAsync(db, ct);
        foreach (var r in rules.Where(r => r.PilotOf is null)) await audit.WriteAsync("assignment.active", r, active ? "aktiv" : "inaktiv", ct);
        return Result(true, active ? "Aktiviert." : "Deaktiviert.");
    }

    internal static List<Guid> ParseIds(string? ids)
        => (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().Take(500).ToList();
}
