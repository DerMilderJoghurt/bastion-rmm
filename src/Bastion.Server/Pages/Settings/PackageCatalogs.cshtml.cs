using Bastion.Server.Data;
using Bastion.Server.Packages;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Wie oft Bastion die Paketkataloge neu holt, wie frisch sie sind und „Jetzt laden“ (ab 0.106.0).</summary>
[RequirePermission(Permissions.SettingsCatalogsView, global: true, Change = Permissions.SettingsCatalogs)]
[HandlerPermission(Permissions.SettingsCatalogsLoad, "Load")]
public sealed class PackageCatalogsModel(BastionDbContext db, PackageCatalog catalog, CatalogPlan plan, ExtensionCatalog extensions, AuditLog audit, TimeProvider time) : PageModel
{
    /// <param name="Devices">Geräte, für die diese Quelle in Frage kommt. Ohne ein einziges holt Bastion den Katalog nicht von selbst.</param>
    public sealed record Row(string Key, string Label, string From, int Hours, int Count, int Repositories, int Devices, DateTimeOffset? Checked, DateTimeOffset? Fetched, DateTimeOffset? Next, string Badge, string State, string? Hint, bool Busy);

    [TempData] public string? Message { get; set; }
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        var feeds = (await db.PackageFeeds.AsNoTracking().Select(f => new { f.Manager, f.Count, f.CheckedUtc, f.FetchedUtc, f.Error }).ToListAsync(ct)).ToLookup(f => f.Manager);
        var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.SmallJson == null).GroupBy(a => a.OsPlatform).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        // Der gemeinsame Katalog von APT und DNF zählt jedes Paket einmal, auch wenn mehrere Paketquellen es haben.
        var counts = await db.PackageCatalog.AsNoTracking().GroupBy(p => p.Manager).ToDictionaryAsync(g => g.Key, g => g.Count(), ct);
        var now = time.GetUtcNow();
        Rows = [.. CatalogPlan.Sources.Select(key =>
        {
            var source = PackageRules.Find(extensions, key)!;
            var all = source.Managers.SelectMany(m => feeds[m]).ToList();
            var error = all.Select(f => f.Error).FirstOrDefault(e => e is not null);
            var (count, there, last) = (source.Managers.Sum(m => counts.GetValueOrDefault(m)), devices.GetValueOrDefault(source.Platform), all.Max(f => f.CheckedUtc));
            var linux = source.Platform == "linux";
            var (badge, state) = catalog.Loading(key) ? ("info", "Wird geladen") : catalog.Waiting(key) ? ("info", "Wartet") : error is not null ? ("bad", "Fehler")
                : all.Count > 0 ? ("ok", "Aktuell") : ("outline", there == 0 ? "Kein passendes Gerät" : "Noch nicht geladen");
            var hint = error is not null ? error : all.Count == 0 && there == 0 ? "Von selbst holt Bastion ihn, sobald es eines gibt." : all.Count == 0 && linux ? "Kommt, sobald ein Gerät online ist." : null;
            return new Row(key, source.Label, linux ? "Von den Geräten" : "Direkt vom Hersteller", plan.Hours(key), count, linux ? all.Count : 0, there, last, all.Max(f => f.FetchedUtc), there == 0 ? null : plan.Next(key, last, error is not null && !linux), badge, state, hint, catalog.Loading(key) || catalog.Waiting(key));
        })];
    }

    /// <summary>Stunden je Quelle, 0 = nur von Hand.</summary>
    public async Task<IActionResult> OnPostPlanAsync(int winget, int brew, int apt, int dnf, CancellationToken ct)
    {
        var hours = new Dictionary<string, int> { ["winget"] = winget, ["brew"] = brew, ["apt"] = apt, ["dnf"] = dnf };
        if (hours.Values.Any(h => !CatalogPlan.Valid(h))) return BadRequest();
        var changes = hours.Where(h => plan.Hours(h.Key) != h.Value).Select(h => $"{PackageRules.Find(extensions, h.Key)!.Label}: {CatalogPlan.Text(plan.Hours(h.Key))} → {CatalogPlan.Text(h.Value)}").ToList();
        if (changes.Count > 0)
        {
            await plan.SaveAsync(db, hours, ct);
            await audit.WriteAsync("package.catalog.plan", null, string.Join(", ", changes), ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    /// <param name="source">winget, brew, apt oder dnf. Leer = alle.</param>
    public async Task<IActionResult> OnPostLoadAsync(string? source, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(source) && !CatalogPlan.Has(source)) return BadRequest();
        // Ohne Angabe nur, wofür es Geräte gibt. Einzeln geht jede Quelle.
        var platforms = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => a.OsPlatform).Distinct().ToListAsync(ct)).ToHashSet();
        var wanted = string.IsNullOrEmpty(source) ? CatalogPlan.Sources.Where(s => platforms.Contains(PackageRules.Find(extensions, s)!.Platform)).ToList() : [source];
        if (wanted.Count == 0) return new JsonResult(new { ok = false, message = "Es gibt noch kein Gerät. Welche Kataloge Bastion braucht, richtet sich nach deinen Geräten." });
        var added = catalog.Request(wanted, User.Identity?.Name ?? "unbekannt");
        if (added.Count == 0) return new JsonResult(new { ok = false, message = wanted.Count == 1 ? "Dieser Katalog wird gerade schon geladen." : "Die Kataloge werden gerade schon geladen." });
        var names = string.Join(", ", added.Select(s => PackageRules.Find(extensions, s)!.Label));
        await audit.WriteAsync("package.catalog.refresh", names, "", ct);
        return new JsonResult(new { ok = true, message = added.Count == 1 ? $"Der Katalog von {names} wird geladen." : $"Die Kataloge werden geladen: {names}." });
    }
}
