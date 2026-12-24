using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Allgemeine Einstellungen (ab 0.64.0): die Zeitzone. Die Ports für den Netzwerkscan stehen seit 0.70.2 unter „Netzwerk“.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class GeneralModel(BastionDbContext db, AuditLog audit) : PageModel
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
}
