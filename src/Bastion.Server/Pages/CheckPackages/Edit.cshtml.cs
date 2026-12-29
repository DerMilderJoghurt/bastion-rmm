using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.CheckPackages;

/// <summary>Editor eines Check-Pakets (ab 0.76.0): Checks, die immer laufen, und Blöcke mit Bedingungen wie bei den Zuweisungen.</summary>
[RequirePermission(Permissions.ChecksViewPackages, global: true)]
public sealed class EditModel(BastionDbContext db, UserAccess userAccess, CheckService checks, CheckPackageStore store, ConditionLists lists, AssignmentStore assignments, TemplateStore templates) : PageModel
{
    public const int PreviewLimit = 5000;

    public CheckPackageEntity Package { get; private set; } = new();
    /// <summary>Schlüssel der Vorlage, die der Editor zeigt (ab 0.83.0), null = ein richtiges Paket.</summary>
    [BindProperty(SupportsGet = true)] public string? Template { get; set; }
    public IReadOnlyList<TemplateInfo> Templates { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public bool CanAssignments { get; private set; }
    public bool CanCreate { get; private set; }
    /// <summary>Der gespeicherte Stand, auch für die API (ab 0.93.0).</summary>
    public CheckPackageState? State { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private static JsonResult Json(object value) => new(value, AssignmentState.Options);
    private static JsonResult Problem(string message) => Json(new { ok = false, message = Texts.Say(message) });
    private const string Gone = "Das Check-Paket gibt es nicht mehr.";

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        CheckPackageState state;
        if (Template is not null)
        {
            if (!access.HasGlobal(Permissions.ChecksEditPackages)) return Forbid();
            if (await templates.FindAsync(TemplateStore.Package, Template, ct) is not var (title, _, json)) return NotFound();
            (Package, state) = (new() { Name = title }, TemplateStore.PackageState(json) with { Name = title });
        }
        else
        {
            if (await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return NotFound();
            (Package, state) = (package, CheckPackageStore.Read(package, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct)));
        }
        State = state;
        (CanEdit, CanAssignments) = (access.HasGlobal(Permissions.ChecksEditPackages), access.HasAny(Permissions.AssignmentsView));
        CanCreate = CanEdit && Template is null && access.HasGlobal(Permissions.AssignmentsEditChange);
        if (CanCreate) Templates = await templates.ListAsync(TemplateStore.Assignment, ct);
        var options = await lists.LoadAsync(null, access, ct);
        DataJson = JsonSerializer.Serialize(new
        {
            id,
            template = Template,
            state,
            catalog = AssignmentFilter.Catalog(),
            customers = options.Customers,
            devices = options.Devices,
            rules = options.Rules,
            customFields = options.CustomFields, scripts = options.Scripts,
            tags = options.Tags,
            targets = (await AssignmentTargets.LoadAsync(db, ct)).Select(t => Target(t, CanAssignments)),
            globals = (await GlobalExceptions.LoadAsync(db, ct)).Where(e => e.InPackages && (e.Kind != "device" || options.Devices.Any(d => d.Id == e.Id))).Select(e => new { kind = e.Kind, id = e.Id, tag = e.Tag, note = e.Note, forRules = e.InRules, forPackages = e.InPackages }),
            canEdit = CanEdit,
            canGlobals = access.HasGlobal(Permissions.AssignmentsEditExceptions),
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
        if (Template is not null) return Json(new { ok = true, total = 0, exempt = 0, now = 0, next = 0, perDay = 0, blocks = Array.Empty<object>(), devices = Array.Empty<object>() });
        CheckPackageEntity draft = new() { Id = id, Everywhere = input.Everywhere, Rules = input.Rules ?? [], Branches = branches, ExceptionsJson = AssignmentException.Serialize(input.Exceptions ?? []), SkipGlobals = input.SkipGlobals };
        // Der Check im Editor kann neu sein, dann gibt es dazu noch nichts am Gerät.
        List<CheckEntity> wanted = [.. (input.Checks ?? []).Select(c => new CheckEntity { Id = c.Id ?? Guid.NewGuid(), Sensor = c.Sensor ?? "", BranchId = c.Branch, Rollout = c.Rollout, Enabled = c.Enabled, Live = c.Live, DailyAt = c.DailyAt, IntervalSeconds = c.IntervalSeconds })];
        Guid[] network = wanted.Any(c => c.Rollout && checks.ForNetwork(c)) ? [id] : [];
        var places = (await checks.PlaceAllAsync(db, [draft], ct, network: network)).ToDictionary(p => p.Key, p => p.Value[0]);
        var saved = await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct);
        var ids = saved.Select(c => c.Id).ToList();
        var overrides = (await db.CheckOverrides.AsNoTracking().Where(o => ids.Contains(o.CheckId)).ToListAsync(ct)).ToLookup(o => o.AgentId);
        var stored = checks.Packages.FirstOrDefault(p => p.Id == id);
        var before = stored is null ? [] : (await checks.PlaceAllAsync(db, [stored], ct)).ToDictionary(p => p.Key, p => p.Value[0]);
        var current = stored is { Enabled: true } ? before.Select(p => (p.Key, p.Value)) : [];
        var next = checks.Reach(input.Enabled ? places.Select(p => (p.Key, p.Value)) : [], wanted, overrides);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), await userAccess.GetAsync(ct), Permissions.DevicesView).Where(a => a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.AgentVersion, a.SmallJson, Net = false }).ToListAsync(ct);
        visible.AddRange((await NetworkDevices.NetworkDeviceService.Filter(db.NetworkDevices, await userAccess.GetAsync(ct)).AsNoTracking().Select(d => new { d.Id, d.Name, Customer = d.Customer!.Name }).ToListAsync(ct))
            .Select(d => new { d.Id, Hostname = d.Name, Customer = (string?)d.Customer, AgentVersion = (string?)null, SmallJson = (string?)null, Net = true })!);
        return Json(new
        {
            ok = true,
            total = places.Count,
            exempt = await checks.PlaceAllAsync(db, [new() { Id = id, Everywhere = draft.Everywhere, Rules = draft.Rules, SkipGlobals = true }], ct, network: network) is var all ? all.Count - places.Count : 0,
            now = checks.Reach(current, saved, overrides).Devices,
            next = next.Devices,
            perDay = next.PerDay,
            blocks = places.Values.Where(p => p.Branch is not null).CountBy(p => p.Branch!.Value).Select(b => new { id = b.Key, count = b.Value }),
            devices = visible.Where(a => places.ContainsKey(a.Id) || before.ContainsKey(a.Id)).OrderBy(a => places.ContainsKey(a.Id) == before.ContainsKey(a.Id)).ThenBy(a => a.Hostname, StringComparer.CurrentCultureIgnoreCase).Take(PreviewLimit)
                .Select(a => (a, Now: places.GetValueOrDefault(a.Id) ?? before[a.Id], Change: !places.ContainsKey(a.Id) ? "gone" : before.ContainsKey(a.Id) ? null : "new"))
                .Select(d => new { id = d.a.Id, name = d.a.Hostname, customer = d.a.Customer, block = d.Now.Branch, by = d.Now.Assignment?.Name, change = d.Change, net = d.a.Net ? (bool?)true : null, old = d.a.Net || CheckService.Supports(d.a.AgentVersion) ? (bool?)null : true, none = SmallAgents.Measures(d.a.SmallJson) ? (bool?)null : true }),
        });
    }

    public sealed record AssignmentInput(string? Name, string? Template);

    /// <summary>Neue Zuweisung aus dem Paket heraus. Sie ist erst einmal inaktiv: Ohne Bedingungen träfe sie sonst sofort jedes Gerät.</summary>
    public async Task<IActionResult> OnPostAssignmentAsync([FromBody] AssignmentInput input, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasGlobal(Permissions.ChecksEditPackages) || !access.HasGlobal(Permissions.AssignmentsEditChange)) return Forbid();
        var name = Bastion.Server.Customers.Validation.Clean(input.Name, 200);
        if (name.Length == 0) return Problem("Bitte einen Namen angeben.");
        if (await templates.NewAssignmentAsync(input.Template, name, false, ct) is not { } state) return Problem("Die Vorlage gibt es nicht mehr.");
        var (rule, _) = await assignments.CreateAsync(state, access, User.Identity?.Name ?? "", "assignment.create", "", ct);
        return Json(new { ok = true, target = Target(AssignmentTargets.Of(rule).First(), true) });
    }

    /// <summary>Ein Check aus dem Dialog wartet im Editor auf das Speichern des Pakets, auch als Entwurf im Browser. Kennwörter kommen deshalb nur verschlüsselt dorthin.</summary>
    public async Task<IActionResult> OnPostSealAsync([FromBody] CheckService.Input input, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEditPackages)) return Forbid();
        if (await ScriptLockedAsync([input], ct)) return Problem(Library.ScriptIndex.NeedsRun);
        var (settings, problem) = checks.Seal(input);
        return problem is null ? Json(new { ok = true, settings }) : Problem(problem);
    }

    /// <summary>Checks mit einem Skript führen etwas auf Geräten aus. Das darf nur, wer es auch von Hand dürfte.</summary>
    private async Task<bool> ScriptLockedAsync(IReadOnlyList<CheckService.Input> list, CancellationToken ct)
    {
        if ((await userAccess.GetAsync(ct)).HasGlobal(Permissions.LibraryRun)) return false;
        var ids = list.Select(c => c.Id).OfType<Guid>().ToList();
        var before = await db.Checks.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        return list.Any(c => Library.ScriptIndex.Changes(c.Sensor, c.Settings, c.Id is { } id ? before.GetValueOrDefault(id) : null));
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, [FromBody] CheckPackageState input, CancellationToken ct)
    {
        if (!(await userAccess.GetAsync(ct)).HasGlobal(Permissions.ChecksEditPackages)) return Forbid();
        if (await ScriptLockedAsync(input.Checks ?? [], ct)) return Problem(Library.ScriptIndex.NeedsRun);
        if (Template is not null) return await templates.SaveAsync(Template, input, User.Identity?.Name ?? "", ct) is { } wrong ? Problem(wrong) : Json(new { ok = true, message = Texts.Say("Gespeichert. Pakete, die es schon gibt, bleiben, wie sie sind.") });
        if (await db.CheckPackages.FirstOrDefaultAsync(p => p.Id == id, ct) is not { } package) return Problem(Gone);
        return await store.SaveAsync(package, input, User.Identity?.Name ?? "", ct) is { } problem ? Problem(problem) : Json(new { ok = true, message = Texts.Say("Gespeichert.") });
    }
}
