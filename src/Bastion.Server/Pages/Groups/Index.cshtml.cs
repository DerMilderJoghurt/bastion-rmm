using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Groups;

[RequirePermission(Permissions.UsersView, global: true)]
public sealed class IndexModel(BastionDbContext db, UserAccess access, AuditLog audit, TimeProvider time) : PageModel
{
    public sealed record Row(Guid Id, string Name, string Description, int Members, int Grants, bool Full);

    public IReadOnlyList<Row> Groups { get; private set; } = [];
    public bool CanManage { get; private set; }

    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string Description { get; set; } = "";
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage)) return Forbid();
        var name = Validation.Clean(Name, 100);
        Error = name.Length == 0 ? "Bitte einen Namen angeben."
            : await db.Groups.AnyAsync(g => g.Name == name, ct) ? "Diese Gruppe gibt es schon." : null;
        if (Error is not null)
        {
            await LoadAsync(ct);
            return Page();
        }
        var group = new GroupEntity { Id = Guid.CreateVersion7(), Name = name, Description = Validation.Clean(Description, 1000), CreatedUtc = time.GetUtcNow() };
        db.Groups.Add(group);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("group.create", group.Name, ct: ct);
        return RedirectToPage("Details", new { id = group.Id });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage);
        var rows = await db.Groups.AsNoTracking().OrderBy(g => g.Name)
            .Select(g => new
            {
                g.Id, g.Name, g.Description, Members = g.Members.Count,
                Grants = db.PermissionGrants.Count(p => p.GroupId == g.Id),
                Full = db.PermissionGrants.Any(p => p.GroupId == g.Id && p.Permission == Permissions.FullAccess && p.CustomerId == null),
            })
            .ToListAsync(ct);
        Groups = rows.Select(r => new Row(r.Id, r.Name, r.Description, r.Members, r.Grants, r.Full)).ToList();
    }
}
