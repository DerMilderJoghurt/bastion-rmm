using Bastion.Server.Data;
using Bastion.Server.Notifications;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Automatisches Abmelden (ab 0.70.3), 2FA-Pflicht (ab 0.76.1), dazu ab 0.89.0 Kontosperre, Kennwortregeln, Meldungen, Einbetten und Passkey-Adresse. Alles gilt für alle.</summary>
[RequirePermission(Permissions.SettingsSigninView, global: true, Change = Permissions.SettingsSignin)]
public sealed class SignInModel(BastionDbContext db, SignOutSettings settings, TwoFactorSettings twoFactor, LoginRules rules, Notifier notifier, SignIn.SignInWays ways, UserAccess access, AuditLog audit) : PageModel
{
    public SignOutRule Rule => settings.Current;
    public string TwoFactor => twoFactor.Mode;
    /// <summary>Was in den Feldern steht: gespeichert oder, nach einem Fehler, eben eingegeben.</summary>
    public LoginRules.Values Login { get; private set; } = new();
    public SignIn.SignInWays Ways => ways;
    public bool CanNotify => notifier.Settings.Any;
    /// <summary>Adresse, unter der man Bastion gerade geöffnet hat, wenn Passkeys mit ihr gehen.</summary>
    public string? Here => LoginRules.CheckAddress($"{Request.Scheme}://{Request.Host}").Text;
    /// <summary>Aktive Benutzer ohne zweiten Faktor, für die die globale Pflicht gilt oder gelten würde.</summary>
    public IReadOnlyList<string> Without { get; private set; } = [];
    /// <summary>Namentlich ausgenommen.</summary>
    public IReadOnlyList<string> Exempt { get; private set; } = [];
    public bool SeesUsers { get; private set; }
    [TempData] public string? Message { get; set; }
    public string? Error { get; private set; }

    public Task OnGetAsync(CancellationToken ct) => LoadAsync(rules.Current, ct);

    private async Task LoadAsync(LoginRules.Values login, CancellationToken ct)
    {
        Login = login;
        SeesUsers = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersView);
        var active = await db.Users.AsNoTracking().Where(u => !u.Disabled).OrderBy(u => u.Username).Select(u => new { Name = u.DisplayName == "" ? u.Username : u.DisplayName, u.TwoFactorExempt, Has = u.TotpEnabled || u.Passkeys.Count > 0 }).ToListAsync(ct);
        (Without, Exempt) = ([.. active.Where(u => !u.Has && !u.TwoFactorExempt).Select(u => u.Name)], [.. active.Where(u => u.TwoFactorExempt).Select(u => u.Name)]);
    }

    public async Task<IActionResult> OnPostTwoFactorAsync(string? mode, CancellationToken ct)
    {
        if (mode is not ("off" or "new" or "all")) return BadRequest();
        if (mode != twoFactor.Mode)
        {
            await twoFactor.SaveAsync(db, mode, ct);
            await audit.WriteAsync("settings.2fa", null, mode switch { "all" => "2FA ist für alle Pflicht", "new" => "2FA ist für neue Benutzer Pflicht", _ => "2FA ist freiwillig" }, ct);
        }
        Message = mode switch
        {
            "all" => "Gespeichert. Wer noch keine 2FA hat, richtet sie bei der nächsten Seite oder Anmeldung ein.",
            "new" => "Gespeichert. Wer ab jetzt angelegt wird, muss 2FA einrichten. Für alle anderen ändert sich nichts.",
            _ => "Gespeichert. 2FA ist jetzt freiwillig, außer bei Benutzern mit eigener Pflicht.",
        };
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

    private async Task<IActionResult> SaveAsync(LoginRules.Values wanted, string? error, string action, Func<LoginRules.Values, string> text, string done, CancellationToken ct)
    {
        if (error is null && !wanted.Valid) error = "Bitte die Zahlen prüfen.";
        if (error is not null)
        {
            Error = error;
            await LoadAsync(wanted, ct);
            return Page();
        }
        if (wanted != rules.Current)
        {
            var old = text(rules.Current);
            await rules.SaveAsync(db, wanted, ct);
            await audit.WriteAsync(action, null, $"{old} → {text(wanted)}", ct);
        }
        Message = done;
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostLockAsync(int attempts, int lockMinutes, CancellationToken ct)
        => SaveAsync(rules.Current with { Attempts = attempts, Minutes = lockMinutes }, null, "settings.lockout", v => v.LockText, "Gespeichert. Wer schon gesperrt ist, bleibt es bis zum Ende seiner Frist.", ct);

    public Task<IActionResult> OnPostPasswordAsync(int minLength, int upper, int lower, int digits, int special, CancellationToken ct)
    {
        var demand = new PasswordDemand { MinLength = minLength, Upper = upper, Lower = lower, Digits = digits, Special = special };
        return SaveAsync(rules.Current with { Password = demand }, demand.Error, "settings.password", v => v.Demand.Text, "Gespeichert. Gilt für jedes neue Kennwort, vorhandene bleiben gültig.", ct);
    }

    /// <summary>„Passwort vergessen“ (ab 0.113.0): für alle oder für niemanden.</summary>
    public async Task<IActionResult> OnPostResetAsync(bool reset, CancellationToken ct)
    {
        if (reset && !ways.Current.Reset && ways.ResetMissing is { } missing) { Error = missing; await LoadAsync(rules.Current, ct); return Page(); }
        if (reset != ways.Current.Reset)
        {
            await ways.SaveAsync(db, ways.Current with { Reset = reset }, ct);
            await audit.WriteAsync("settings.reset", null, reset ? "eingeschaltet" : "ausgeschaltet", ct);
        }
        Message = reset ? "Gespeichert. „Passwort vergessen?“ steht jetzt auf der Anmeldeseite." : "Gespeichert. Neue Kennwörter setzt nur noch, wer Benutzer verwaltet.";
        return RedirectToPage();
    }

    public Task<IActionResult> OnPostAlertsAsync(string? alerts, int alertMinutes, CancellationToken ct)
        => SaveAsync(rules.Current with { Alerts = alerts ?? "", AlertMinutes = alertMinutes }, null, "settings.alerts", v => v.AlertText, "Gespeichert.", ct);

    public Task<IActionResult> OnPostEmbedAsync(string? embed, CancellationToken ct)
    {
        var (text, error) = LoginRules.CheckEmbed(embed);
        return SaveAsync(rules.Current with { Embed = text ?? embed ?? "" }, error, "settings.embed", v => v.Embed.Length > 0 ? v.Embed : "niemand", "Gespeichert. Gilt ab der nächsten Seite.", ct);
    }

    public Task<IActionResult> OnPostAddressAsync(string? address, CancellationToken ct)
    {
        var (text, error) = LoginRules.CheckAddress(address);
        return SaveAsync(rules.Current with { Address = text ?? address ?? "" }, error, "settings.address", v => v.Address.Length > 0 ? v.Address : "die gerade benutzte Adresse", "Gespeichert. Gilt für neue Passkeys und die nächste Anmeldung.", ct);
    }
}
