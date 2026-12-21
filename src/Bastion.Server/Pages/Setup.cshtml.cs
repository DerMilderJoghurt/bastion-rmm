using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Ersteinrichtung ohne Admin in der Konfiguration. Nur solange es keinen Benutzer gibt, mit Code aus dem Log.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class SetupModel(BastionDbContext db, UserService users, SetupState setup, AuditLog audit, TimeProvider time) : PageModel
{
    [BindProperty] public string Code { get; set; } = "";
    [BindProperty] public string Username { get; set; } = "admin";
    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty] public string Password2 { get; set; } = "";
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        => setup.Code is null || await db.Users.AnyAsync(ct) ? RedirectToPage("/Login") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (setup.Code is null || await db.Users.AnyAsync(ct)) return RedirectToPage("/Login");
        Username = Username.Trim();
        Error = !SecretHasher.FixedTimeEquals(Code.Trim().ToUpperInvariant(), setup.Code) ? "Der Einrichtungscode stimmt nicht. Er steht im Log des Servers."
            : !UserService.IsValidUsername(Username) ? "Benutzername: 2 bis 64 Zeichen, Buchstaben, Ziffern und . - _ @"
            : Password != Password2 ? "Die Passwörter stimmen nicht überein."
            : PasswordPolicy.Check(Password, Username);
        if (Error is not null)
        {
            Password = Password2 = "";
            return Page();
        }
        var user = await UserBootstrap.CreateFirstAdminAsync(db, users, time, Username, Password, DisplayName);
        setup.Code = null;
        await audit.WriteAsAsync(user.Id, user.Username, "setup", user.Username, "Erster Administrator angelegt");
        await users.SignInAsync(HttpContext, user, ct);
        return Redirect("/account");
    }
}
