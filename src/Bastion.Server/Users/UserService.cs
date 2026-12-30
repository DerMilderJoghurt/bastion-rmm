using System.Security.Claims;
using System.Security.Cryptography;
using Bastion.Server.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>Anmeldung, Passwörter, Sperren und die Regeln, die verhindern, dass man sich aussperrt.</summary>
public sealed class UserService(LanguageStore languages, BastionDbContext db, IDataProtectionProvider dataProtection, LoginSessions sessions, TimeProvider time, Demo.DemoMode? demo = null, LoginRules? rules = null)
{
    /// <summary>Cookie-Schema zwischen Passwort und zweitem Faktor (5 Minuten gültig).</summary>
    public const string TwoFactorScheme = "Bastion.2fa";
    /// <summary>So lange ist der letzte Administrator höchstens gesperrt, sonst könnte niemand ihn wieder freigeben.</summary>
    internal static readonly TimeSpan LastAdminLock = TimeSpan.FromMinutes(15);
    /// <summary>„Bis ein Administrator freigibt“. Kein <see cref="DateTimeOffset.MaxValue"/>, daraus macht PostgreSQL „unendlich“.</summary>
    internal static readonly DateTimeOffset Forever = new(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static bool LockedForGood(DateTimeOffset? until) => until >= Forever;
    /// <summary>Für die Anmeldeseite, wenn das Konto gesperrt ist.</summary>
    public static string LockedText(UserEntity? user)
        => LockedForGood(user?.LockedUntilUtc) ? "Zu viele Fehlversuche. Das Konto ist gesperrt, bis ein Administrator es freigibt." : "Zu viele Fehlversuche. Das Konto ist für einige Zeit gesperrt.";

    private static readonly PasswordHasher<UserEntity> Hasher = new();
    private IDataProtector TotpProtector => dataProtection.CreateProtector("Bastion.Users.Totp");

    public static string Normalize(string username) => username.Trim().ToLowerInvariant();

    public static string NewStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static bool IsValidUsername(string username)
        => username.Length is >= 2 and <= 64 && username.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '@');

    public void SetPassword(UserEntity user, string password)
    {
        user.PasswordHash = Hasher.HashPassword(user, password);
        user.PasswordChangedUtc = time.GetUtcNow();
        user.SecurityStamp = NewStamp();
    }

    public enum LoginResult { Ok, Invalid, Locked, Disabled }

    /// <summary>Prüft Benutzername und Passwort und führt den Zähler für Fehlversuche.</summary>
    public async Task<(LoginResult Result, UserEntity? User)> CheckPasswordAsync(string username, string password, CancellationToken ct)
    {
        var normalized = Normalize(username);
        var user = await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.NormalizedUsername == normalized, ct);
        if (user is null)
        {
            // Gleiche Rechenzeit wie bei einem echten Benutzer, damit sich Benutzernamen nicht erraten lassen.
            Hasher.VerifyHashedPassword(Dummy, DummyHash, password);
            return (LoginResult.Invalid, null);
        }
        var now = time.GetUtcNow();
        if (user.LockedUntilUtc > now) return (LoginResult.Locked, user);

