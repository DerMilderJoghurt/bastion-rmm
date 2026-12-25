using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.CheckPackages;

/// <summary>Editor eines Check-Pakets (ab 0.76.0): Checks, die immer laufen, und Blöcke mit Bedingungen wie bei den Zuweisungen.</summary>
[RequirePermission(Permissions.ChecksView, global: true)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, CheckService checks, CheckPackageStore store, ConditionLists lists, AssignmentStore assignments) : PageModel
{
    public const int PreviewLimit = 5000;

    public CheckPackageEntity Package { get; private set; } = new();
    public bool CanEdit { get; private set; }
    public bool CanAssignments { get; private set; }
    public bool CanCreate { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private static JsonResult Json(object value) => new(value, AssignmentState.Options);
    private static JsonResult Problem(string message) => Json(new { ok = false, message = Texts.Say(message) });
    private const string Gone = "Das Check-Paket gibt es nicht mehr.";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        if (await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return NotFound();
        Package = package;
        var access = await userAccess.GetAsync(ct);
        (CanEdit, CanAssignments) = (access.HasGlobal(Permissions.ChecksEdit), access.HasAny(Permissions.AssignmentsView));
        CanCreate = CanEdit && access.HasGlobal(Permissions.AssignmentsEdit);
        var options = await lists.LoadAsync(null, access, ct, network: false);
        DataJson = JsonSerializer.Serialize(new
        {
            id,
            state = CheckPackageStore.Read(package, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct)),
            catalog = AssignmentFilter.Catalog(),
            customers = options.Customers,
            devices = options.Devices,
            rules = options.Rules,
            customFields = options.CustomFields,
            tags = options.Tags,
            targets = (await AssignmentTargets.LoadAsync(db, ct)).Select(t => Target(t, CanAssignments)),
            // Netzwerkgeräte bekommen keine Pakete, eine Ausnahme für eins davon sagt hier nichts.
            globals = (await GlobalExceptions.LoadAsync(db, ct)).Where(e => e.InPackages && (e.Kind != "device" || options.Devices.Any(d => d.Id == e.Id))).Select(e => new { kind = e.Kind, id = e.Id, tag = e.Tag, note = e.Note, forRules = e.InRules, forPackages = e.InPackages }),
            canEdit = CanEdit,
            canGlobals = access.HasGlobal(Permissions.AssignmentsEdit),
            today = AssignmentBranches.Today,
        }, AssignmentState.Options);
        return Page();
    }

    private static object Target(AssignmentTarget t, bool link) => new { id = t.Id, name = t.Name, sub = t.Active ? null : Texts.Say("Inaktiv"), href = link ? t.Href : null };

    public string PlansJson => Texts.Json(checks.Sensors.Plans);
    public string SensorsJson => Texts.Json(CheckViews.Sensors(checks, null));

    public async Task<IActionResult> OnGetSuggestAsync(string? field, string? key, string? q, CancellationToken ct) => new JsonResult(await lists.SuggestAsync(field, key, q, ct));

    /// <summary>Welche Geräte der Stand im Editor träfe und welcher Block dort gilt.</summary>
    public async Task<IActionResult> OnPostPreviewAsync(Guid id, [FromBody] CheckPackageState input, CancellationToken ct)
    {
        var (branches, problem) = await store.BranchesAsync(input, true, ct);
        if (problem is not null) return Problem(problem);
        CheckPackageEntity draft = new() { Id = id, Everywhere = input.Everywhere, Rules = input.Rules ?? [], Branches = branches, ExceptionsJson = AssignmentException.Serialize(input.Exceptions ?? []), SkipGlobals = input.SkipGlobals };
        var places = (await checks.PlaceAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), [draft], ct)).ToDictionary(p => p.Key, p => p.Value[0]);
        // Der Check im Editor kann neu sein, dann gibt es dazu noch nichts am Gerät.
        List<CheckEntity> wanted = [.. (input.Checks ?? []).Select(c => new CheckEntity { Id = c.Id ?? Guid.NewGuid(), BranchId = c.Branch, Rollout = c.Rollout, Enabled = c.Enabled, Live = c.Live, DailyAt = c.DailyAt, IntervalSeconds = c.IntervalSeconds })];
        var saved = await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct);
        var ids = saved.Select(c => c.Id).ToList();
        var overrides = (await db.CheckOverrides.AsNoTracking().Where(o => ids.Contains(o.CheckId)).ToListAsync(ct)).ToLookup(o => o.AgentId);
        var stored = checks.Packages.FirstOrDefault(p => p.Id == id);
        var before = stored is null ? [] : (await checks.PlaceAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), [stored], ct)).ToDictionary(p => p.Key, p => p.Value[0]);
        var current = stored is { Enabled: true } ? before.Select(p => (p.Key, p.Value.Branch)) : [];
        var next = CheckService.Reach(input.Enabled ? places.Select(p => (p.Key, p.Value.Branch)) : [], wanted, overrides);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), await userAccess.GetAsync(ct), Permissions.DevicesView).Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.AgentVersion, a.SmallJson }).ToListAsync(ct);
        return Json(new
        {
            ok = true,
            total = places.Count,
            exempt = await checks.PlaceAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), [new() { Id = id, Everywhere = draft.Everywhere, Rules = draft.Rules, SkipGlobals = true }], ct) is var all ? all.Count - places.Count : 0,
            now = CheckService.Reach(current, saved, overrides).Devices,
            next = next.Devices,
            perDay = next.PerDay,
            blocks = places.Values.Where(p => p.Branch is not null).CountBy(p => p.Branch!.Value).Select(b => new { id = b.Key, count = b.Value }),
            devices = visible.Where(a => places.ContainsKey(a.Id) || before.ContainsKey(a.Id)).OrderBy(a => places.ContainsKey(a.Id) == before.ContainsKey(a.Id)).ThenBy(a => a.Hostname, StringComparer.CurrentCultureIgnoreCase).Take(PreviewLimit)
                .Select(a => (a, Now: places.GetValueOrDefault(a.Id) ?? before[a.Id], Change: !places.ContainsKey(a.Id) ? "gone" : before.ContainsKey(a.Id) ? null : "new"))
                .Select(d => new { id = d.a.Id, name = d.a.Hostname, customer = d.a.Customer, block = d.Now.Branch, by = d.Now.Assignment?.Name, change = d.Change, old = CheckService.Supports(d.a.AgentVersion) ? (bool?)null : true, none = SmallAgents.Measures(d.a.SmallJson) ? (bool?)null : true }),
        });
    }

    public sealed record AssignmentInput(string? Name, string? Template);

    /// <summary>Neue Zuweisung aus dem Paket heraus. Sie ist erst einmal inaktiv: Ohne Bedingungen träfe sie sonst sofort jedes Gerät.</summary>
    public async Task<IActionResult> OnPostAssignmentAsync([FromBody] AssignmentInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.ChecksEdit) || !access.HasGlobal(Permissions.AssignmentsEdit)) return Forbid();
        var name = Bastion.Server.Customers.Validation.Clean(input.Name, 200);
        if (name.Length == 0) return Problem("Bitte einen Namen angeben.");
        var filter = (AssignmentTemplate.List.FirstOrDefault(t => t.Key == input.Template) ?? AssignmentTemplate.List[0]).Filter;
        var (rule, _) = await assignments.CreateAsync(new(name, 100, "all", false, true, [], [], [new(Guid.NewGuid(), null, filter)]), access, User.Identity?.Name ?? "", "assignment.create", "", ct);
        return Json(new { ok = true, target = Target(AssignmentTargets.Of(rule).First(), true) });
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromBody] CheckPackageState input, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEdit)) return Forbid();
        if (await db.CheckPackages.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return Problem(Gone);
        return await store.SaveAsync(package, input, User.Identity?.Name ?? "", ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = Texts.Say("Gespeichert.") });
    }
}
