using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Users;

/// <summary>Benutzerliste (ab 0.46.0 volle Breite, Rolle direkt in der Zeile). Filtern und Sortieren im Browser (js/users.js).</summary>
[RequirePermission(Permissions.UsersView, global: true)]
public sealed class IndexModel(BastionDbContext db, UserService users, UserAdmin admin, UserAccess access, AuditLog audit, TwoFactorSettings twoFactor, TimeProvider time) : PageModel
{
    /// <param name="Status">"active", "locked" oder "disabled".</param>
    /// <param name="TwoFactorRule">global, required oder exempt</param>
    /// <param name="TwoFactorDue">2FA ist Pflicht, aber noch nicht eingerichtet.</param>
    /// <param name="Extra">Zahl der zusätzlichen Rechte direkt am Benutzer.</param>
    public sealed record Row(Guid Id, string Name, string Username, string Email, Guid? RoleId, string? Role, string Status,
        bool TwoFactor, string TwoFactorRule, bool TwoFactorDue, bool Self, int Extra, DateTimeOffset? LastLogin, DateTimeOffset Created);

    public sealed record RoleOption(Guid Id, string Name);

    public IReadOnlyList<Row> Users { get; private set; } = [];
    public IReadOnlyList<RoleOption> Roles { get; private set; } = [];
    public IReadOnlyList<Recent.DeviceViews.View> Views { get; private set; } = [];
    public bool CanManage { get; private set; }
    /// <summary>Gilt die 2FA-Pflicht gerade für alle?</summary>
    public bool TwoFactorForAll => twoFactor.Required;
    /// <summary>Vorauswahl beim Anlegen, siehe „2FA ist Pflicht für neue Benutzer“.</summary>
    public string NewTwoFactorRule => twoFactor.NewRule;

