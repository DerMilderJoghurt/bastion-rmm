using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Users;

[RequirePermission(Permissions.UsersView)]
public sealed class IndexModel(BastionDbContext db, UserService users, UserAccess access, AuditLog audit, TimeProvider time) : PageModel
{
    public sealed record Row(Guid Id, string Username, string DisplayName, string Email, IReadOnlyList<string> Groups,
        bool Totp, int Passkeys, bool Disabled, bool Locked, DateTimeOffset? LastLoginUtc, bool Full);

    public IReadOnlyList<Row> Users { get; private set; } = [];
    public IReadOnlyList<GroupEntity> AllGroups { get; private set; } = [];
    public bool CanManage { get; private set; }

    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string DisplayName { get; set; } = "";
    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    [BindProperty] public bool MustChange { get; set; } = true;
    [BindProperty] public bool RequireTwoFactor { get; set; }
    [BindProperty] public List<Guid> GroupIds { get; set; } = [];
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage)) return Forbid();
        var username = Username.Trim();
        Error = !UserService.IsValidUsername(username) ? "Benutzername: 2 bis 64 Zeichen, Buchstaben, Ziffern und . - _ @"
            : await db.Users.AnyAsync(u => u.NormalizedUsername == UserService.Normalize(username), ct) ? "Diesen Benutzernamen gibt es schon."
            : PasswordPolicy.Check(Password, username);
        if (Error is not null)
        {
            Password = "";
            await LoadAsync(ct);
            return Page();
        }

        var user = UserBootstrap.NewUser(username, Validation.Clean(DisplayName, 200), time);
        user.Email = Validation.Clean(Email, 254);
        user.MustChangePassword = MustChange;
        user.RequireTwoFactor = RequireTwoFactor;
        users.SetPassword(user, Password);
        db.Users.Add(user);
        var groups = await db.Groups.Where(g => GroupIds.Contains(g.Id)).ToListAsync(ct);
        foreach (var g in groups)
            db.UserGroups.Add(new UserGroupEntity { UserId = user.Id, GroupId = g.Id });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("user.create", user.Username, groups.Count > 0 ? "Gruppen: " + string.Join(", ", groups.Select(g => g.Name)) : "", ct);
        return RedirectToPage("Details", new { id = user.Id });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        CanManage = (await access.GetAsync(ct)).HasGlobal(Permissions.UsersManage);
        AllGroups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).ToListAsync(ct);
        var fullGroups = await db.PermissionGrants.Where(g => g.Permission == Permissions.FullAccess && g.CustomerId == null && g.GroupId != null)
            .Select(g => g.GroupId!.Value).ToListAsync(ct);
        var fullUsers = await db.PermissionGrants.Where(g => g.Permission == Permissions.FullAccess && g.CustomerId == null && g.UserId != null)
            .Select(g => g.UserId!.Value).ToListAsync(ct);
        var now = time.GetUtcNow();
        var rows = await db.Users.AsNoTracking()
            .OrderBy(u => u.Username)
            .Select(u => new
            {
                u.Id, u.Username, u.DisplayName, u.Email, u.TotpEnabled, Passkeys = u.Passkeys.Count, u.Disabled, u.LockedUntilUtc, u.LastLoginUtc,
                Groups = u.Groups.Select(m => new { m.GroupId, m.Group!.Name }).ToList(),
            })
            .ToListAsync(ct);
        Users = rows.Select(u => new Row(u.Id, u.Username, u.DisplayName, u.Email, u.Groups.Select(g => g.Name).OrderBy(n => n).ToList(),
            u.TotpEnabled, u.Passkeys, u.Disabled, u.LockedUntilUtc > now, u.LastLoginUtc,
            fullUsers.Contains(u.Id) || u.Groups.Any(g => fullGroups.Contains(g.GroupId)))).ToList();
    }
}
