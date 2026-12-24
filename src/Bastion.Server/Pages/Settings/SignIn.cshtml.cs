using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Automatisches Abmelden, Vorgabe für alle (ab 0.70.3).</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class SignInModel(BastionDbContext db, SignOutSettings settings, AuditLog audit) : PageModel
{
    public SignOutRule Rule => settings.Current;
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnPostAsync(bool close, bool lockPc, int minutes, CancellationToken ct)
    {
        if (!SignOutRule.Valid(minutes)) return BadRequest();
        var rule = new SignOutRule { Close = close, Lock = lockPc, Minutes = minutes };
        if (rule != settings.Current)
        {
            var old = settings.Current.Summary;
            await settings.SaveAsync(db, rule, ct);
            await audit.WriteAsync("settings.signout", null, $"{old} → {rule.Summary}", ct);
        }
        Message = "Gespeichert. Gilt sofort, auch für alle, die schon angemeldet sind.";
        return RedirectToPage();
    }
}
