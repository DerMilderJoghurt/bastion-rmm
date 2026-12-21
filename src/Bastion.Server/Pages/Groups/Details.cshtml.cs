using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Groups;

[RequirePermission(Permissions.UsersView, global: true)]
public sealed class DetailsModel(BastionDbContext db, UserService users, UserAccess access, AuditLog audit) : PageModel
{
    public GroupEntity Group { get; private set; } = new();
    public IReadOnlyList<(Guid Id, string Username, string DisplayName)> AllUsers { get; private set; } = [];
    public IReadOnlySet<Guid> Members { get; private set; } = new HashSet<Guid>();
    public PermissionEditorView Editor { get; private set; } = new();
    public bool CanManage { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Description { get; set; } = "";
    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid? scope, CancellationToken ct)
    {
        if (!await LoadAsync(id, scope, ct)) return NotFound();
        Name = Group.Name;
        Description = Group.Description;
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } group) return Forbid();
        var name = Validation.Clean(Name, 100);
        if (name.Length == 0) return await FailAsync(id, "Bitte einen Namen angeben.", ct);
        if (await db.Groups.AnyAsync(g => g.Name == name && g.Id != id, ct)) return await FailAsync(id, "Diese Gruppe gibt es schon.", ct);
        group.Name = name;
        group.Description = Validation.Clean(Description, 1000);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("group.update", group.Name, ct: ct);
        Message = "Gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostMembersAsync(Guid id, List<Guid> userIds, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } group) return Forbid();
        var current = await db.UserGroups.Where(m => m.GroupId == id).ToListAsync(ct);
        var valid = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Username, ct);
        db.UserGroups.RemoveRange(current.Where(m => !valid.ContainsKey(m.UserId)));
        foreach (var uid in valid.Keys.Where(u => current.All(m => m.UserId != u)))
            db.UserGroups.Add(new UserGroupEntity { UserId = uid, GroupId = id });
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct);
        await audit.WriteAsync("group.members", group.Name, string.Join(", ", valid.Values.Order()), ct);
        Message = "Mitglieder gespeichert.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostPermissionsAsync(Guid id, Guid? scope, List<string> perms, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } group) return Forbid();
        var change = await GrantEditor.ApplyAsync(db, null, id, scope, perms, ct);
        if (change is null) return RedirectToPage(null, null, new { id, scope }, "rechte");
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gespeichert: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct, scope);
        var scopeName = scope is { } c ? await db.Customers.Where(x => x.Id == c).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "?" : "Alle Kunden";
        await audit.WriteAsync("permissions", $"Gruppe {group.Name}", $"{scopeName}: {change}", ct);
        Message = "Rechte gespeichert.";
        return RedirectToPage(null, null, new { id, scope }, "rechte");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await ManagedAsync(id, ct) is not { } group) return Forbid();
        db.Groups.Remove(group);
        if (!await users.SaveKeepingAdminAsync(ct))
            return await FailAsync(id, "Nicht gelöscht: Danach hätte kein aktiver Benutzer mehr Vollzugriff.", ct);
        await audit.WriteAsync("group.delete", group.Name, ct: ct);
        return RedirectToPage("Index");
    }

    private async Task<GroupEntity?> ManagedAsync(Guid id, CancellationToken ct)
        => (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage)
            ? await db.Groups.FirstOrDefaultAsync(g => g.Id == id, ct)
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
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (group is null) return false;
        Group = group;
        if (Name.Length == 0) Name = group.Name;
        if (Description.Length == 0) Description = group.Description;
        CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage);
        AllUsers = (await db.Users.AsNoTracking().OrderBy(u => u.Username).Select(u => new { u.Id, u.Username, u.DisplayName }).ToListAsync(ct))
            .Select(u => (u.Id, u.Username, u.DisplayName)).ToList();
        Members = (await db.UserGroups.Where(m => m.GroupId == id).Select(m => m.UserId).ToListAsync(ct)).ToHashSet();
        Editor = await GrantEditor.LoadAsync(db, null, id, scope, CanManage, ct);
        return true;
    }
}
