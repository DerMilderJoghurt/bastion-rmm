using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>Zweiter Schritt der Anmeldung: Code aus der Authenticator-App, Passkey oder Wiederherstellungscode.</summary>
[AllowAnonymous]
[EnableRateLimiting(RateLimits.Login)]
public sealed class LoginTwoFactorModel(BastionDbContext db, UserService users, WebAuthn webAuthn, LoginLog log, Demo.DemoMode demo, SignIn.ExternalSignIn external, SignIn.SignInWays ways) : PageModel
{
    public bool HasTotp { get; private set; }
    public bool HasPasskey { get; private set; }
    public bool HasRecovery { get; private set; }
    public string? Error { get; private set; }
    public string ReturnUrl { get; private set; } = "/";

    public async Task<IActionResult> OnGetAsync(string? returnUrl, CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(LoginModel.Target(Url, returnUrl));
        var user = await PendingUserAsync(ct);
        if (user is null) return RedirectToPage("/Login", new { returnUrl });
        Fill(user, returnUrl);
        return Page();
    }

    public async Task<IActionResult> OnPostCodeAsync(string? code, string? recovery, string? returnUrl, CancellationToken ct)
    {
        var user = await PendingUserAsync(ct);
        if (user is null) return RedirectToPage("/Login");
        if (user.LockedUntilUtc > DateTimeOffset.UtcNow)
        {
            Fill(user, returnUrl);
            Error = UserService.LockedText(user);
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(recovery))
        {
            var remaining = RecoveryCodes.Redeem(user.RecoveryCodeHashes, recovery);
            if (remaining is not null)
            {
                user.RecoveryCodeHashes = remaining;
                return await CompleteAsync(user, returnUrl, $"Wiederherstellungscode ({remaining.Length} übrig)", "login.recovery", ct);
            }
        }
        else if (user.TotpEnabled && users.CheckTotp(user, code))
        {
            return await CompleteAsync(user, returnUrl, "Authenticator-App", "login", ct);
        }

        await users.RegisterFailureAsync(user, ct);
        await log.WriteAsync(user.Id, user.Username, "login.2fa.failed", user, string.IsNullOrWhiteSpace(recovery) ? "Code" : "Wiederherstellungscode", error: "Zweiter Faktor falsch");
        Fill(user, returnUrl);
        Error = "Der Code stimmt nicht.";
        return Page();
    }

    /// <summary>Optionen für navigator.credentials.get.</summary>
    public async Task<IActionResult> OnPostPasskeyOptionsAsync(CancellationToken ct)
    {
        var user = await PendingUserAsync(ct);
        if (user is null || user.Passkeys.Count == 0) return Unauthorized();
        var (requestId, options) = webAuthn.BeginAssertion(user.Id, user.Passkeys.Select(p => p.CredentialId), webAuthn.RpIdOf(Request));
        return new JsonResult(new { requestId, options });
    }

    public sealed record AssertionInput(string RequestId, string Id, string ClientDataJson, string AuthenticatorData, string Signature, string? ReturnUrl);

    public async Task<IActionResult> OnPostPasskeyAsync([FromBody] AssertionInput input, CancellationToken ct)
    {
        var user = await PendingUserAsync(ct);
        if (user is null) return Unauthorized();
        if (user.LockedUntilUtc > DateTimeOffset.UtcNow) return new JsonResult(new { ok = false, error = UserService.LockedText(user) });

        byte[] credentialId;
        try { credentialId = WebAuthn.FromB64(input.Id); } catch (FormatException) { return BadRequest(); }
        var passkey = user.Passkeys.FirstOrDefault(p => p.CredentialId.AsSpan().SequenceEqual(credentialId));
        var count = passkey is null ? null : webAuthn.FinishAssertion(input.RequestId, user.Id, passkey.PublicKey, passkey.SignCount,
            input.ClientDataJson, input.AuthenticatorData, input.Signature, WebAuthn.OriginCheck(Request));
        if (passkey is null || count is null)
        {
            await users.RegisterFailureAsync(user, ct);
            await log.WriteAsync(user.Id, user.Username, "login.2fa.failed", user, "Passkey", error: "Zweiter Faktor falsch");
            return new JsonResult(new { ok = false, error = "Der Passkey wurde nicht akzeptiert." });
        }
        passkey.SignCount = count.Value;
        passkey.LastUsedUtc = DateTimeOffset.UtcNow;
        await CompleteAsync(user, input.ReturnUrl, $"Passkey „{passkey.Name}“", "login", ct);
        return new JsonResult(new { ok = true, redirect = LoginModel.Target(Url, input.ReturnUrl) });
    }

    private async Task<IActionResult> CompleteAsync(UserEntity user, string? returnUrl, string method, string action, CancellationToken ct)
    {
        if (_provider is { } provider) await external.CompleteAsync(HttpContext, user, provider, ct);
        else await users.SignInAsync(HttpContext, user, ct);
        await log.WriteAsync(user.Id, user.Username, action, user, method);
        return LocalRedirect(LoginModel.Target(Url, returnUrl));
    }

    /// <summary>Der erste Schritt lief über diesen Anbieter.</summary>
    private Guid? _provider;

    private void Fill(UserEntity user, string? returnUrl)
    {
        HasTotp = user.TotpEnabled;
        HasPasskey = user.Passkeys.Count > 0 || demo.Enabled;
        HasRecovery = user.RecoveryCodeHashes.Length > 0;
        ReturnUrl = LoginModel.Target(Url, returnUrl);
    }

    /// <summary>Benutzer aus dem Zwischen-Cookie (Passwort war richtig).</summary>
    private async Task<UserEntity?> PendingUserAsync(CancellationToken ct)
    {
        var result = await HttpContext.AuthenticateAsync(UserService.TwoFactorScheme);
        var id = UserAccess.GetUserId(result.Principal);
        if (!result.Succeeded || id is null) return null;
        var user = await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == id, ct);
        _provider = Guid.TryParse(result.Principal?.FindFirst(Bastion.Server.SignIn.ExternalSignIn.ProviderClaim)?.Value, out var provider) ? provider : null;
        // Seit dem ersten Schritt kann jemand den Anbieter abgeschaltet oder die Anmeldung mit Kennwort gesperrt haben.
        if (user is not null && (_provider is { } p ? !await db.LoginProviders.AnyAsync(x => x.Id == p && x.Enabled, ct) : !ways.Local(user) && !demo.Enabled)) return null;
        return user is null || user.Disabled || !UserService.HasTwoFactor(user) ? null : user;
    }
}
