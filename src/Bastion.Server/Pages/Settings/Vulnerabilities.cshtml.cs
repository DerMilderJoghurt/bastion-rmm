using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen „Schwachstellen“ (eigene Seite ab 0.97.0, vorher unter „Daten &amp; Aufbewahrung“): woher die CVEs kommen und wann Bastion die Geräte scannt.</summary>
[RequirePermission(Permissions.SettingsVulnerabilitiesView, global: true, Change = Permissions.SettingsVulnerabilities)]
[HandlerPermission(Permissions.SettingsVulnerabilitiesRefresh, "Refresh")]
public sealed class VulnerabilitiesModel(BastionDbContext db, VulnFeeds feeds, VulnScans scans, ScanPlans plans, IConfiguration configuration, AuditLog audit, Demo.DemoMode demo, IServiceScopeFactory scopes, TimeProvider time) : PageModel
{
    public static readonly string[] VulnTables = ["vuln_cves", "vuln_ranges", "vuln_exploited", "vuln_epss", "vuln_euvd", "vuln_feeds"];

    public StorageReport Storage { get; private set; } = null!;
    public IReadOnlyList<VulnFeedEntity> Feeds { get; private set; } = [];
    public int CveCount { get; private set; }
    [TempData] public string? Message { get; set; }

    public VulnFeeds Vulnerabilities => feeds;
    public VulnScans Scans => scans;
    public ScanPlan Plan => plans.Global;

    /// <summary>Eine Quelle in der Liste. <paramref name="Error"/> gehört zum letzten Abruf, <paramref name="Status"/> zum laufenden.</summary>
    public sealed record FeedRow(string Name, FeedStatus Status, string Loaded, string Result, string Badge, string? Error);
    public IReadOnlyList<FeedRow> FeedRows => Rows(Feeds, feeds.Progress);

    public static IReadOnlyList<FeedRow> Rows(IReadOnlyList<VulnFeedEntity> feeds, FeedProgress progress)
    {
        static string At(DateTimeOffset? d) => d is { } x ? x.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "–";
        var known = feeds.GroupBy(f => FeedProgress.Group(f.Key)).ToDictionary(g => g.Key, g => g.ToList());
        return [.. known.Keys.Concat(progress.Groups.Where(g => !known.ContainsKey(g))).Select(name =>
        {
            var parts = known.GetValueOrDefault(name) ?? [];
            var failed = parts.Where(f => f.Error is not null).MaxBy(f => f.TriedUtc);
            // „nvd“ und „msrc“ sind auch Sammelnummern, geladen werden die einzelnen Dateien.
            var open = parts.Count == 0 || parts.Any(f => f.FetchedUtc is null && f.Key is not ("nvd" or "msrc"));
            var (result, badge) = failed is not null ? ("Fehler", "bad") : open ? ("Unvollständig", "warn") : ("Aktuell", "ok");
            // Eine Quelle kann aus mehreren Abrufen bestehen. Die Uhrzeit zeigt, ob der Fehler neu ist oder von einem früheren Lauf stammt.
            return new FeedRow(name, progress.Of(name, failed is not null, parts.Any(f => f.FetchedUtc is not null)), At(parts.Max(f => f.FetchedUtc)), result, badge,
                failed is null ? null : (failed.TriedUtc is { } tried ? $"{At(tried)}: " : "") + failed.Error);
        })];
    }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Storage = await StorageReport.LoadAsync(db, configuration.GetSection(TlsOptions.SectionName).Get<TlsOptions>() ?? new TlsOptions(), ct);
        Feeds = await db.VulnFeeds.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        CveCount = await db.VulnCves.CountAsync(ct);
    }

    public async Task<IActionResult> OnPostVulnerabilitiesAsync(bool on, int hours, int every, string? when, int from, int to, string? at, bool catchUp, bool files, int parallel, CancellationToken ct)
    {
        if (hours is < 0 or > VulnFeeds.MaxHours || parallel is < 1 or > VulnScans.MaxParallel || ScanPlan.Read(every, when, from, to, at, catchUp) is not { } plan) return BadRequest();
        static string Yes(bool b) => b ? "ein" : "aus";
        var changes = new List<string>();
        if (feeds.Enabled != on) changes.Add($"Schwachstellen-Daten laden: {Yes(on)}");
        if (feeds.Hours != hours) changes.Add($"Schwachstellen-Daten: {VulnFeeds.HoursText(feeds.Hours)} → {VulnFeeds.HoursText(hours)}");
        if (plans.Global != plan) changes.Add($"Geräte auf Schwachstellen scannen: {plans.Global.Text} → {plan.Text}");
        if (scans.Files != files) changes.Add($"Programme ohne Installation und Setup-Dateien suchen: {Yes(files)}");
        if (scans.Parallel != parallel) changes.Add($"Gleichzeitige Schwachstellen-Scans: {scans.Parallel} → {parallel}");
        if (changes.Count > 0)
        {
            await feeds.SaveAsync(db, on, hours, ct);
            await plans.SaveAsync(db, ScanPlans.GlobalScope, Guid.Empty, plan, ct);
            await scans.SaveAsync(db, files, parallel, ct);
            await audit.WriteAsync("settings.data", null, string.Join(", ", changes), ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRefreshAsync(CancellationToken ct)
    {
        if (!feeds.Enabled) return new JsonResult(new { ok = false, message = "Das Laden der Daten ist ausgeschaltet." });
        if (demo.Enabled) Demo.DemoVulnerabilities.Play(feeds, scopes, time); else if (feeds.Running is null) feeds.Refresh();
        await audit.WriteAsync("settings.data", null, "Schwachstellen-Daten von Hand aktualisiert", ct);
        return new JsonResult(new { ok = true, message = "Bastion lädt jetzt alle neuen und geänderten CVEs." });
    }

    public async Task<IActionResult> OnGetFeedsAsync(CancellationToken ct)
    {
        await OnGetAsync(ct);
        return Partial("_VulnFeeds", this);
    }

    /// <summary>Laufender Stand, damit die Seite ihn ohne Neuladen zeigt.</summary>
    public async Task<IActionResult> OnGetFeedStatusAsync(CancellationToken ct)
    {
        Feeds = await db.VulnFeeds.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        return new JsonResult(new { running = feeds.Running is not null || feeds.Playing, rows = FeedRows.Select(r => new { r.Name, r.Status.Badge, r.Status.Text, r.Status.Word, r.Status.Detail, r.Status.Percent, r.Loaded, r.Result, ResultBadge = r.Badge, r.Error }) });
    }
}