    public async Task OnGetAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        if (access.UserId is { } me)
            Views = Recent.DeviceViews.Parse(await db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.UserViewsJson).FirstOrDefaultAsync(ct));
    }

    public async Task<IActionResult> OnGetRowsAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        return new JsonResult(Users, Texts.Web);
    }

    public async Task<IActionResult> OnPostCreateAsync(string? username, string? displayName, string? email, string? password,
        bool mustChange, string? twoFactorRule, Guid? roleId, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageEdit, ct)) return Forbid();
        username = (username ?? "").Trim();
        var role = roleId is { } wanted ? await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == wanted, ct) : null;
        var error = await admin.CheckNameAsync(username, null, ct)
            ?? (roleId is not null && role is null ? "Diese Rolle gibt es nicht mehr." : PasswordPolicy.Check(password, username) ?? await admin.TooStrongAsync(role?.Id, ct));
        if (error is not null) return Result(error, "");

        var user = UserBootstrap.NewUser(username, Validation.Clean(displayName, 200), time);
        user.Email = Validation.Clean(email, 254);
        user.MustChangePassword = mustChange;
        TwoFactorSettings.Set(user, twoFactorRule ?? twoFactor.NewRule);
        user.RoleId = role?.Id;
        users.SetPassword(user, password!);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.create", user, role is null ? "ohne Rolle" : $"Rolle: {role.Name}", ct);
        return Result(null, $"Benutzer {user.Username} angelegt.");
    }

    public async Task<IActionResult> OnPostRoleAsync(Guid user, Guid? role, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageEdit, ct)) return Forbid();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } target) return Result(Gone, "");
        if (await admin.StrongerAsync(target, ct) is { } stronger) return Result(stronger, "");
        return Result(await admin.SetRoleAsync(target, role, ct), $"Rolle von {target.Label} geändert.");
    }

    /// <summary>Aktionen aus dem „…“-Menü einer Zeile.</summary>
    public async Task<IActionResult> OnPostActionAsync(Guid user, string? op, CancellationToken ct)
    {
        var right = op switch { "delete" => Permissions.UsersManageDelete, "2fa" => Permissions.UsersManageReset, _ => Permissions.UsersManageLock };
        if (!await admin.MayAsync(right, ct)) return Forbid();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } target) return Result(Gone, "");
        if (await admin.StrongerAsync(target, ct) is { } stronger) return Result(stronger, "");
        switch (op)
        {
            case "disable": return Result(await admin.SetDisabledAsync(target, true, ct), $"{target.Label} ist deaktiviert und abgemeldet.");
            case "enable": return Result(await admin.SetDisabledAsync(target, false, ct), $"{target.Label} kann sich wieder anmelden.");
            case "delete": return Result(await admin.DeleteAsync(target, ct), $"{target.Label} gelöscht.");
            case "unlock":
                await admin.UnlockAsync(target, ct);
                return Result(null, "Sperre aufgehoben.");
            case "2fa":
                await admin.ResetTwoFactorAsync(target, HttpContext, ct);
                return Result(null, $"2FA von {target.Label} zurückgesetzt.");
            default: return BadRequest();
        }
    }

    /// <summary>Neuer Anmeldename (ab 0.76.1).</summary>
    public async Task<IActionResult> OnPostRenameAsync(Guid user, string? name, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageEdit, ct)) return Forbid();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } target) return Result(Gone, "");
        if (await admin.StrongerAsync(target, ct) is { } stronger) return Result(stronger, "");
        return Result(await admin.RenameAsync(target, name, ct), $"Der Benutzername ist jetzt {target.Username}.");
    }

    public async Task<IActionResult> OnPostPasswordAsync(Guid user, string? password, bool mustChange, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageReset, ct)) return Forbid();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } target) return Result(Gone, "");
        if (await admin.StrongerAsync(target, ct) is { } stronger) return Result(stronger, "");
        return Result(await admin.SetPasswordAsync(target, password, mustChange, HttpContext, ct), $"Neues Passwort für {target.Label} gesetzt. Laufende Sitzungen sind beendet.");
    }

    public async Task<IActionResult> OnPostTwoFactorAsync(Guid user, string? rule, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageEdit, ct)) return Forbid();
        if (await db.Users.FirstOrDefaultAsync(u => u.Id == user, ct) is not { } target) return Result(Gone, "");
        if (await admin.StrongerAsync(target, ct) is { } stronger) return Result(stronger, "");
        return Result(await admin.SetTwoFactorRuleAsync(target, rule, ct), $"2FA-Pflicht für {target.Label} geändert.");
    }

    private const string Gone = "Diesen Benutzer gibt es nicht mehr.";

    private static JsonResult Result(string? error, string message) => new(new { ok = error is null, message = error ?? message });

    private async Task LoadAsync(CancellationToken ct)
    {
        CanManage = await admin.MayAsync(Permissions.Any.UsersManage, ct);
        Roles = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).Select(r => new RoleOption(r.Id, r.Name)).ToListAsync(ct);
        var names = Roles.ToDictionary(r => r.Id, r => r.Name);
        var now = time.GetUtcNow();
        var me = access.UserId;
        var rows = await db.Users.AsNoTracking().OrderBy(u => u.Username).Select(u => new
        {
            u.Id, u.Username, u.DisplayName, u.Email, u.RoleId, u.Disabled, u.LockedUntilUtc, u.LastLoginUtc, u.CreatedUtc, u.RequireTwoFactor, u.TwoFactorExempt,
            TwoFactor = u.TotpEnabled || u.Passkeys.Count > 0,
            Extra = db.PermissionGrants.Count(g => g.UserId == u.Id),
        }).ToListAsync(ct);
        Users = rows.Select(u => new Row(u.Id, u.DisplayName.Length > 0 ? u.DisplayName : u.Username, u.Username, u.Email, u.RoleId,
            u.RoleId is { } r ? names.GetValueOrDefault(r) : null, u.Disabled ? "disabled" : u.LockedUntilUtc > now ? "locked" : "active",
            u.TwoFactor, u.RequireTwoFactor ? TwoFactorSettings.Always : u.TwoFactorExempt ? TwoFactorSettings.Never : TwoFactorSettings.Global, !u.TwoFactor && twoFactor.Applies(u.RequireTwoFactor, u.TwoFactorExempt), u.Id == me, u.Extra, u.LastLoginUtc, u.CreatedUtc)).ToList();
    }
}
