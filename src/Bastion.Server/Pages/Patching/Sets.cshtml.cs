using System.Text.Json;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Packages;
using Bastion.Server.Pages.Audit;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages.Patching;

/// <summary>Softwarepakete im Patchmanagement (ab 0.113.0). Gezeichnet wird die Liste in software-sets.js.</summary>
[RequirePermission(Permissions.UpdatesViewCatalog)]
public sealed class SetsModel(BastionDbContext db, UserAccess userAccess, PackageService packages, ExtensionCatalog extensions, AuditLog audit, TimeProvider time) : PageModel
{
    public bool CanManage { get; private set; }
    public string Sources { get; private set; } = "[]";
    private string By => User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, Guid? id = null) => new(new { ok, message = Texts.Say(message), id });

    public async Task OnGetAsync(CancellationToken ct)
    {
        CanManage = (await userAccess.GetAsync(ct)).HasGlobal(Permissions.PatchingManageConfigs);
        Sources = JsonSerializer.Serialize(PackageRules.Shown(extensions), JsonSerializerOptions.Web);
    }

    public async Task<IActionResult> OnGetListAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var visible = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.UpdatesViewCatalog).Select(a => a.Id).ToListAsync(ct);
        var sources = PackageRules.Sources(extensions);
        List<object> rows = [];
        foreach (var s in await db.SoftwareSets.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct))
        {
            var (configs, jobs, workflows) = await SoftwareSets.UsedAsync(db, s.Id, ct);
            var ids = configs.Select(c => c.Id).ToHashSet();
            rows.Add(new
            {
                s.Id, package = SoftwareSets.IdOf(s.Id), name = new Raw(s.Name), description = new Raw(s.Description),
                items = SoftwareSets.Items(s).Select(p => (p, Source: sources.FirstOrDefault(x => x.Has(p.Id)))).Select(x => new { id = new Raw(x.p.Id), name = new Raw(x.p.Name), source = x.Source?.Label ?? "", own = x.Source?.Own == true }),
                configs = configs.Select(c => new { name = new Raw(c.Name), href = $"/patch-management/packages?source={Uri.EscapeDataString(c.Source)}&tab=configs&open={c.Id}", source = PackageRules.Find(extensions, c.Source)?.Label ?? c.Source }),
                jobs = access.HasAny(Permissions.JobsView) ? jobs.Select(j => new Raw(j)) : [], workflows = access.HasAny(Permissions.WorkflowsView) ? workflows.Select(w => new Raw(w)) : [],
                uses = configs.Count + jobs.Count + workflows.Count, devices = visible.Count(d => packages.Book.Active(d).Any(h => ids.Contains(h.Config.Id))), updated = s.UpdatedUtc.ToUnixTimeMilliseconds(), updatedBy = new Raw(s.UpdatedBy),
            });
        }
        return new JsonResult(new { ok = true, manage = access.HasGlobal(Permissions.PatchingManageConfigs), rows });
    }

    /// <summary>Leere Angaben lassen beim Ändern alles, wie es ist.</summary>
    /// <param name="set">Leer = neu anlegen.</param>
    /// <param name="name">Zum Beispiel „Standardsoftware“.</param>
    /// <param name="description">Wofür das Softwarepaket gedacht ist.</param>
    /// <param name="items">JSON-Liste aus id und name.</param>
    public async Task<IActionResult> OnPostSaveAsync(Guid? set, string? name, string? description, string? items, CancellationToken ct)
    {
        if (await RefusedAsync(ct) is { } no) return no;
        var s = set is null ? new SoftwareSetEntity() : await db.SoftwareSets.FirstOrDefaultAsync(x => x.Id == set, ct);
        if (s is null) return Answer(false, "Dieses Softwarepaket gibt es nicht mehr.");
        if (name is not null) s.Name = Validation.Clean(name, 200).Trim();
        if (description is not null) s.Description = Validation.Clean(description, 1000).Trim();
        if (items is not null)
        {
            List<ConfigPackage> wanted;
            try { wanted = [.. (JsonSerializer.Deserialize<List<ConfigPackage>>(items, JsonSerializerOptions.Web) ?? []).OfType<ConfigPackage>().Select(PackageRules.Clean).Select(p => new ConfigPackage(p.Id, p.Name)).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)]; }
            catch (JsonException) { return Answer(false, "Die Liste der Programme ist nicht lesbar."); }
            s.ItemsJson = PackageRules.ToJson(wanted);
        }
        if (SoftwareSets.Problem(s, PackageRules.Sources(extensions)) is { } problem) return Answer(false, problem);
        if (await db.SoftwareSets.AnyAsync(x => x.Id != s.Id && x.Name.ToLower() == s.Name.ToLower(), ct)) return Answer(false, "Ein Softwarepaket mit diesem Namen gibt es schon.");
        var now = time.GetUtcNow();
        if (set is null)
        {
            (s.Id, s.CreatedUtc, s.CreatedBy) = (Guid.CreateVersion7(), now, By);
            db.SoftwareSets.Add(s);
        }
        (s.UpdatedUtc, s.UpdatedBy) = (now, By);
        if (set is not null) await SoftwareSets.GrownAsync(db, extensions, s, By, now, ct);
        await db.SaveChangesAsync(ct);
        var list = SoftwareSets.Items(s);
        await audit.WriteAsync("package.set.save", s.Name, (list.Count == 1 ? "1 Programm: " : $"{list.Count} Programme: ") + string.Join(", ", list.Take(20).Select(p => p.Name)) + (list.Count > 20 ? " …" : ""), ct);
        await packages.ChangedAsync(db);
        return Answer(true, "Softwarepaket gespeichert.", s.Id);
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid set, CancellationToken ct)
    {
        if (await RefusedAsync(ct) is { } no) return no;
        if (await db.SoftwareSets.FirstOrDefaultAsync(x => x.Id == set, ct) is not { } s) return Answer(false, "Dieses Softwarepaket gibt es nicht mehr.");
        var (configs, jobs, workflows) = await SoftwareSets.UsedAsync(db, set, ct);
        // Was Bastion selbst für eine Zuweisung angelegt hat und nirgends mehr gilt, geht mit.
        var spare = configs.Where(c => c.SetId == set && c.Rules.Count == 0 && PackageRules.Lines(c).Count == 1).Select(c => c.Id).ToList();
        var used = configs.Where(c => !spare.Contains(c.Id)).Select(c => $"Konfiguration „{c.Name}“").Concat(jobs.Select(j => $"Job „{j}“")).Concat(workflows.Select(w => $"Workflow „{w}“")).ToList();
        if (used.Count > 0) return Answer(false, $"„{s.Name}“ wird noch benutzt: {string.Join(", ", used.Take(8).Select(u => Texts.Say(u)))}{(used.Count > 8 ? " …" : "")}. Nimm es dort zuerst heraus.");
        await db.PackageConfigs.Where(c => spare.Contains(c.Id)).ExecuteDeleteAsync(ct);
        db.SoftwareSets.Remove(s);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("package.set.delete", s.Name, ct: ct);
        await packages.ChangedAsync(db);
        return Answer(true, "Softwarepaket gelöscht.");
    }

    private async Task<IActionResult?> RefusedAsync(CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(Permissions.PatchingManageConfigs) ? null
        : new JsonResult(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.PatchingManageConfigs)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
}
