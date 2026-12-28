using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Users;

/// <summary>
/// Änderungen an Benutzern, gemeinsam für die Benutzerliste und die Seite eines Benutzers (ab 0.46.0).
/// Jede Methode protokolliert selbst und liefert eine Fehlermeldung oder null.
/// </summary>
public sealed class UserAdmin(BastionDbContext db, UserService users, UserAccess access, AuditLog audit, TwoFactorSettings twoFactor, LoginSessions sessions, IOptions<BastionOptions> options)
{
    public const string LastAdmin = "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.";

    /// <param name="right">Eines der Rechte unter „Benutzer“, zum Beispiel <see cref="Permissions.UsersManageEdit"/>.</param>
    public async Task<bool> MayAsync(string right, CancellationToken ct) => (await access.GetAsync(ct)).HasGlobal(right);

    /// <summary>
    /// Warum sich dieses Konto nicht ändern lässt, null = es geht (ab 0.107.0). Wer keine Rollen verwalten darf, ändert nur Konten, die höchstens so viel dürfen wie er selbst.
    /// Sonst wäre ein neues Passwort für einen Administrator ein Weg zum Vollzugriff.
    /// </summary>
    public async Task<string?> StrongerAsync(UserEntity user, CancellationToken ct)
    {
        var mine = await access.GetAsync(ct);
        return IsSelf(user) || mine.HasGlobal(Permissions.UsersManageRoles) || mine.Covers(new(await UserAccess.LoadGrantsAsync(db, user.Id, ct))) ? null
            : $"{user.Label} darf mehr als du. Dieses Konto kann nur ändern, wer Rollen und Rechte ändern darf.";
    }

    /// <summary>Warum sich diese Rolle nicht vergeben lässt, null = es geht (ab 0.107.0).</summary>
    public async Task<string?> TooStrongAsync(Guid? role, CancellationToken ct)
    {
        var mine = await access.GetAsync(ct);
        return role is not { } id || mine.HasGlobal(Permissions.UsersManageRoles) || mine.Covers(await UserAccess.RoleAsync(db, id, ct)) ? null
            : "Diese Rolle darf mehr als du. Vergeben kann sie nur, wer Rollen und Rechte ändern darf.";
    }

    private bool IsSelf(UserEntity user) => user.Id == access.UserId;

    /// <summary>Regeln für einen neuen Benutzernamen.</summary>
    public async Task<string?> CheckNameAsync(string name, Guid? own, CancellationToken ct)
        => !UserService.IsValidUsername(name) ? "Benutzername: 2 bis 64 Zeichen, Buchstaben, Ziffern und . - _ @"
            : await db.Users.AnyAsync(u => u.NormalizedUsername == UserService.Normalize(name) && u.Id != own, ct) ? "Diesen Benutzernamen gibt es schon." : null;

    /// <summary>
    /// Ändert den Anmeldenamen (ab 0.76.1). Alles andere hängt an der Id und bleibt: Passwort, zweiter Faktor, Rolle, Einstellungen, laufende Anmeldungen.
    /// Verlauf und Activity Feed nennen weiter den Namen, der damals galt.
    /// </summary>
    public async Task<string?> RenameAsync(UserEntity user, string? name, CancellationToken ct)
    {
        name = (name ?? "").Trim();
        if (name == user.Username) return null;
        if (await CheckNameAsync(name, user.Id, ct) is { } error) return error;
        var old = user.Username;
        await UserBootstrap.RememberAdminAsync(db, options.Value.Admin.Username, user, ct);
        (user.Username, user.NormalizedUsername) = (name, UserService.Normalize(name));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { db.ChangeTracker.Clear(); return "Diesen Benutzernamen gibt es schon."; } // gleichzeitig vergeben
        sessions.Rename(user.Id, name);
        await audit.WriteAsync("user.rename", user, $"{old} → {name}", ct);
        return null;
    }