        if (user.PasswordHash.Length == 0)
        {
            // Nur über Single Sign-on. Gleiche Rechenzeit, und kein Zähler: So sperrt niemand ein Konto aus, das gar kein Kennwort hat.
            Hasher.VerifyHashedPassword(Dummy, DummyHash, password);
            return (LoginResult.Invalid, user);
        }
        var verified = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verified == PasswordVerificationResult.Failed)
        {
            await RegisterFailureAsync(user, ct);
            return (user.LockedUntilUtc > now ? LoginResult.Locked : LoginResult.Invalid, user);
        }
        if (user.Disabled) return (LoginResult.Disabled, user);
        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, password);
            await db.SaveChangesAsync(ct);
        }
        return (LoginResult.Ok, user);
    }

    public async Task RegisterFailureAsync(UserEntity user, CancellationToken ct)
    {
        // Das Konto der Demo teilen sich alle Besucher, einer soll die anderen nicht aussperren.
        if (demo?.Enabled == true) return;
        user.FailedLogins++;
        var rule = rules?.Current ?? new();
        if (rule.Attempts > 0 && user.FailedLogins >= rule.Attempts)
        {
            user.LockedUntilUtc = rule.Minutes > 0 ? time.GetUtcNow().AddMinutes(rule.Minutes) : await FullAdmins().AnyAsync(u => u.Id != user.Id && (u.LockedUntilUtc == null || u.LockedUntilUtc < Forever), ct) ? Forever : time.GetUtcNow() + LastAdminLock;
            user.FailedLogins = 0;
        }
        await db.SaveChangesAsync(ct);
    }

    public bool VerifyPassword(UserEntity user, string? password)
        => !string.IsNullOrEmpty(password) && Hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    /// <summary>
    /// Bestätigung vor etwas Heiklem. Wer über Single Sign-on angelegt ist, hat kein Kennwort: Dann zählt, dass die Anmeldung beim Anbieter gerade erst war.
    /// </summary>
    /// <returns>Warum nicht, null = bestätigt.</returns>
    public string? Confirm(UserEntity user, string? password, HttpContext http)
        => user.PasswordHash.Length > 0 ? VerifyPassword(user, password) ? null : "Das Passwort stimmt nicht."
            : SessionOf(http, sessions) is { External: not null } session && time.GetUtcNow() - session.CreatedUtc < FreshFor ? null
            : "Dein Konto hat kein Passwort. Melde dich ab, über Single Sign-on neu an und mach es dann innerhalb von 10 Minuten.";
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    public static bool HasTwoFactor(UserEntity user) => user.TotpEnabled || user.Passkeys.Count > 0;

    // ---------------------------------------------------------------- TOTP

    public string ProtectTotp(byte[] secret) => TotpProtector.Protect(Convert.ToBase64String(secret));

    public byte[]? UnprotectTotp(UserEntity user)
    {
        if (user.TotpSecretProtected is null) return null;
        try { return Convert.FromBase64String(TotpProtector.Unprotect(user.TotpSecretProtected)); }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Prüft einen Code und merkt sich den Schritt (Code nur einmal gültig). Speichert nicht.</summary>
    public bool CheckTotp(UserEntity user, string? code)
    {
        if (demo?.Enabled == true) return demo.AcceptsCode(code);
        var secret = UnprotectTotp(user);
        if (secret is null) return false;
        var step = Totp.Verify(secret, code, time.GetUtcNow(), user.TotpLastStep);
        if (step is null) return false;
        user.TotpLastStep = step.Value;
        return true;
    }

    // ---------------------------------------------------------------- Anmeldung

    /// <summary>
    /// Dieser Start von Bastion (ab 0.68.8). Steht in jedem Login-Cookie, deshalb muss sich nach einem Neustart oder Update des Containers jeder neu anmelden.
    /// Die Schlüssel der Data Protection bleiben davon unberührt, Agents melden sich mit ihrem eigenen Schlüssel an.
    /// </summary>
    internal static readonly string Run = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
    internal const string RunClaim = "bastion:run";

    public static ClaimsPrincipal Principal(UserEntity user, string scheme)
        => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(UserAccess.UserIdClaim, user.Id.ToString()),
            new Claim(UserAccess.StampClaim, user.SecurityStamp),
            new Claim("bastion:display", user.Label),
            new Claim(RunClaim, Run),
        ], scheme));

    /// <param name="external">Angemeldet über einen Anbieter; null = mit Kennwort oder Passkey, oder die Anmeldung läuft schon und bleibt, wie sie ist.</param>
    public async Task SignInAsync(HttpContext http, UserEntity user, CancellationToken ct, ExternalLogin? external = null)
    {
        user.FailedLogins = 0;
        user.LockedUntilUtc = null;
        user.LastLoginUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await http.SignOutAsync(TwoFactorScheme);
        var session = sessions.Start(SessionId(http.User), user, http.Connection.RemoteIpAddress?.ToString() ?? "", LoginSessions.BrowserName(http.Request.Headers.UserAgent.ToString()), external);
        var principal = Principal(user, CookieAuthenticationDefaults.AuthenticationScheme);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new(SessionClaim, session.Id.ToString()));
        // Nur bei „Unbegrenzt“ überlebt das Cookie das Schließen des Browsers.
        if (languages.Find(user.Language) is { } own) LanguageStore.Remember(http, own);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, new() { IsPersistent = sessions.RuleOf(session) is { Unlimited: true, Close: false } });
    }

    internal const string SessionClaim = "bastion:session";
    /// <summary>Warum die Anmeldung dieser Anfrage nicht mehr gilt.</summary>
    internal const string EndedReason = "bastion:ended";
    internal static Guid? SessionId(ClaimsPrincipal? user) => Guid.TryParse(user?.FindFirst(SessionClaim)?.Value, out var id) ? id : null;
    /// <summary>Die laufende Anmeldung hinter dieser Anfrage.</summary>
    public static LoginSession? SessionOf(HttpContext http, LoginSessions sessions) => http.User.Identity?.IsAuthenticated == true ? sessions.Find(SessionId(http.User)) : null;

    /// <summary>
    /// Wird bei jeder Anfrage mit Login-Cookie aufgerufen: Benutzer muss existieren, aktiv sein und der
    /// Cookie aus diesem Start von Bastion stammen und der Sicherheitsstempel passen (sonst sind Passwort, Sperre oder 2FA inzwischen geändert).
    /// </summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        if (context.Principal?.FindFirst(RunClaim)?.Value != Run)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(context.Scheme.Name);
            return;
        }
        if (context.Scheme.Name == CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var sessions = context.HttpContext.RequestServices.GetRequiredService<LoginSessions>();
            var session = sessions.Find(SessionId(context.Principal));
            if (session is null || session.Ended is not null)
            {
                context.HttpContext.Items[EndedReason] = session?.Ended;
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(context.Scheme.Name);
                return;
            }
            if (!context.HttpContext.Request.Path.StartsWithSegments("/api/session")) sessions.Seen(session);
        }
        var id = UserAccess.GetUserId(context.Principal);
        var stamp = context.Principal?.FindFirst(UserAccess.StampClaim)?.Value;
        var db = context.HttpContext.RequestServices.GetRequiredService<BastionDbContext>();
        var user = id is null ? null : await db.Users.AsNoTracking()
            .Where(u => u.Id == id)
            .Select(u => new { u.Username, u.SecurityStamp, u.Disabled, u.MustChangePassword, u.RequireTwoFactor, u.TwoFactorExempt, u.TotpEnabled, Passkeys = u.Passkeys.Count })
            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);
        if (user is null || user.Disabled || user.SecurityStamp != stamp)
        {
            context.HttpContext.Items[EndedReason] = SignOutReasons.Changed;
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        if (context.Scheme.Name != CookieAuthenticationDefaults.AuthenticationScheme) return;
        // Nach dem Umbenennen gilt der neue Name sofort, ohne neue Anmeldung.
        if (context.Principal!.Identity is ClaimsIdentity identity && identity.FindFirst(ClaimTypes.Name) is { } name && name.Value != user.Username)
        {
            identity.RemoveClaim(name);
            identity.AddClaim(new(ClaimTypes.Name, user.Username));
            // Ohne eigenen Anzeigenamen steht der Benutzername auch oben rechts.
            if (identity.FindFirst("bastion:display") is { } label && label.Value == name.Value)
            {
                identity.RemoveClaim(label);
                identity.AddClaim(new("bastion:display", user.Username));
            }
            context.ShouldRenew = true;
        }
        if (user.MustChangePassword)
            context.HttpContext.Items[PendingAction] = "password";
        else if (!user.TotpEnabled && user.Passkeys == 0 && context.HttpContext.RequestServices.GetRequiredService<LoginSessions>().Find(SessionId(context.Principal))?.External is not { TrustTwoFactor: true } && context.HttpContext.RequestServices.GetRequiredService<TwoFactorSettings>().Applies(user.RequireTwoFactor, user.TwoFactorExempt))
            context.HttpContext.Items[PendingAction] = "2fa";
    }

    /// <summary>Offene Pflichtaufgabe des Benutzers („password“ oder „2fa“), sonst nichts.</summary>
    public const string PendingAction = "bastion:pending";

    // ---------------------------------------------------------------- Schutz vor Aussperren

    /// <summary>Anzahl aktiver Benutzer mit Vollzugriff (direkt oder über die Rolle).</summary>
    public Task<int> CountFullAdminsAsync(CancellationToken ct) => FullAdmins().CountAsync(ct);

    private IQueryable<UserEntity> FullAdmins()
    {
        var fullRoles = db.PermissionGrants.Where(g => g.Permission == Permissions.FullAccess && g.CustomerId == null && g.RoleId != null).Select(g => g.RoleId!.Value);
        var fullUsers = db.PermissionGrants.Where(g => g.Permission == Permissions.FullAccess && g.CustomerId == null && g.UserId != null).Select(g => g.UserId!.Value);
        return db.Users.Where(u => !u.Disabled
            && (fullUsers.Contains(u.Id) || (u.RoleId != null && fullRoles.Contains(u.RoleId.Value))));
    }

    /// <summary>
    /// Führt eine Änderung in einer Transaktion aus und rollt sie zurück, wenn danach niemand mehr Vollzugriff hat.
    /// </summary>
    public async Task<bool> SaveKeepingAdminAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        if (await CountFullAdminsAsync(ct) == 0)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return false;
        }
        await tx.CommitAsync(ct);
        return true;
    }

    private static readonly UserEntity Dummy = new();
    private static readonly string DummyHash = Hasher.HashPassword(Dummy, "dummy-password-for-timing");
}
