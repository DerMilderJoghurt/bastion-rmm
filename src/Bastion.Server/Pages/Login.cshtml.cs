using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Anmeldung mit Benutzername und Passwort. Mit 2FA geht es danach auf /login/2fa weiter.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginModel(UserService users, AuditLog audit, BastionDbContext db, SetupState setup, ILogger<LoginModel> logger) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (setup.Code is not null && !await db.Users.AnyAsync(ct))
            return RedirectToPage("/Setup");
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl, CancellationToken ct)
    {
        var (result, user) = await users.CheckPasswordAsync(Username, Password, ct);
        Password = "";
        switch (result)
        {
            case UserService.LoginResult.Locked:
                logger.LogWarning("Anmeldung für gesperrtes Konto {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
                await audit.WriteAsAsync(user?.Id, Username, "login.locked", Username, error: "Zu viele Fehlversuche");
                Error = "Zu viele Fehlversuche. Das Konto ist für einige Minuten gesperrt.";
                return Page();
            case UserService.LoginResult.Invalid:
            case UserService.LoginResult.Disabled:
                logger.LogWarning("Fehlgeschlagene Anmeldung für {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
                await audit.WriteAsAsync(user?.Id, Username, "login.failed", Username, error: result == UserService.LoginResult.Disabled ? "Konto deaktiviert" : "Benutzername oder Passwort falsch");
                Error = "Benutzername oder Passwort falsch.";
                return Page();
        }

        var target = Url.IsLocalUrl(returnUrl) ? returnUrl : "/";
        if (UserService.HasTwoFactor(user!))
        {
            await HttpContext.SignInAsync(UserService.TwoFactorScheme, UserService.Principal(user!, UserService.TwoFactorScheme));
            return RedirectToPage("/LoginTwoFactor", new { returnUrl = target });
        }
        await users.SignInAsync(HttpContext, user!, ct);
        await audit.WriteAsAsync(user!.Id, user.Username, "login", user, "Passwort");
        return LocalRedirect(target);
    }
}
