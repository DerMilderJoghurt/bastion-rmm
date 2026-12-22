using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Globale Einstellung: ab wann ein fehlender Server als Warnung und als Störung gilt (ab 0.47.0).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class MonitoringModel(BastionDbContext db, OfflineSettings offline, PublicIpSettings publicIp, AuditLog audit) : PageModel
{
    public int Warn { get; private set; }
    public int Fault { get; private set; }
    public bool PublicIpLookup => publicIp.Enabled;
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public void OnGet() => (Warn, Fault) = Saved();

    public async Task<IActionResult> OnPostAsync(int warn, int fault, CancellationToken ct)
    {
        (Warn, Fault) = (warn, fault);
        Error = ModelState.IsValid ? OfflineSettings.Validate(warn, fault) : "Bitte ganze Minuten angeben.";
        if (Error is not null) return Page();
        var old = Saved();
        if (old != (warn, fault))
        {
            await offline.SaveAsync(db, warn, fault, ct);
            await audit.WriteAsync("settings.monitoring", null, $"Server offline: Warnung {old.Warn} → {warn} Minuten, Störung {old.Fault} → {fault} Minuten", ct);
        }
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

    private (int Warn, int Fault) Saved() => ((int)offline.Current.WarnAfter.TotalMinutes, (int)offline.Current.FaultAfter.TotalMinutes);
}
