using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Allgemeine Einstellungen (ab 0.64.0): die Zeitzone. Die Ports für den Netzwerkscan stehen seit 0.70.2 unter „Netzwerk“.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class GeneralModel(BastionDbContext db, QueueSettings queue, AutomaticReturn returns, AuditLog audit) : PageModel
{
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnPostAsync(string? timezone, CancellationToken ct)
    {
        if (!ServerTimeZone.IsValid(timezone)) return BadRequest();
        var old = ServerTimeZone.Current;
        await ServerTimeZone.SaveAsync(db, timezone!, ct);
        if (old != timezone) await audit.WriteAsync("settings.general", null, $"Zeitzone: {old} → {timezone}", ct);
        Message = "Zeitzone gespeichert.";
        return RedirectToPage();
    }

    public bool ReturnsAutomatically => returns.Enabled;

    /// <summary>Früheren Eintrag nach einer Neuinstallation von selbst übernehmen (ab 0.91.0).</summary>
    public async Task<IActionResult> OnPostReturnAsync(bool on, CancellationToken ct)
    {
        if (returns.Enabled != on)
        {
            await returns.SaveAsync(db, on, ct);
            await audit.WriteAsync("settings.general", null, $"Früheren Eintrag automatisch übernehmen: {(on ? "ein" : "aus")}", ct);
        }
        Message = "Einstellungen gespeichert.";
        return RedirectToPage();
    }

    public QueueSettings Queue => queue;

    /// <summary>Wie lange Aufträge für Geräte warten, die offline sind (ab 0.70.4). Was schon wartet, behält seine Frist.</summary>
    public async Task<IActionResult> OnPostQueueAsync(int days, CancellationToken ct)
    {
        if (!QueueSettings.IsValid(days)) return BadRequest();
        if (queue.Days != days)
        {
            var change = $"Vorgemerkte Aufträge verfallen nach {QueueSettings.DaysText(queue.Days)} → {QueueSettings.DaysText(days)}";
            await queue.SaveAsync(db, days, ct);
            await audit.WriteAsync("settings.general", null, change, ct);
        }
        Message = "Gespeichert. Die neue Frist gilt für alles, was ab jetzt vorgemerkt wird.";
        return RedirectToPage();
    }
}
