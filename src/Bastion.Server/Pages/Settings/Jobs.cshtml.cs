using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>„Jobs“ (ab 0.100.0): was für alle Jobs gilt und womit neue vorbelegt sind.</summary>
[RequirePermission(Permissions.SettingsJobsView, global: true, Change = Permissions.SettingsJobs)]
public sealed class JobsModel(BastionDbContext db, JobSettings settings, JobService jobs, LogRetention retention, AuditLog audit, TimeProvider time) : PageModel
{
    [TempData] public string? Message { get; set; }

    public JobSettings Settings => settings;
    public static LogArea Area { get; } = LogRetention.Areas.First(a => a.Key == LogRetention.Jobs);
    public int Days => retention.Days(LogRetention.Jobs);

    public void OnGet() { }

    /// <summary>Was die neue Frist löschen würde.</summary>
    public async Task<IActionResult> OnGetPreviewAsync(int days, CancellationToken ct)
    {
        if (!Area.Allows(days)) return BadRequest();
        if (!LogRetention.Shorter(Days, days)) return new JsonResult(Array.Empty<object>());
        return new JsonResult(new[] { new { Area.Label, to = LogRetention.Text(days), count = await LogRetention.OlderAsync(db, Area.Key, time.GetUtcNow().AddDays(-days), delete: false, ct) } });
    }

    /// <summary>Vorgaben für alle Jobs.</summary>
    /// <param name="bootDelay">Sekunden nach dem Start des Geräts, für Jobs ohne eigene Angabe.</param>
    /// <param name="catchUp">Minuten, vorbelegt bei neuen Jobs.</param>
    /// <param name="alarm">none, warn oder bad, vorbelegt bei neuen Jobs.</param>
    /// <param name="days">So viele Tage bleibt der Verlauf, 0 = unbegrenzt.</param>
    public async Task<IActionResult> OnPostAsync(int bootDelay, int catchUp, string? alarm, int days, CancellationToken ct)
    {
        alarm ??= settings.Alarm;
        if (JobSettings.Problem(bootDelay, catchUp, alarm) is not null || !Area.Allows(days)) return BadRequest();
        List<string> changes = [];
        void Changed(string what, string from, string to) { if (from != to) changes.Add($"{what}: {from} → {to}"); }
        Changed("Verzögerung nach dem Start", JobSettings.DelayText(settings.BootDelay), JobSettings.DelayText(bootDelay));
        Changed("Verpasste Läufe nachholen", JobPlan.Span(settings.CatchUp), JobPlan.Span(catchUp));
        Changed("Alarm bei einem Fehler", JobRules.Label(JobRules.Alarms, settings.Alarm), JobRules.Label(JobRules.Alarms, alarm));
        Changed("Verlauf aufbewahren", LogRetention.Text(Days), LogRetention.Text(days));
        Message = "Einstellungen gespeichert.";
        if (changes.Count == 0) return RedirectToPage();
        await settings.SaveAsync(db, bootDelay, catchUp, alarm, ct);
        if (Days != days)
        {
            await retention.SaveAsync(db, LogRetention.Areas.ToDictionary(a => a.Key, a => a.Key == Area.Key ? days : retention.Days(a.Key)), ct);
            if (await retention.PruneAsync(db, time.GetUtcNow(), ct) is > 0 and var deleted) Message = $"Gespeichert, {deleted} alte Einträge gelöscht.";
        }
        await audit.WriteAsync("settings.jobs", null, string.Join(", ", changes), ct);
        // Wer gerade auf die Zeit nach dem Start wartet, bekommt die neue.
        await jobs.ChangedAsync(db);
        return RedirectToPage();
    }
}
