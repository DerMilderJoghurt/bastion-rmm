using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen „Daten und Aufbewahrung“ (ab 0.69.0): Speicherplatz, Fristen der Verläufe und Schwachstellen-Daten.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class DataSettingsModel(BastionDbContext db, LogRetention retention, Agents.AgentLogs agentLogs, Upkeep.ServerLogs serverLogs, VulnFeeds feeds, VulnScans scans, ScanPlans plans, Chat.ChatStore chatFiles, IConfiguration configuration, AuditLog audit, TimeProvider time) : PageModel
{
    public static readonly string[] VulnTables = ["vuln_cves", "vuln_ranges", "vuln_exploited", "vuln_epss", "vuln_euvd", "vuln_feeds"];
    public static readonly string[] ResultTables = ["vuln_programs", "vuln_findings", "vuln_scans", "vuln_hidden", "vuln_fixes"];

    public StorageReport Storage { get; private set; } = null!;
    public IReadOnlyList<VulnFeedEntity> Feeds { get; private set; } = [];
    public (long Bytes, int Count) ChatFiles { get; private set; }
    public int CveCount { get; private set; }
    [TempData] public string? Message { get; set; }

    public LogRetention Retention => retention;
    public Agents.AgentLogs AgentLogs => agentLogs;
    public Upkeep.ServerLogs ServerLogs => serverLogs;
    public VulnFeeds Vulnerabilities => feeds;
    public VulnScans Scans => scans;
    public ScanPlan Plan => plans.Global;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Storage = await StorageReport.LoadAsync(db, configuration.GetSection(TlsOptions.SectionName).Get<TlsOptions>() ?? new TlsOptions(), ct);
        ChatFiles = chatFiles.Usage();
        Feeds = await db.VulnFeeds.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        CveCount = await db.VulnCves.CountAsync(ct);
    }

    private Dictionary<string, int>? Read(Dictionary<string, int>? days)
        => days is not null && LogRetention.Areas.All(a => days.TryGetValue(a.Key, out var n) && a.Allows(n)) ? days : null;

    /// <summary>Was die neuen Fristen löschen würden.</summary>
    public async Task<IActionResult> OnGetPreviewAsync([FromQuery] Dictionary<string, int>? days, CancellationToken ct)
    {
        if (Read(days) is not { } wanted) return BadRequest();
        var now = time.GetUtcNow();
        var list = new List<object>();
        foreach (var a in LogRetention.Areas.Where(a => LogRetention.Shorter(retention.Days(a.Key), wanted[a.Key])))
            list.Add(new { a.Label, to = LogRetention.Text(wanted[a.Key]), count = await LogRetention.OlderAsync(db, a.Key, now.AddDays(-wanted[a.Key]), delete: false, ct) });
        return new JsonResult(list);
    }

    public async Task<IActionResult> OnPostRetentionAsync(Dictionary<string, int>? days, CancellationToken ct)
    {
        if (Read(days) is not { } wanted) return BadRequest();
        var changes = LogRetention.Areas.Where(a => retention.Days(a.Key) != wanted[a.Key]).Select(a => $"{a.Label}: {LogRetention.Text(retention.Days(a.Key))} → {LogRetention.Text(wanted[a.Key])}").ToList();
        Message = "Einstellungen gespeichert.";
        if (changes.Count == 0) return RedirectToPage();
        await retention.SaveAsync(db, wanted, ct);
        var deleted = await retention.PruneAsync(db, time.GetUtcNow(), ct);
        await chatFiles.PruneAsync(db, ct);
        await audit.WriteAsync("settings.data", null, "Aufbewahrung, " + string.Join(", ", changes) + (deleted > 0 ? $"; {deleted} alte Einträge gelöscht" : ""), ct);
        if (deleted > 0) Message = $"Gespeichert, {deleted} alte Einträge gelöscht. Den Platz verwendet die Datenbank für neue Einträge wieder.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostAgentLogsAsync(bool logs, int size, CancellationToken ct)
    {
        if (size is < 1 or > Agents.AgentLogs.MaxMegaBytes) return BadRequest();
        var changes = new List<string>();
        if (agentLogs.On != logs) changes.Add($"Agent-Logs auf dem Server speichern: {(logs ? "ein" : "aus")}");
        if (agentLogs.MegaBytes != size) changes.Add($"Agent-Logs, höchstens je Gerät: {agentLogs.MegaBytes} MB → {size} MB");
        if (changes.Count > 0)
        {
            await agentLogs.SaveAsync(db, logs, size, ct);
            await audit.WriteAsync("settings.data", null, string.Join(", ", changes), ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostServerLogsAsync(int days, int size, CancellationToken ct)
    {
        if (!Upkeep.ServerLogs.Allows(days, size)) return BadRequest();
        var changes = new List<string>();
        if (serverLogs.Days != days) changes.Add($"Protokolle von Bastion und PostgreSQL: {LogRetention.Text(serverLogs.Days)} → {LogRetention.Text(days)}");
        if (serverLogs.MegaBytes != size) changes.Add($"Protokolle von Bastion und PostgreSQL, höchstens je Protokoll: {serverLogs.MegaBytes} MB → {size} MB");
        if (changes.Count > 0)
        {
            await serverLogs.SaveAsync(db, days, size, ct);
            await audit.WriteAsync("settings.data", null, string.Join(", ", changes), ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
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
        if (feeds.Running is null) feeds.Refresh();
        await audit.WriteAsync("settings.data", null, "Schwachstellen-Daten von Hand aktualisiert", ct);
        return new JsonResult(new { ok = true, message = "Bastion lädt jetzt alle neuen und geänderten CVEs." });
    }

    public async Task<IActionResult> OnGetFeedsAsync(CancellationToken ct)
    {
        await OnGetAsync(ct);
        return Partial("_VulnFeeds", this);
    }
}
