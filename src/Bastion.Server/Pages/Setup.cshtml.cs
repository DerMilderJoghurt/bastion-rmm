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
    [BindProperty] public string TimeZone { get; set; } = ServerTimeZone.Current;
    public string? Error { get; private set; }
    /// <summary>Schritt, den die Seite zeigt: 1 Code, 2 Benutzer, 3 Zeitzone.</summary>
    public int Step { get; private set; } = 1;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        => setup.Code is null || await db.Users.AnyAsync(ct) ? RedirectToPage("/Login") : Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (setup.Code is null || await db.Users.AnyAsync(ct)) return RedirectToPage("/Login");
        Username = (Username ?? "").Trim();
        for (Step = 1; Step <= 3; Step++) if ((Error = Problem(Step)) is not null) break;
        if (Error is not null)
        {
            Password = Password2 = "";
            return Page();
        }
        var user = await UserBootstrap.CreateFirstAdminAsync(db, users, time, Username, Password, DisplayName);
        setup.Code = null;
        await ServerTimeZone.SaveAsync(db, TimeZone, ct);
        await audit.WriteAsAsync(user.Id, user.Username, "setup", user, $"Erster Administrator angelegt, Zeitzone {TimeZone}");
        await users.SignInAsync(HttpContext, user, ct);
        return Redirect("/account");
    }

    /// <summary>Prüft einen Schritt, bevor die Seite den nächsten zeigt. Ohne richtigen Code gibt es keine Auskunft zu den anderen.</summary>
    public async Task<IActionResult> OnPostCheckAsync(int step, CancellationToken ct)
    {
        if (setup.Code is null || await db.Users.AnyAsync(ct)) return RedirectToPage("/Login");
        Username = (Username ?? "").Trim();
        return new JsonResult(new { error = Problem(1) ?? (step == 1 ? null : Problem(step)) });
    }

    private string? Problem(int step) => step switch
    {
        1 => SecretHasher.FixedTimeEquals((Code ?? "").Trim().ToUpperInvariant(), setup.Code ?? "") ? null : "Der Einrichtungscode stimmt nicht. Er steht im Log des Servers.",
        2 => !UserService.IsValidUsername(Username) ? "Benutzername: 2 bis 64 Zeichen, Buchstaben, Ziffern und . - _ @"
            : Password != Password2 ? "Die Passwörter stimmen nicht überein."
            : PasswordPolicy.Check(Password ?? "", Username),
        _ => ServerTimeZone.IsValid(TimeZone) ? null : "Diese Zeitzone kennt der Server nicht.",
    };
}
