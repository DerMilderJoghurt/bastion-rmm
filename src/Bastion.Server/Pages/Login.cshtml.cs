using System.Security.Claims;
using Bastion.Server.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages;

/// <summary>
/// Vorläufige Anmeldung mit einem einzelnen Admin-Konto aus der Konfiguration.
/// Benutzerverwaltung mit gehashten Passwörtern und 2FA folgt später.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginModel(IOptions<BastionOptions> options, ILogger<LoginModel> logger) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    public string? Error { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        var admin = options.Value.Admin;
        var valid = !string.IsNullOrEmpty(admin.Password)
                    & SecretHasher.FixedTimeEquals(Username, admin.Username)
                    & SecretHasher.FixedTimeEquals(Password, admin.Password);
        if (!valid)
        {
            logger.LogWarning("Fehlgeschlagene Anmeldung für {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
            Error = "Benutzername oder Passwort falsch.";
            Password = "";
            return Page();
        }

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, admin.Username)], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }
}
