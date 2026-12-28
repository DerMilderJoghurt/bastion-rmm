using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Alle Rollen, dazu ihre Rechte nebeneinander zum Vergleichen (ab 0.46.0, seit der 0.107.0 mit Stufen).</summary>
[RequirePermission(Permissions.UsersViewRoles, global: true, Change = Permissions.UsersManageRoles)]
public sealed class RolesModel(BastionDbContext db, UserService users, UserAccess access, AuditLog audit, TimeProvider time) : PageModel
{
    /// <param name="Granted">Wirksame Rechte für alle Kunden, samt eingeschlossener.</param>
    /// <param name="Scoped">Zahl der Kunden, für die die Rolle zusätzliche Rechte hat.</param>
    public sealed record Row(Guid Id, string Name, string Description, bool System, int Users, IReadOnlySet<string> Granted, int Scoped);

    public IReadOnlyList<Row> Roles { get; private set; } = [];
    public bool CanManage { get; private set; }
    /// <summary>Nach dem Update auf die 0.107.0, bis jemand „Verstanden“ anklickt.</summary>
    public bool ShowNews { get; private set; }
    /// <summary>Diesen Eintrag legt die Migration an, wenn sie Rechte umgestellt hat.</summary>
    public const string NewsKey = "permissions.split";
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles);
        ShowNews = CanManage && await db.Settings.AnyAsync(s => s.Key == NewsKey, ct);
        var grants = (await db.PermissionGrants.AsNoTracking().Where(g => g.RoleId != null).ToListAsync(ct)).ToLookup(g => g.RoleId!.Value);
        Roles = (await db.Roles.AsNoTracking().OrderByDescending(r => r.IsSystem).ThenBy(r => r.Name)
                .Select(r => new { r.Id, r.Name, r.Description, r.IsSystem, Users = r.Users.Count }).ToListAsync(ct))
            .Select(r => new Row(r.Id, r.Name, r.Description, r.IsSystem, r.Users, Effective(grants[r.Id].Where(g => g.CustomerId == null).Select(g => g.Permission)),
                grants[r.Id].Where(g => g.CustomerId != null).Select(g => g.CustomerId).Distinct().Count()))
            .ToList();
    }

    internal static IReadOnlySet<string> Effective(IEnumerable<string> granted) => granted.SelectMany(Permissions.Expand).ToHashSet();

    public async Task<IActionResult> OnPostCreateAsync(string? name, string? description, Guid? copyFrom, CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles)) return Forbid();
        name = Validation.Clean(name, 100);
        Error = name.Length == 0 ? "Bitte einen Namen angeben." : await db.Roles.AnyAsync(r => r.Name == name, ct) ? "Eine Rolle mit diesem Namen gibt es schon." : null;
        if (Error is not null) return RedirectToPage();
        var role = new RoleEntity { Id = Guid.CreateVersion7(), Name = name, Description = Validation.Clean(description, 1000), CreatedUtc = time.GetUtcNow() };
        db.Roles.Add(role);
        var source = copyFrom is { } from ? await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == from, ct) : null;
        if (source is not null)
            foreach (var g in await db.PermissionGrants.AsNoTracking().Where(g => g.RoleId == source.Id).ToListAsync(ct))
                db.PermissionGrants.Add(new PermissionGrantEntity { Id = Guid.CreateVersion7(), RoleId = role.Id, Permission = g.Permission, CustomerId = g.CustomerId });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("role.create", role, source is null ? "" : $"Rechte übernommen von {source.Name}", ct);
        Message = $"Rolle „{role.Name}“ angelegt.";
        return RedirectToPage();
    }

    /// <summary>Speichert den Vergleich: je geänderter Rolle alle angehakten Rechte. Rechte für einzelne Kunden bleiben unberührt.</summary>
    public async Task<IActionResult> OnPostMatrixAsync([FromBody] Dictionary<Guid, List<string>>? changes, CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles)) return Forbid();
        if (changes is not { Count: > 0 and <= 200 }) return BadRequest();
        var ids = changes.Keys.ToList();
        var roles = await db.Roles.Where(r => ids.Contains(r.Id) && !r.IsSystem).ToListAsync(ct);
        var log = new List<(RoleEntity Role, string Change)>();
        foreach (var role in roles)
            // Vollzugriff gibt es hier nur über die Rolle Administrator; eingeschlossene Rechte werden mit gespeichert.
            if (await GrantEditor.ApplyAsync(db, null, role.Id, null, Effective(changes[role.Id].Where(p => p != Permissions.FullAccess)), ct) is { } change)
                log.Add((role, change));
        if (log.Count > 0 && !await users.SaveKeepingAdminAsync(ct)) return new JsonResult(new { ok = false, message = UserAdmin.LastAdmin });
        foreach (var (role, change) in log) await audit.WriteAsync("permissions", role, $"Alle Kunden: {change}", ct);
        return new JsonResult(new { ok = true, message = log.Count == 1 ? $"Rechte der Rolle „{log[0].Role.Name}“ gespeichert." : $"Rechte von {log.Count} Rollen gespeichert." });
    }

    /// <summary>„Verstanden“ am Hinweis nach dem Update. Gilt für alle.</summary>
    public async Task<IActionResult> OnPostNewsAsync(CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles)) return Forbid();
        await db.Settings.Where(s => s.Key == NewsKey).ExecuteDeleteAsync(ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManageRoles)) return Forbid();
        if (await db.Roles.FirstOrDefaultAsync(r => r.Id == id, ct) is not { } role) return RedirectToPage();
        Error = role.IsSystem ? "Die Rolle Administrator lässt sich nicht löschen."
            : await db.Users.AnyAsync(u => u.RoleId == id, ct) ? "Die Rolle hat noch Benutzer. Gib ihnen zuerst eine andere Rolle."
            : await db.ApiKeys.AnyAsync(k => k.RoleId == id, ct) ? "Die Rolle gehört noch zu einem API-Key. Gib ihm zuerst eine andere Rolle oder entferne ihn."
            : await db.McpConnections.AnyAsync(c => c.RoleId == id, ct) ? "Mit der Rolle ist noch ein KI-Programm verbunden. Trenn es zuerst unter „API & MCP“." : null;
        if (Error is not null) return RedirectToPage();
        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("role.delete", role, ct: ct);
        Message = $"Rolle „{role.Name}“ gelöscht.";
        return RedirectToPage();
    }
}
