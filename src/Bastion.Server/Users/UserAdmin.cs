using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>
/// Änderungen an Benutzern, gemeinsam für die Benutzerliste und die Seite eines Benutzers (ab 0.46.0).
/// Jede Methode protokolliert selbst und liefert eine Fehlermeldung oder null.
/// </summary>
public sealed class UserAdmin(BastionDbContext db, UserService users, UserAccess access, AuditLog audit)
{
    public const string LastAdmin = "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.";

    public async Task<bool> CanManageAsync(CancellationToken ct) => (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage);

    private bool IsSelf(UserEntity user) => user.Id == access.UserId;

    public async Task<string?> SetRoleAsync(UserEntity user, Guid? roleId, CancellationToken ct)
    {
        if (IsSelf(user)) return "Deine eigene Rolle kann nur ein anderer Benutzer ändern.";
        var names = await db.Roles.AsNoTracking().Where(r => r.Id == roleId || r.Id == user.RoleId).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        if (roleId is { } wanted && !names.ContainsKey(wanted)) return "Diese Rolle gibt es nicht mehr.";
        if (user.RoleId == roleId) return null;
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
