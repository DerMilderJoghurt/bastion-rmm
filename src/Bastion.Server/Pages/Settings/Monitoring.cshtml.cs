using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Globale Einstellung: ab wann ein fehlender Server als Warnung und als Störung gilt (ab 0.47.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed partial class MonitoringModel(BastionDbContext db, OfflineSettings offline, RebootRules reboots, InterfaceSettings interfaces, PublicIpSettings publicIp, InventorySettings inventory, InventorySync sync, ExtensionCatalog agents, ServiceExclusions exclusions, AvailabilityWindow window, LogRetention retention, UserAccess userAccess, AuditLog audit) : PageModel
{
    /// <summary>Leer = Allgemein, sonst services oder availability (ab 0.70.2).</summary>
    [BindProperty(SupportsGet = true)] public string? Tab { get; set; }
    public string Excluded => string.Join('\n', exclusions.Entries);
    /// <summary>Ab 0.83.0, siehe <see cref="Topology.Dependencies"/>.</summary>
    public bool DependenciesOn { get; private set; }
    public int Warn { get; private set; }
    public int Fault { get; private set; }
    public bool PublicIpLookup => publicIp.Enabled;
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public Task OnGetAsync(CancellationToken ct)
    {
        (Warn, Fault) = Saved();
        return CountAsync(ct);
    }

    private async Task CountAsync(CancellationToken ct)
    {
        DependenciesOn = await db.Settings.Where(s => s.Key == Topology.Dependencies.SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct) != "off";
        OldAgents = (await db.Agents.Select(a => a.AgentVersion).ToListAsync(ct)).Count(v => !AgentFeatures.Supports(v, AgentFeatures.InventoryIntervalMinVersion));
    }

    public async Task<IActionResult> OnPostAsync(int warn, int fault, CancellationToken ct)
    {
        (Warn, Fault) = (warn, fault);
        Error = ModelState.IsValid ? OfflineSettings.Validate(warn, fault) : "Bitte ganze Minuten angeben.";
        if (Error is not null)
        {
            await CountAsync(ct);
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

    public async Task<IActionResult> OnPostPublicIpAsync(bool on, CancellationToken ct)
    {
        if (publicIp.Enabled != on)
        {
            await publicIp.SaveAsync(db, on, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Öffentliche IP im Internet abfragen: {(on ? "ein" : "aus")}", ct);
        }
        Message = on ? "Die öffentliche IP kommt mit der nächsten Inventarisierung." : "Die Abfrage ist ausgeschaltet.";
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

    public int InventoryMinutes => inventory.Minutes;
    /// <summary>Geräte, deren Agent die Einstellung noch nicht kennt.</summary>
    public int OldAgents { get; private set; }

    public FullInventoryPlan Full => sync.Plan;

    public async Task<IActionResult> OnPostInventoryAsync(int minutes, int full, string? when, string? at, bool catchUp, CancellationToken ct)
    {
        if (minutes is < InventorySettings.Min or > InventorySettings.Max || full is < 1 or > FullInventoryPlan.MaxHours) return BadRequest();
        var plan = new FullInventoryPlan(full, when == "fixed" ? Bastion.Server.Assignments.FixedTime.Parse(at) : null, catchUp || when != "fixed").Clean();
        if (inventory.Minutes is var old && old != minutes)
        {
            await inventory.SaveAsync(db, minutes, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Inventarisierung: {InventorySettings.Text(old)} → {InventorySettings.Text(minutes)}", ct);
            await agents.PushAsync();
        }
        if (sync.Plan is var before && before != plan)
        {
            await sync.SaveAsync(db, plan, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Voller Inventar-Abgleich: {before.Text} → {plan.Text}", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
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
