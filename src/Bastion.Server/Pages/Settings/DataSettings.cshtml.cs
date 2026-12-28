using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einstellungen „Daten und Aufbewahrung“ (ab 0.69.0): Speicherplatz und Fristen der Verläufe. Die Schwachstellen haben seit 0.97.0 eine eigene Seite.</summary>
[RequirePermission(Permissions.SettingsDataView, global: true, Change = Permissions.SettingsData)]
public sealed class DataSettingsModel(BastionDbContext db, LogRetention retention, Agents.AgentLogs agentLogs, Upkeep.ServerLogs serverLogs, Chat.ChatStore chatFiles, IConfiguration configuration, AuditLog audit, TimeProvider time) : PageModel
{
    public static readonly string[] ResultTables = ["vuln_programs", "vuln_findings", "vuln_scans", "vuln_hidden", "vuln_fixes"];

    public StorageReport Storage { get; private set; } = null!;
    public (long Bytes, int Count) ChatFiles { get; private set; }
    [TempData] public string? Message { get; set; }

    public LogRetention Retention => retention;
    public Agents.AgentLogs AgentLogs => agentLogs;
    public Upkeep.ServerLogs ServerLogs => serverLogs;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Storage = await StorageReport.LoadAsync(db, configuration.GetSection(TlsOptions.SectionName).Get<TlsOptions>() ?? new TlsOptions(), ct);
        ChatFiles = chatFiles.Usage();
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
}
