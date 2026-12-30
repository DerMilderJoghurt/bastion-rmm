using Bastion.Server.Data;
using Bastion.Server.Users;

namespace Bastion.Server.Credentials;

/// <summary>Bestätigung vor dem Verbinden: der Code aus der Authenticator-App, sonst das Kennwort des Benutzers.</summary>
public static class CredentialConfirm
{
    /// <summary>„code“ oder „password“, je nachdem, was das Konto hat.</summary>
    public static string WayOf(UserEntity me) => me.TotpEnabled ? "code" : "password";

    /// <returns>Warum nicht, null = bestätigt.</returns>
    public static async Task<string?> CheckAsync(UserService users, BastionDbContext db, UserEntity me, string? given, HttpContext http, DateTimeOffset now, CancellationToken ct)
    {
        if (me.LockedUntilUtc > now) return UserService.LockedText(me);
        var wrong = me.TotpEnabled ? users.CheckTotp(me, given?.Trim()) ? null : "Der Code stimmt nicht." : users.Confirm(me, given, http);
        if (wrong is not null)
        {
            // Ohne eigenes Kennwort gibt es nichts zu raten, und ein leeres Feld ist kein Versuch.
            if (!string.IsNullOrWhiteSpace(given) && (me.TotpEnabled || me.PasswordHash.Length > 0)) await users.RegisterFailureAsync(me, ct);
            return wrong;
        }
        me.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        return null;
    }
}