    public async Task<string?> SetPasswordAsync(UserEntity user, string? password, bool mustChange, HttpContext http, CancellationToken ct)
    {
        if (PasswordPolicy.Check(password, user.Username) is { } error) return error;
        users.SetPassword(user, password!);
        user.MustChangePassword = mustChange;
        user.LockedUntilUtc = null;
        user.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.password", user, mustChange ? "muss es bei der Anmeldung ändern" : "", ct);
        if (IsSelf(user)) await users.SignInAsync(http, user, ct);
        return null;
    }

    /// <param name="rule">Eine der Regeln aus <see cref="TwoFactorSettings"/>.</param>
    public async Task<string?> SetTwoFactorRuleAsync(UserEntity user, string? rule, CancellationToken ct)
    {
        var old = TwoFactorSettings.RuleOf(user);
        if (rule == old) return null;
        if (!TwoFactorSettings.Set(user, rule)) return "Diese Regel gibt es nicht.";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.2fa.rule", user, $"{TwoFactorSettings.Title(old)} → {TwoFactorSettings.Title(rule!)}" + (twoFactor.Required ? "" : " (die globale Pflicht ist aus)"), ct);
        return null;
    }

    public async Task<string?> SetRoleAsync(UserEntity user, Guid? roleId, CancellationToken ct)
    {
        if (IsSelf(user)) return "Deine eigene Rolle kann nur ein anderer Benutzer ändern.";
        var names = await db.Roles.AsNoTracking().Where(r => r.Id == roleId || r.Id == user.RoleId).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        if (roleId is { } wanted && !names.ContainsKey(wanted)) return "Diese Rolle gibt es nicht mehr.";
        if (user.RoleId == roleId) return null;
        if (await TooStrongAsync(roleId, ct) is { } much) return much;
        string Name(Guid? id) => id is { } r ? names.GetValueOrDefault(r, "?") : "keine Rolle";
        var details = $"{Name(user.RoleId)} → {Name(roleId)}";
        user.RoleId = roleId;
        if (!await users.SaveKeepingAdminAsync(ct)) return LastAdmin;
        await audit.WriteAsync("user.role", user, details, ct);
        return null;
    }

    public async Task<string?> SetDisabledAsync(UserEntity user, bool disabled, CancellationToken ct)
    {
        if (disabled && IsSelf(user)) return "Du kannst dich nicht selbst deaktivieren.";
        if (user.Disabled == disabled) return null;
        user.Disabled = disabled;
        if (disabled) user.SecurityStamp = UserService.NewStamp(); // laufende Sitzungen beenden
        if (!await users.SaveKeepingAdminAsync(ct)) return LastAdmin;
        await audit.WriteAsync("user.update", user, disabled ? "deaktiviert" : "aktiviert", ct);
        return null;
    }

    public async Task UnlockAsync(UserEntity user, CancellationToken ct)
    {
        user.LockedUntilUtc = null;
        user.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.unlock", user, ct: ct);
    }

    public async Task ResetTwoFactorAsync(UserEntity user, HttpContext http, CancellationToken ct)
    {
        user.TotpEnabled = false;
        user.TotpSecretProtected = null;
        user.RecoveryCodeHashes = [];
        await db.Passkeys.Where(p => p.UserId == user.Id).ExecuteDeleteAsync(ct);
        user.SecurityStamp = UserService.NewStamp();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.2fa.reset", user, ct: ct);
        if (IsSelf(user)) await users.SignInAsync(http, user, ct);
    }

    public async Task<string?> DeleteAsync(UserEntity user, CancellationToken ct)
    {
        if (IsSelf(user)) return "Du kannst dich nicht selbst löschen.";
        db.Users.Remove(user);
        if (!await users.SaveKeepingAdminAsync(ct)) return LastAdmin;
        await audit.WriteAsync("user.delete", user, ct: ct);
        return null;
    }
}
