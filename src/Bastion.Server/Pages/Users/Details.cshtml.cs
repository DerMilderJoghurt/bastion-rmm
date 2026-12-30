using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Users;

[RequirePermission(Permissions.UsersView, global: true)]
public sealed class DetailsModel(BastionDbContext db, UserService users, UserAdmin admin, UserAccess access, AuditLog audit, LoginSessions sessions, TwoFactorSettings twoFactor, SignIn.ProviderStore providers, TimeProvider time) : PageModel
{
    public UserEntity User2 { get; private set; } = new();
    /// <summary>Konten bei Anbietern für Single Sign-on (ab 0.113.0).</summary>
    public IReadOnlyList<(LoginLinkEntity Link, string Provider)> Links { get; private set; } = [];
    public IReadOnlyList<RoleEntity> AllRoles { get; private set; } = [];
    public PermissionEditorView Editor { get; private set; } = new();
    public IReadOnlyList<(string Label, string Scope)> Effective { get; private set; } = [];
    private EffectiveAccess Mine { get; set; } = EffectiveAccess.None;
    /// <summary>false = das Konto darf mehr als der angemeldete Benutzer, siehe <see cref="UserAdmin.StrongerAsync"/>.</summary>
    public bool CanEdit { get; private set; }
    /// <summary>Ob der Benutzer dieses Recht an diesem Konto hat (ab 0.107.0).</summary>
    public bool May(string right) => CanEdit && Mine.HasGlobal(right);
    public bool IsSelf { get; private set; }
    public bool Locked { get; private set; }

    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public bool Disabled { get; set; }
    [BindProperty] public string Username { get; set; } = "";
    /// <summary>global, required oder exempt</summary>
    [BindProperty] public string TwoFactorRule { get; set; } = TwoFactorSettings.Global;
    public bool TwoFactorForAll => twoFactor.Required;

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? scope, CancellationToken ct)
    {
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        Fill();
        return Page();
    }

    private void Fill() => (Username, DisplayName, Email, Disabled, TwoFactorRule) = (User2.Username, User2.DisplayName, User2.Email, User2.Disabled, TwoFactorSettings.RuleOf(User2));

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageEdit, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        if (Disabled && user.Id == access.UserId) return await FailAsync(id, "Du kannst dich nicht selbst deaktivieren.", ct);

        // Vorher prüfen: Ist der neue Name schon vergeben, bleibt auch alles andere, wie es war.
        Username = (Username ?? "").Trim();
        if (Username != user.Username && await admin.CheckNameAsync(Username, user.Id, ct) is { } taken) return await FailAsync(id, taken, ct);
        var wasDisabled = user.Disabled;
        user.DisplayName = Validation.Clean(DisplayName, 200);
        user.Email = Validation.Clean(Email, 254);
        user.Disabled = Disabled;
        if (Disabled && !wasDisabled) user.SecurityStamp = UserService.NewStamp(); // laufende Sitzungen beenden
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, UserAdmin.LastAdmin, ct);
        await audit.WriteAsync("user.update", user,
            $"Deaktiviert: {(Disabled ? "ja" : "nein")}", ct);
        if (await admin.SetTwoFactorRuleAsync(user, TwoFactorRule, ct) is { } error || (error = await admin.RenameAsync(user, Username, ct)) is not null) return await FailAsync(id, error, ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPasswordAsync(Guid id, string? password, bool mustChange, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageReset, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        if (await admin.SetPasswordAsync(user, password, mustChange, HttpContext, ct) is { } error) return await FailAsync(id, error, ct);
        Message = "Passwort gesetzt. Laufende Sitzungen des Benutzers wurden beendet.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostResetTwoFactorAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageReset, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        await admin.ResetTwoFactorAsync(user, HttpContext, ct);
        Message = "Authenticator-App, Passkeys und Wiederherstellungscodes entfernt.";
        return RedirectToPage(new { id });
    }

    public int SessionCount => sessions.Of(User2.Id).Count;

    /// <summary>Beendet alle Anmeldungen des Benutzers sofort (ab 0.70.3). Anmelden kann er sich gleich wieder.</summary>
    public async Task<IActionResult> OnPostEndSessionsAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageLock, ct) is not { } user || user.Id == access.UserId) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        var ended = sessions.EndAll(id, null, SignOutReasons.Revoked);
        if (ended > 0) await audit.WriteAsync("logout.revoke", user, $"{ended} {(ended == 1 ? "Anmeldung" : "Anmeldungen")}", ct);
        Message = $"{user.Username} ist überall abgemeldet.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostUnlockAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageLock, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        await admin.UnlockAsync(user, ct);
        Message = "Sperre aufgehoben.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRoleAsync(Guid id, Guid? roleId, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageEdit, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        if (await admin.SetRoleAsync(user, roleId, ct) is { } error) return await FailAsync(id, error, ct);
        Message = "Rolle gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPermissionsAsync(Guid id, Guid? scope, List<string> perms, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageRoles, ct) is not { } user) return Forbid();
        var change = await GrantEditor.ApplyAsync(db, id, null, scope, perms, ct);
        if (change is null) return RedirectToPage(new { id, scope });
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, UserAdmin.LastAdmin, ct, scope);
        await audit.WriteAsync("permissions", user, $"{await ScopeNameAsync(scope, ct)}: {change}", ct);
        Message = "Rechte gespeichert.";
        return RedirectToPage(new { id, scope });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedUserAsync(id, Permissions.UsersManageDelete, ct) is not { } user) return Forbid();
        if (await admin.StrongerAsync(user, ct) is { } stronger) return await FailAsync(id, stronger, ct);
        if (await admin.DeleteAsync(user, ct) is { } error) return await FailAsync(id, error, ct);
        return RedirectToPage("Index");
    }

    // ------------------------------------------------------------------

    private async Task<UserEntity?> ManagedUserAsync(Guid id, string right, CancellationToken ct)
        => (await access.GetAsync(ct)).HasGlobal(right)
            ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct)
            : null;

    private async Task<IActionResult> FailAsync(Guid id, string error, CancellationToken ct, Guid? scope = null)
    {
        db.ChangeTracker.Clear();
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        Fill();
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
        Mine = await access.GetAsync(ct);
        CanEdit = await admin.StrongerAsync(user, ct) is null;
        IsSelf = user.Id == access.UserId;
        Locked = user.LockedUntilUtc > time.GetUtcNow();
        Links = (await db.LoginLinks.AsNoTracking().Where(l => l.UserId == id).OrderBy(l => l.CreatedUtc).ToListAsync(ct)).Select(l => (l, providers.Find(l.ProviderId)?.Name ?? "")).ToList();
        AllRoles = await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name).ToListAsync(ct);
        Editor = await GrantEditor.LoadAsync(db, id, null, scope, May(Permissions.UsersManageRoles), ct);

        var effective = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, id, ct));
        var names = await db.Customers.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        Effective = effective.IsFullAccess
            ? [("Vollzugriff", "Alle Kunden")]
            : effective.List().Select(e => (Permissions.LabelOf(e.Permission),
                e.Customers is null ? "Alle Kunden" : string.Join(", ", e.Customers.Select(c => names.GetValueOrDefault(c, "?")).Order()))).ToList();
        return true;
    }
}
