using Bastion.Server.Data;
using Bastion.Server.SignIn;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace Bastion.Server.Pages;

/// <summary>Neues Kennwort mit dem Link aus der Mail (ab 0.113.0). Er steht hinter dem # und kommt erst mit dem Formular zum Server. Angemeldet ist danach niemand, der zweite Faktor bleibt nötig.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginResetModel(BastionDbContext db, SignInWays ways, PasswordResets resets, UserService users, LoginLog log, AuditLog audit) : PageModel
{
    public string? Error { get; private set; }
    /// <summary>Der Link gilt nicht mehr.</summary>
    public bool Gone { get; private set; }
    public string Token { get; private set; } = "";

    public IActionResult OnGet() => ways.ResetOpen ? Page() : RedirectToPage("/Login");

    public async Task<IActionResult> OnPostAsync(string? token, string? password, string? password2, CancellationToken ct)
    {
        if (!ways.ResetOpen) return RedirectToPage("/Login");
        token = (token ?? "").Trim().ToUpperInvariant();
        if (await resets.FindAsync(db, token, ct) is not { } user)
        {
            await log.WriteAsync(null, "", "login.failed", "", error: "Link für ein neues Kennwort ungültig oder abgelaufen");
            Gone = true;
            return Page();
        }
        Error = password != password2 ? "Die Passwörter stimmen nicht überein." : PasswordPolicy.Check(password, user.Username);
        if (Error is not null) { Token = token; return Page(); }
        if (!await resets.UseAsync(db, users, user, token, password!, ct)) { Gone = true; return Page(); }
        await audit.WriteAsAsync(user.Id, user.Username, "login.reset", user);
        await resets.TellAsync(user, ct);
        return Redirect("/login?why=reset");
    }
}
