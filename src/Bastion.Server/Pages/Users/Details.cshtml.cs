using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Users;

[RequirePermission(Permissions.UsersView, global: true)]
public sealed class DetailsModel(BastionDbContext db, UserService users, UserAccess access, AuditLog audit, TimeProvider time) : PageModel
{
    public UserEntity User2 { get; private set; } = new();
    public IReadOnlyList<GroupEntity> AllGroups { get; private set; } = [];
    public IReadOnlySet<Guid> MemberOf { get; private set; } = new HashSet<Guid>();
    public PermissionEditorView Editor { get; private set; } = new();
    public IReadOnlyList<(string Label, string Scope)> Effective { get; private set; } = [];
    public bool CanManage { get; private set; }
    public bool IsSelf { get; private set; }
    public bool Locked { get; private set; }

    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public bool Disabled { get; set; }
    [BindProperty] public bool RequireTwoFactor { get; set; }

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? scope, CancellationToken ct)
    {
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        DisplayName = User2.DisplayName;
        Email = User2.Email;
        Disabled = User2.Disabled;
        RequireTwoFactor = User2.RequireTwoFactor;
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        if (Disabled && user.Id == access.UserId) return await FailAsync(id, "Du kannst dich nicht selbst deaktivieren.", ct);

        var wasDisabled = user.Disabled;
        user.DisplayName = Validation.Clean(DisplayName, 200);
        user.Email = Validation.Clean(Email, 254);
        user.Disabled = Disabled;
        user.RequireTwoFactor = RequireTwoFactor;
        if (Disabled && !wasDisabled) user.SecurityStamp = UserService.NewStamp(); // laufende Sitzungen beenden
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct);
        await audit.WriteAsync("user.update", user.Username,
            $"Deaktiviert: {(Disabled ? "ja" : "nein")}, 2FA Pflicht: {(RequireTwoFactor ? "ja" : "nein")}", ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPasswordAsync(Guid id, string? password, bool mustChange, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        if (PasswordPolicy.Check(password, user.Username) is { } error) return await FailAsync(id, error, ct);
        users.SetPassword(user, password!);
        user.MustChangePassword = mustChange;
        user.LockedUntilUtc = null;
        user.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.password", user.Username, mustChange ? "muss es bei der Anmeldung ändern" : "", ct);
        if (user.Id == access.UserId) await users.SignInAsync(HttpContext, user, ct);
        Message = "Passwort gesetzt. Laufende Sitzungen des Benutzers wurden beendet.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostResetTwoFactorAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        user.TotpEnabled = false;
        user.TotpSecretProtected = null;
        user.RecoveryCodeHashes = [];
        await db.Passkeys.Where(p => p.UserId == user.Id).ExecuteDeleteAsync(ct);
        user.SecurityStamp = UserService.NewStamp();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.2fa.reset", user.Username, ct: ct);
        if (user.Id == access.UserId) await users.SignInAsync(HttpContext, user, ct);
        Message = "Authenticator-App, Passkeys und Wiederherstellungscodes entfernt.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostUnlockAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        user.LockedUntilUtc = null;
        user.FailedLogins = 0;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.unlock", user.Username, ct: ct);
        Message = "Sperre aufgehoben.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostGroupsAsync(Guid id, List<Guid> groupIds, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        var current = await db.UserGroups.Where(m => m.UserId == id).ToListAsync(ct);
        var valid = await db.Groups.Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        db.UserGroups.RemoveRange(current.Where(m => !valid.ContainsKey(m.GroupId)));
        foreach (var gid in valid.Keys.Where(g => current.All(m => m.GroupId != g)))
            db.UserGroups.Add(new UserGroupEntity { UserId = id, GroupId = gid });
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct);
        await audit.WriteAsync("user.groups", user.Username, string.Join(", ", valid.Values.Order()), ct);
        Message = "Gruppen gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPermissionsAsync(Guid id, Guid? scope, List<string> perms, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        var change = await GrantEditor.ApplyAsync(db, id, null, scope, perms, ct);
        if (change is null) return RedirectToPage(null, null, new { id, scope }, "rechte");
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct, scope);
        await audit.WriteAsync("permissions", $"Benutzer {user.Username}", $"{await ScopeNameAsync(scope, ct)}: {change}", ct);
        Message = "Rechte gespeichert.";
        return RedirectToPage(null, null, new { id, scope }, "rechte");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, ct) is not { } user) return Forbid();
        if (user.Id == access.UserId) return await FailAsync(id, "Du kannst dich nicht selbst löschen.", ct);
        db.Users.Remove(user);
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gelöscht: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct);
        await audit.WriteAsync("user.delete", user.Username, ct: ct);
        return RedirectToPage("Index");
    }

    // ------------------------------------------------------------------

    private async Task<UserEntity?> ManagedUserAsync(Guid id, CancellationToken ct)
        => (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage)
            ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
            : null;

    private async Task<IActionResult> FailAsync(Guid id, string error, CancellationToken ct, Guid? scope = null)
    {
        db.ChangeTracker.Clear();
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        DisplayName = User2.DisplayName;
        Email = User2.Email;
        Disabled = User2.Disabled;
        RequireTwoFactor = User2.RequireTwoFactor;
        Error = error;
        return Page();
    }

    private async Task<string> ScopeNameAsync(Guid? scope, CancellationToken ct)
        => scope is { } c ? await db.Customers.Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "?" : "Alle Kunden";

    private async Task<bool> LoadAsync(Guid id, Guid? scope, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Passkeys).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return false;
        User2 = user;
        CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage);
        IsSelf = user.Id == access.UserId;
        Locked = user.LockedUntilUtc > time.GetUtcNow();
        AllGroups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
        MemberOf = (await db.UserGroups.Where(m => m.UserId == id).Select(m => m.GroupId).ToListAsync(ct)).ToHashSet();
        Editor = await GrantEditor.LoadAsync(db, id, null, scope, CanManage, ct);

        var effective = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, id, ct));
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        Effective = effective.IsFullAccess
            ? [("Vollzugriff", "Alle Kunden")]
            : effective.List().Select(e => (Permissions.LabelOf(e.Permission),
                e.Customers is null ? "Alle Kunden" : string.Join(", ", e.Customers.Select(c => names.GetValueOrDefault(c, "?")).Order()))).ToList();
        return true;
    }
}
