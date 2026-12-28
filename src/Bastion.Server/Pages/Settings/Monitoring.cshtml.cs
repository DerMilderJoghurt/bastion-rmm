using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>„Ausfälle &amp; Status“: ab wann ein fehlender Server als Warnung und als Störung gilt (ab 0.47.0). Inventar und öffentliche IP stehen seit 0.97.0 unter „Inventar &amp; Aufträge“.</summary>
[RequirePermission(Permissions.SettingsMonitoringView, global: true, Change = Permissions.SettingsMonitoring)]
public sealed partial class MonitoringModel(BastionDbContext db, OfflineSettings offline, RebootRules reboots, InterfaceSettings interfaces, ServiceExclusions exclusions, AvailabilityWindow window, LogRetention retention, UserAccess userAccess, AuditLog audit) : PageModel
{
    /// <summary>Leer = Ausfälle, sonst services oder availability (ab 0.70.2).</summary>
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    public string Excluded => string.Join('\n', exclusions.Entries);
    /// <summary>Ab 0.83.0, siehe <see cref="Topology.Dependencies"/>.</summary>
    public bool DependenciesOn { get; private set; }
    public int Warn { get; private set; }
    public int Fault { get; private set; }
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public Task OnGetAsync(CancellationToken ct)
    {
        (Warn, Fault) = Saved();
        return LoadAsync(ct);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        DependenciesOn = await db.Settings.Where(s => s.Key == Topology.Dependencies.SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct) != "off";
    }

    public async Task<IActionResult> OnPostAsync(int warn, int fault, CancellationToken ct)
    {
        (Warn, Fault) = (warn, fault);
        Error = ModelState.IsValid ? OfflineSettings.Validate(warn, fault) : "Bitte ganze Minuten angeben.";
        if (Error is not null)
        {
            await LoadAsync(ct);
            return Page();
        }
        var old = Saved();
        if (old != (warn, fault))
        {
            await offline.SaveAsync(db, warn, fault, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Gerät offline: Warnung {old.Warn} → {warn} Minuten, Störung {old.Fault} → {fault} Minuten", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDependenciesAsync(bool on, [FromServices] Topology.Dependencies dependencies, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Topology.Dependencies.SettingKey, ct);
        if (row is null) db.Settings.Add(row = new() { Key = Topology.Dependencies.SettingKey });
        row.Value = on ? "on" : "off";
        await db.SaveChangesAsync(ct);
        dependencies.Forget();
        await audit.WriteAsync("settings.monitoring", null, $"Abhängigkeiten zwischen Geräten: {(on ? "ein" : "aus")}", ct);
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public int AvailabilityHours => window.Hours;
    public int AvailabilityDays => window.Days;
    /// <summary>Tage, 0 = unbegrenzt.</summary>
    public int AvailabilityKept => retention.Days(LogRetention.Availability);

    public async Task<IActionResult> OnPostAvailabilityWindowAsync(int hours, int days, CancellationToken ct)
    {
        if (!ModelState.IsValid || !AvailabilityWindow.IsValid(hours, days)) return BadRequest();
        if ((window.Hours, window.Days) is var old && old != (hours, days))
        {
            await window.SaveAsync(db, hours, days, ct);
            await audit.WriteAsync("settings.availability", null, $"Zeitstrahl: {AvailabilityWindow.HoursText(old.Hours)} → {AvailabilityWindow.HoursText(hours)}, Tage: {old.Days} → {days}", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage(new { tab = "availability" });
    }

    public bool Counts(RebootRules.Reason reason) => !reboots.Ignored.Contains(reason.Name);

    public async Task<IActionResult> OnPostRebootAsync(string[]? reasons, CancellationToken ct)
    {
        var ignored = RebootRules.All.Where(r => reasons?.Contains(r.Name) != true).ToList();
        if (!reboots.Ignored.SetEquals(ignored.Select(r => r.Name)))
        {
            await reboots.SaveAsync(db, ignored.Select(r => r.Name), ct);
            await audit.WriteAsync("settings.monitoring", null, "Neustart ausstehend, ausgeblendete Gründe: " + (ignored.Count > 0 ? string.Join(", ", ignored.Select(r => r.Label)) : "keine"), ct);
            // Auch das Agent-Fenster zeigt den Hinweis.
            await interfaces.PushAsync(db, db.Agents, ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    private (int Warn, int Fault) Saved() => ((int)offline.Current.WarnAfter.TotalMinutes, (int)offline.Current.FaultAfter.TotalMinutes);
}
