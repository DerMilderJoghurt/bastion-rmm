using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Eine Rolle: Name, Benutzer und Rechte, auch nur für einzelne Kunden.</summary>
[RequirePermission(Permissions.UsersViewRoles, global: true, Change = Permissions.UsersManageRoles)]
public sealed class RoleModel(BastionDbContext db, UserService users, UserAccess access, AuditLog audit) : PageModel
{
    public RoleEntity Role { get; private set; } = new();
    public sealed record Member(Guid Id, string Label, string Username, DateTimeOffset? LastLoginUtc);
    public IReadOnlyList<Member> Members { get; private set; } = [];
    public PermissionEditorView Editor { get; private set; } = new();
    public bool CanManage { get; private set; }
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? scope, CancellationToken ct)
        => await LoadAsync(id, scope, ct) ? Page() : NotFound();

    public async Task<IActionResult> OnPostSaveAsync(Guid id, string? name, string? description, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } role) return Forbid();
        name = Validation.Clean(name, 100);
        if (name.Length == 0) return await FailAsync(id, "Bitte einen Namen angeben.", ct);
        if (await db.Roles.AnyAsync(r => r.Name == name && r.Id != id, ct)) return await FailAsync(id, "Eine Rolle mit diesem Namen gibt es schon.", ct);
        role.Name = name;
        role.Description = Validation.Clean(description, 1000);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("role.update", role, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPermissionsAsync(Guid id, Guid? scope, List<string> perms, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } role) return Forbid();
        var change = await GrantEditor.ApplyAsync(db, null, id, scope, perms, ct);
        if (change is null) return RedirectToPage(new { id, scope });
        if (!await users.SaveKeepingAdminAsync(ct)) return await FailAsync(id, UserAdmin.LastAdmin, ct, scope);
        var scopeName = scope is { } c ? await db.Customers.Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "?" : "Alle Kunden";
        await audit.WriteAsync("permissions", role, $"{scopeName}: {change}", ct);
        Message = "Rechte gespeichert.";
        return RedirectToPage(new { id, scope });
    }

    /// <summary>Die Rolle Administrator bleibt unveränderlich.</summary>
    private async Task<RoleEntity?> ManagedAsync(Guid id, CancellationToken ct)
        => (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles)
            ? await db.Roles.FirstOrDefaultAsync(r => r.Id == id && !r.IsSystem, ct)
            : null;

    private async Task<IActionResult> FailAsync(Guid id, string error, CancellationToken ct, Guid? scope = null)
    {
        db.ChangeTracker.Clear();
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        Error = error;
        return Page();
    }

    private async Task<bool> LoadAsync(Guid id, Guid? scope, CancellationToken ct)
    {
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return false;
        Role = role;
        CanManage = !role.IsSystem && (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles);
        Members = (await db.Users.AsNoTracking().Where(u => u.RoleId == id).OrderBy(u => u.Username).ToListAsync(ct)).Select(u => new Member(u.Id, u.Label, u.Username, u.LastLoginUtc)).ToList();
        Editor = await GrantEditor.LoadAsync(db, null, id, scope, CanManage, ct);
        return true;
    }
}
