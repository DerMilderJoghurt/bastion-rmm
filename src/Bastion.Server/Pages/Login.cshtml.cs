using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Anmeldung mit Benutzername und Passwort. Mit 2FA geht es danach auf /login/2fa weiter. Ein Passkey, der die Person selbst prüft, ersetzt beides (ab 0.68.8).</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginModel(UserService users, LoginLog log, BastionDbContext db, SetupState setup, WebAuthn webAuthn, Demo.DemoMode demo, SignIn.SignInWays ways, SignIn.ProviderStore providers, ILogger<LoginModel> logger) : PageModel
{
    public string ReturnUrl { get; private set; } = "/";
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    public string? Error { get; private set; }

    public SignIn.SignInWays Ways => ways;
    public IReadOnlyList<LoginProviderEntity> Providers => demo.Enabled ? [] : [.. providers.Active];

    /// <summary>In der öffentlichen Demo steht das Kennwort schon im Feld, sonst nie.</summary>
    public string? Prefill => demo.Enabled ? Demo.DemoMode.Password : null;

    /// <summary>Warum jemand hier gelandet ist, etwa nach dem automatischen Abmelden.</summary>
    public string? Why { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl, string? why, CancellationToken ct)
    {
        Why = SignOutReasons.Login(why);
        ReturnUrl = Local(returnUrl);
        // Etwa über „Zurück“ im Browser: Wer angemeldet ist, braucht diese Seite nicht.
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(ReturnUrl);
        if (setup.Code is not null && !await db.Users.AnyAsync(ct))
            return RedirectToPage("/Setup");
        if (demo.Enabled) Username = Demo.DemoMode.UserName;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl, CancellationToken ct)
    {
        ReturnUrl = Local(returnUrl);
        // Leere Felder kommen als null an, zum Beispiel von einem Programm ohne Browser.
        (Username, Password) = (Username ?? "", Password ?? "");
        var (result, user) = await users.CheckPasswordAsync(Username, Password, ct);
        Password = "";
        // Bei gesperrter Anmeldung klingt jede Absage gleich, sonst verriete sie, welches das Notfall-Konto ist.
        if (ways.Closed && (user is null || !ways.Local(user) || result != UserService.LoginResult.Ok))
        {
            logger.LogWarning("Fehlgeschlagene Anmeldung für {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
            await log.WriteAsync(user?.Id, Username, "login.failed", Username, error: user is not null && !ways.Local(user) ? "Anmeldung mit Kennwort ist gesperrt" : "Benutzername oder Passwort falsch");
            Error = Bastion.Server.SignIn.SignInWays.ClosedText;
            return Page();
        }
        switch (result)
        {
            case UserService.LoginResult.Locked:
                logger.LogWarning("Anmeldung für gesperrtes Konto {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
                await log.WriteAsync(user?.Id, Username, "login.locked", Username, error: "Zu viele Fehlversuche");
                Error = UserService.LockedText(user);
                return Page();
            case UserService.LoginResult.Invalid:
            case UserService.LoginResult.Disabled:
                logger.LogWarning("Fehlgeschlagene Anmeldung für {User} von {Ip}", Username, HttpContext.Connection.RemoteIpAddress);
                await log.WriteAsync(user?.Id, Username, "login.failed", Username, error: result == UserService.LoginResult.Disabled ? "Konto deaktiviert" : "Benutzername oder Passwort falsch");
                Error = "Benutzername oder Passwort falsch.";
                return Page();
        }

        var target = ReturnUrl;
        if (UserService.HasTwoFactor(user!))
        {
            await HttpContext.SignInAsync(UserService.TwoFactorScheme, UserService.Principal(user!, UserService.TwoFactorScheme));
            return RedirectToPage("/LoginTwoFactor", new { returnUrl = target });
        }
        await users.SignInAsync(HttpContext, user!, ct);
        await log.WriteAsync(user!.Id, user.Username, "login", user, "Passwort");
        return LocalRedirect(target);
    }

    private string Local(string? url) => Target(Url, url);

    /// <summary>Ziel nach der Anmeldung: nur Adressen dieses Servers und keine, die gleich wieder hierher führt.</summary>
    internal static string Target(IUrlHelper helper, string? url)
        => helper.IsLocalUrl(url) && !new[] { "/login", "/logout", "/setup" }.Any(p => new PathString(url!.Split('?', '#')[0].TrimStart('~')).StartsWithSegments(p)) ? url! : "/";

    /// <summary>Optionen für die Anmeldung nur mit Passkey, ohne Benutzername.</summary>
    public IActionResult OnPostPasskeyOptions()
        => webAuthn.BeginLogin(webAuthn.RpIdOf(Request)) is { } login ? new JsonResult(new { requestId = login.RequestId, options = login.Options }) : StatusCode(StatusCodes.Status503ServiceUnavailable);

    public sealed record PasskeyInput(string? RequestId, string? Id, string? UserHandle, string? ClientDataJson, string? AuthenticatorData, string? Signature, string? ReturnUrl);

    public async Task<IActionResult> OnPostPasskeyAsync([FromBody] PasskeyInput input, CancellationToken ct)
    {
        byte[] id, handle;
        try { (id, handle) = (WebAuthn.FromB64(input.Id), WebAuthn.FromB64(input.UserHandle)); } catch (FormatException) { return Denied(Unknown); }
        var passkey = await db.Passkeys.FirstOrDefaultAsync(p => p.CredentialId == id, ct);
        var user = passkey is null ? null : await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == passkey.UserId, ct);
        if (passkey is null || user is null || !handle.AsSpan().SequenceEqual(user.Id.ToByteArray()))
        {
            logger.LogWarning("Anmeldung mit unbekanntem Passkey von {Ip}", HttpContext.Connection.RemoteIpAddress);
            await log.WriteAsync(null, "", "login.failed", "", error: "Unbekannter Passkey");
            return Denied(Unknown);
        }
        if (user.LockedUntilUtc > DateTimeOffset.UtcNow)
        {
            await log.WriteAsync(user.Id, user.Username, "login.locked", user, "Passkey", error: "Zu viele Fehlversuche");
            return Denied(UserService.LockedText(user));
        }
        if (!ways.Local(user))
        {
            await log.WriteAsync(user.Id, user.Username, "login.failed", user, "Passkey", error: "Nur über Single Sign-on", counts: false);
            return Denied("Dieses Konto meldet sich über Single Sign-on an.");
        }
        var checkedKey = webAuthn.FinishLogin(input.RequestId, passkey.PublicKey, passkey.SignCount, input.ClientDataJson, input.AuthenticatorData, input.Signature, WebAuthn.OriginCheck(Request));
        if (checkedKey is not { } result || user.Disabled)
        {
            // Ein abgelaufener oder falscher Versuch zählt wie ein falsches Kennwort.
            if (!user.Disabled) await users.RegisterFailureAsync(user, ct);
            await log.WriteAsync(user.Id, user.Username, "login.failed", user, $"Passkey „{passkey.Name}“", error: user.Disabled ? "Konto deaktiviert" : "Passkey nicht akzeptiert");
            return Denied("Der Passkey wurde nicht akzeptiert. Bitte noch einmal versuchen.");
        }
        if (!result.Verified)
        {
            await log.WriteAsync(user.Id, user.Username, "login.failed", user, $"Passkey „{passkey.Name}“", error: "Passkey ohne PIN, Fingerabdruck oder Gesicht", counts: false);
            return Denied("Dieser Passkey fragt weder PIN noch Fingerabdruck oder Gesicht ab. Melde dich mit Benutzername und Passwort an, dort gilt er weiter als zweiter Faktor.");
        }
        passkey.SignCount = result.SignCount;
        passkey.LastUsedUtc = DateTimeOffset.UtcNow;
        await users.SignInAsync(HttpContext, user, ct);
        await log.WriteAsync(user.Id, user.Username, "login", user, $"Passkey „{passkey.Name}“ ohne Kennwort");
        return new JsonResult(new { ok = true, redirect = Local(input.ReturnUrl) });

        JsonResult Denied(string error) => new(new { ok = false, error });
    }

    private const string Unknown = "Dieser Passkey ist in Bastion nicht hinterlegt. Vielleicht wurde er im Konto entfernt.";
}
