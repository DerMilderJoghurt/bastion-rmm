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
/// übernommen, mit Standardgruppen. Ohne Passwort in der Konfiguration gibt es eine Ersteinrichtung mit
/// Code aus dem Log. <c>Bastion__Admin__Recover=true</c> setzt den Admin zurück, falls man sich ausgesperrt hat.
/// </summary>
public static class UserBootstrap
{
    public const string AdminGroup = "Administratoren";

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
            AddAudit(db, time, user, "bootstrap", "Admin aus Bastion__Admin__* übernommen, Standardgruppen angelegt");
            await db.SaveChangesAsync();
            logger.LogInformation("Benutzer {User} aus der Konfiguration als Administrator übernommen. Weitere Benutzer unter /users.", user.Username);
            return;
        }

        if (admin.Recover)
        {
            if (string.IsNullOrEmpty(admin.Password))
            {
                logger.LogError("Bastion__Admin__Recover ist gesetzt, aber kein Bastion__Admin__Password. Nichts geändert.");
                return;
            }
            var normalized = UserService.Normalize(admin.Username);
            var user = await db.Users.Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.NormalizedUsername == normalized);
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
            if (!await db.PermissionGrants.AnyAsync(g => g.UserId == user.Id && g.Permission == Permissions.FullAccess && g.CustomerId == null))
                db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), UserId = user.Id, Permission = Permissions.FullAccess });
            AddAudit(db, time, user, "recover", "Passwort gesetzt, 2FA entfernt, Vollzugriff vergeben");
            await db.SaveChangesAsync();
            logger.LogWarning("Benutzer {User} wiederhergestellt: Passwort aus der Konfiguration, 2FA entfernt, Vollzugriff. " +
                              "Bastion__Admin__Recover jetzt wieder entfernen!", user.Username);
        }
    }

    public static async Task<UserEntity> CreateFirstAdminAsync(BastionDbContext db, UserService users, TimeProvider time,
        string username, string password, string displayName)
    {
        var user = NewUser(username, displayName, time);
        users.SetPassword(user, password);
        db.Users.Add(user);

        var groups = SeedGroups(time);
        db.Groups.AddRange(groups.Select(g => g.Group));
        foreach (var (group, perms) in groups)
            foreach (var p in perms)
                db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), GroupId = group.Id, Permission = p });
        db.UserGroups.Add(new UserGroupEntity { UserId = user.Id, GroupId = groups[0].Group.Id });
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

    /// <summary>Sinnvolle Startgruppen. Lassen sich danach frei ändern oder löschen.</summary>
    private static List<(GroupEntity Group, string[] Permissions)> SeedGroups(TimeProvider time)
    {
        GroupEntity G(string name, string description) => new() { Id = Guid.CreateVersion7(), Name = name, Description = description, CreatedUtc = time.GetUtcNow() };
        return
        [
            (G(AdminGroup, "Vollzugriff auf alles, auch Benutzer und Rechte."), [Permissions.FullAccess]),
            (G("Techniker", "Geräte betreuen, Fernwartung, Agents installieren."),
                [Permissions.DevicesEdit, Permissions.RemoteControl, Permissions.CustomersView, Permissions.TokensView,
                 Permissions.DevicesInventory, Permissions.DevicesPower, Permissions.DevicesMessage, Permissions.AgentsLog, Permissions.EventsView]),
            (G("Nur lesen", "Geräte, Kunden und Standorte ansehen."), [Permissions.DevicesView, Permissions.CustomersView]),
        ];
    }

    private static void AddAudit(BastionDbContext db, TimeProvider time, UserEntity user, string action, string details)
        => db.AuditLog.Add(new AuditEntity { TimeUtc = time.GetUtcNow(), UserId = user.Id, UserName = user.Username, Action = action, Target = user.Username, Details = details, Ip = "Server" });
}
