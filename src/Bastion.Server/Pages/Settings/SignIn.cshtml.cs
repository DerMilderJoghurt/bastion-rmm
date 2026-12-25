using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Automatisches Abmelden (ab 0.70.3) und 2FA-Pflicht (ab 0.76.1), jeweils als Vorgabe für alle.</summary>
[RequirePermission(Permissions.SettingsManage, global: true)]
public sealed class SignInModel(BastionDbContext db, SignOutSettings settings, TwoFactorSettings twoFactor, UserAccess access, AuditLog audit) : PageModel
{
    public SignOutRule Rule => settings.Current;
    public bool TwoFactor => twoFactor.Required;
    /// <summary>Aktive Benutzer ohne zweiten Faktor, für die die globale Pflicht gilt oder gelten würde.</summary>
    public IReadOnlyList<string> Without { get; private set; } = [];
    /// <summary>Namentlich ausgenommen.</summary>
    public IReadOnlyList<string> Exempt { get; private set; } = [];
    public bool SeesUsers { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        SeesUsers = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersView);
        var active = await db.Users.AsNoTracking().Where(u => !u.Disabled).OrderBy(u => u.Username).Select(u => new { Name = u.DisplayName == "" ? u.Username : u.DisplayName, u.TwoFactorExempt, Has = u.TotpEnabled || u.Passkeys.Count > 0 }).ToListAsync(ct);
        (Without, Exempt) = ([.. active.Where(u => !u.Has && !u.TwoFactorExempt).Select(u => u.Name)], [.. active.Where(u => u.TwoFactorExempt).Select(u => u.Name)]);
    }

    public async Task<IActionResult> OnPostTwoFactorAsync(bool required, CancellationToken ct)
    {
        if (required != twoFactor.Required)
        {
            await twoFactor.SaveAsync(db, required, ct);
            await audit.WriteAsync("settings.2fa", null, required ? "2FA ist für alle Pflicht" : "2FA ist freiwillig", ct);
        }
        Message = required ? "Gespeichert. Wer noch keine 2FA hat, richtet sie bei der nächsten Seite oder Anmeldung ein." : "Gespeichert. 2FA ist jetzt freiwillig, außer bei Benutzern mit eigener Pflicht.";
        return RedirectToPage();
    }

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
