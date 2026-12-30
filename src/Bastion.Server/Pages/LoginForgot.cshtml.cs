using Bastion.Server.SignIn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;

namespace Bastion.Server.Pages;

/// <summary>„Kennwort vergessen“ (ab 0.113.0). Die Antwort verrät nie, ob es das Konto gibt.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginForgotModel(SignInWays ways, PasswordResets resets) : PageModel
{
    public bool Sent { get; private set; }

    public IActionResult OnGet() => ways.ResetOpen ? Page() : RedirectToPage("/Login");

    public IActionResult OnPost(string? who)
    {
        if (!ways.ResetOpen) return RedirectToPage("/Login");
        if (who?.Trim() is { Length: > 0 and <= 254 } text) resets.Ask(text, HttpContext.Connection.RemoteIpAddress is { } ip ? Bastion.Server.Users.AccessEntry.Plain(ip).ToString() : "");
        Sent = true;
        return Page();
    }
}
