using System.Security.Cryptography;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Users;

/// <summary>Ersteinrichtung: Code für /setup, solange es noch keinen Benutzer gibt.</summary>
public sealed class SetupState
{
    public string? Code { get; set; }
}

/// <summary>
/// Beim Start: Gibt es noch keine Benutzer, wird der Admin aus der Konfiguration (Bastion__Admin__*)
/// übernommen, mit Standardrollen. Ohne Passwort in der Konfiguration gibt es eine Ersteinrichtung mit
/// Code aus dem Log. <c>Bastion__Admin__Recover=true</c> setzt den Admin zurück, falls man sich ausgesperrt hat.
/// </summary>
public static class UserBootstrap
{
    public const string AdminRole = "Administrator";

    public static async Task RunAsync(IServiceProvider services, ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserService>();
        var admin = scope.ServiceProvider.GetRequiredService<IOptions<BastionOptions>>().Value.Admin;
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();

        if (!await db.Users.AnyAsync())
        {
            if (string.IsNullOrEmpty(admin.Password))
            {
                var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
                services.GetRequiredService<SetupState>().Code = code;
                logger.LogWarning("Noch kein Benutzer angelegt. Ersteinrichtung unter /setup mit dem Code {Code}", code);
                return;
            }
            var user = await CreateFirstAdminAsync(db, users, time, admin.Username, admin.Password, "");
            AddAudit(db, time, user, "bootstrap", "Admin aus Bastion__Admin__* übernommen, Standardrollen angelegt");
            await db.SaveChangesAsync();
            logger.LogInformation("Benutzer {User} aus der Konfiguration als Administrator übernommen. Weitere Benutzer unter /settings/users.", user.Username);
            return;
        }

        if (admin.Recover)
        {
            if (string.IsNullOrEmpty(admin.Password))
            {
                logger.LogError("Bastion__Admin__Recover ist gesetzt, aber kein Bastion__Admin__Password. Nichts geändert.");
                return;
            }
            var user = await FindAdminAsync(db, admin.Username);
            if (user is null)
            {
                user = NewUser(admin.Username, "", time);
                db.Users.Add(user);
            }
            users.SetPassword(user, admin.Password);
            user.Disabled = false;
            user.LockedUntilUtc = null;
            user.FailedLogins = 0;
            user.MustChangePassword = false;
            user.TotpEnabled = false;
            user.TotpSecretProtected = null;
            user.RecoveryCodeHashes = [];
            db.Passkeys.RemoveRange(user.Passkeys);
            user.Role = await EnsureAdminRoleAsync(db, time);
            AddAudit(db, time, user, "recover", "Passwort gesetzt, 2FA entfernt, Vollzugriff vergeben");
            await db.SaveChangesAsync();
            logger.LogWarning("Benutzer {User} wiederhergestellt: Passwort aus der Konfiguration, 2FA entfernt, Vollzugriff. " +
                              "Bastion__Admin__Recover jetzt wieder entfernen!", user.Username);
        }
    }

    private const string AdminKey = "admin.account";

