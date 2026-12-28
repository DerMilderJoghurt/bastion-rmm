using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.CheckPackages;

/// <summary>Liste der Check-Pakete (ab 0.76.0), Reiter neben den Zuweisungen.</summary>
[RequirePermission(Permissions.ChecksViewPackages, global: true)]
public sealed class IndexModel(BastionDbContext db, UserAccess userAccess, CheckService checks, CheckPackageStore store, TemplateStore templates) : PageModel
{
    public sealed record Target(string Name, string? Href);
    /// <param name="Names">Alle Checks, je Zeile einer.</param>
    /// <param name="Blocks">„Wenn“, „Sonst wenn“ und „Sonst“.</param>
    public sealed record Row(Guid Id, string Name, string Description, bool Enabled, bool Everywhere, int Checks, string Names, int Blocks, IReadOnlyList<Target> Targets, int Devices);

    public IReadOnlyList<Row> Rows { get; private set; } = [];
    public IReadOnlyList<TemplateInfo> Templates { get; private set; } = [];
    public bool CanEdit { get; private set; }
    public bool CanAssignments { get; private set; }
    public string ViewsJson { get; private set; } = "[]";

    public async Task OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        (CanEdit, CanAssignments) = (new[] { Permissions.ChecksEditPackages, Permissions.ChecksEditPackageswitch, Permissions.ChecksEditPackagedelete }.Any(access.HasGlobal), access.HasAny(Permissions.AssignmentsView));
        if (CanEdit) Templates = await templates.ListAsync(TemplateStore.Package, ct);
        var inside = (await db.Checks.AsNoTracking().Where(c => c.PackageId != null).OrderBy(c => c.Position).ToListAsync(ct)).ToLookup(c => c.PackageId);
        var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id);
        var overrides = (await db.CheckOverrides.AsNoTracking().ToListAsync(ct)).ToLookup(o => o.AgentId);
        var places = (await checks.PlaceAllAsync(db, checks.Packages, ct)).SelectMany(d => d.Value.Select(p => (Device: d.Key, At: p))).ToLookup(p => p.At.Package.Id);
        ViewsJson = Texts.Json(DeviceViews.Parse(await db.Users.AsNoTracking().Where(u => u.Id == userAccess.UserId).Select(u => u.PackageViewsJson).FirstOrDefaultAsync(ct)));
        Rows = [.. checks.Packages.Select(p => new Row(p.Id, p.Name, p.Description, p.Enabled, p.Everywhere, inside[p.Id].Count(), string.Join('\n', inside[p.Id].Select(c => c.Name)), p.Branches.Rules.Count + (p.Branches.Else is null ? 0 : 1),
            [.. p.Rules.Select(targets.GetValueOrDefault).OfType<AssignmentTarget>().Select(t => new Target(t.Name, CanAssignments ? t.Href : null))], p.Enabled ? checks.Reach(places[p.Id], [.. inside[p.Id]], overrides).Devices : 0))];
    }

    private string CurrentUser => User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message, extra });
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);

    public async Task<IActionResult> OnPostCreateAsync(string? name, string? description, string? template, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.ChecksEditPackages, ct)) return Forbid();
        if (await templates.NewPackageAsync(template, ct) is not { } state) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        var (package, problem) = await store.CreateAsync(name, description, CurrentUser, ct, state);
        return package is null ? Answer(false, problem!) : Answer(true, "Angelegt.", new { id = package.Id });
    }

    public async Task<IActionResult> OnPostDuplicateAsync(Guid id, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.ChecksEditPackages, ct)) return Forbid();
        return await store.DuplicateAsync(id, CurrentUser, ct) is { } copy ? Answer(true, "Kopiert. Die Kopie ist noch ausgeschaltet.", new { id = copy.Id }) : Answer(false, "Das Check-Paket gibt es nicht mehr.");
    }

    public async Task<IActionResult> OnPostActiveAsync(string? ids, bool active, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.ChecksEditPackageswitch, ct)) return Forbid();
        await store.SwitchAsync(Assignments.IndexModel.ParseIds(ids), active, CurrentUser, ct);
        return Answer(true, active ? "Aktiviert." : "Deaktiviert.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.ChecksEditPackagedelete, ct)) return Forbid();
        var gone = await store.DeleteAsync(Assignments.IndexModel.ParseIds(ids), ct);
        return gone.Count == 0 ? Answer(false, "Das Check-Paket gibt es nicht mehr.") : Answer(true, gone.Count == 1 ? $"„{gone[0].Name}“ gelöscht." : $"{gone.Count} Check-Pakete gelöscht.");
    }
}