    /// <summary>
    /// Vor dem Umbenennen (ab 0.76.1): merkt sich, welches Konto zum Namen aus der Konfiguration gehört. Sonst legte <c>Recover</c> ein zweites
    /// Administratorkonto an oder gäbe einem anderen Benutzer Vollzugriff, der den alten Namen inzwischen bekommen hat. Speichert nicht.
    /// </summary>
    public static async Task RememberAdminAsync(BastionDbContext db, string configured, UserEntity user, CancellationToken ct)
    {
        if (user.NormalizedUsername != UserService.Normalize(configured) || await RememberedAsync(db, configured, ct) is not null) return;
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == AdminKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = AdminKey });
        row.Value = $"{user.Id} {user.NormalizedUsername}";
    }

    private static async Task<UserEntity?> RememberedAsync(BastionDbContext db, string configured, CancellationToken ct = default)
    {
        var parts = (await db.Settings.AsNoTracking().Where(s => s.Key == AdminKey).Select(s => s.Value).FirstOrDefaultAsync(ct))?.Split(' ', 2);
        return parts is [var id, var name] && name == UserService.Normalize(configured) && Guid.TryParse(id, out var user)
            ? await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == user, ct) : null;
    }

    /// <summary>Das Konto zum Namen aus der Konfiguration, auch wenn es inzwischen anders heißt.</summary>
    internal static async Task<UserEntity?> FindAdminAsync(BastionDbContext db, string configured)
    {
        var normalized = UserService.Normalize(configured);
        return await RememberedAsync(db, configured) ?? await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.NormalizedUsername == normalized);
    }

    public static async Task<UserEntity> CreateFirstAdminAsync(BastionDbContext db, UserService users, TimeProvider time,
        string username, string password, string displayName)
    {
        var user = NewUser(username, displayName, time);
        users.SetPassword(user, password);
        db.Users.Add(user);

        var roles = SeedRoles(time);
        db.Roles.AddRange(roles.Select(r => r.Role));
        foreach (var (role, perms) in roles)
            foreach (var p in perms)
                db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = p });
        user.RoleId = roles[0].Role.Id;
        await db.SaveChangesAsync();
        return user;
    }

    public static UserEntity NewUser(string username, string displayName, TimeProvider time) => new()
    {
        Id = Guid.CreateVersion7(),
        Username = username.Trim(),
        NormalizedUsername = UserService.Normalize(username),
        DisplayName = displayName.Trim(),
        SecurityStamp = UserService.NewStamp(),
        CreatedUtc = time.GetUtcNow(),
    };

    /// <summary>Die Rolle mit Vollzugriff; legt sie an, falls sie in der Datenbank fehlt.</summary>
    private static async Task<RoleEntity> EnsureAdminRoleAsync(BastionDbContext db, TimeProvider time)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.IsSystem);
        if (role is null)
        {
            var name = await db.Roles.AnyAsync(r => r.Name == AdminRole) ? $"{AdminRole} (System)" : AdminRole;
            role = NewRole(name, AdminDescription, time);
            role.IsSystem = true;
            db.Roles.Add(role);
        }
        if (!await db.PermissionGrants.AnyAsync(g => g.RoleId == role.Id && g.Permission == Permissions.FullAccess && g.CustomerId == null))
            db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = Permissions.FullAccess });
        return role;
    }

    private const string AdminDescription = "Voller Zugriff, nicht änderbar.";

    private static RoleEntity NewRole(string name, string description, TimeProvider time)
        => new() { Id = Guid.CreateVersion7(), Name = name, Description = description, CreatedUtc = time.GetUtcNow() };

    /// <summary>Sinnvolle Startrollen. Bis auf den Administrator lassen sie sich frei ändern oder löschen.</summary>
    private static List<(RoleEntity Role, string[] Permissions)> SeedRoles(TimeProvider time)
    {
        var admin = NewRole(AdminRole, AdminDescription, time);
        admin.IsSystem = true;
        return
        [
            (admin, [Permissions.FullAccess]),
            (NewRole("Techniker", "Geräte betreuen, Fernwartung, Agents installieren.", time),
                Rights("devices.edit", "remote.control", "customers.view", "tokens.view", "devices.inventory", "devices.power", "devices.message", "agents.log", "events.view")),
            (NewRole("Nur lesen", "Geräte, Kunden und Standorte ansehen.", time), Rights("devices.view", "customers.view")),
        ];
    }

    /// <summary>Die Startrollen stehen hier in den Namen von früher, je einer für eine ganze Gruppe von Rechten.</summary>
    private static string[] Rights(params string[] groups) => [.. groups.SelectMany(Permissions.Expand).Distinct()];

    private static void AddAudit(BastionDbContext db, TimeProvider time, UserEntity user, string action, string details)
        => db.AuditLog.Add(new AuditEntity { TimeUtc = time.GetUtcNow(), UserId = user.Id, UserName = user.Username, Action = action, Target = user.Username, TargetType = "user", TargetId = user.Id, Details = details, Ip = "Server" });
}
