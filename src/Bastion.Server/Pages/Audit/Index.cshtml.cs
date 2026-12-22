using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Audit;

[RequirePermission(Permissions.AuditView, global: true)]
public sealed class IndexModel(BastionDbContext db, UserAccess access) : PageModel
{
    public int PageSize { get; private set; } = PageSizes.Default;

    public IReadOnlyList<AuditEntity> Entries { get; private set; } = [];
    public IReadOnlyList<string> UserNames { get; private set; } = [];
    public string? Q { get; private set; }
    public string? UserFilter { get; private set; }
    public string Kind { get; private set; } = "";
    public int PageNo { get; private set; }
    public bool HasMore { get; private set; }

    public async Task OnGetAsync(string? q, string? user, string? kind, int p, CancellationToken ct)
    {
        PageSize = await access.GetPageSizeAsync(ct);
        Q = q?.Trim();
        UserFilter = user;
        Kind = kind ?? "";
        PageNo = Math.Max(0, p);

        var query = db.AuditLog.AsNoTracking();
        if (!string.IsNullOrEmpty(user)) query = query.Where(a => a.UserName == user);
        if (Kind == "login") query = query.Where(a => a.Action.StartsWith("login") || a.Action == "logout");
        else if (Kind == "security") query = query.Where(a => a.Action.StartsWith("user.") || a.Action.StartsWith("group.") || a.Action == "permissions"
                                                         || a.Action.StartsWith("account.") || a.Action == "setup" || a.Action == "bootstrap" || a.Action == "recover");
        else if (Kind == "devices") query = query.Where(a => a.Action.StartsWith("device.") || a.Action.StartsWith("remote."));
        else if (Kind == "customers") query = query.Where(a => a.Action.StartsWith("customer.") || a.Action.StartsWith("site."));
        else if (Kind == "failed") query = query.Where(a => a.Action == "login.failed" || a.Action == "login.locked" || a.Action == "login.2fa.failed");
        if (!string.IsNullOrEmpty(Q))
        {
            var pattern = $"%{Q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(a => EF.Functions.ILike(a.Target, pattern) || EF.Functions.ILike(a.Details, pattern) || EF.Functions.ILike(a.Ip, pattern));
        }
        var rows = await query.OrderByDescending(a => a.Id).Skip(PageNo * PageSize).Take(PageSize + 1).ToListAsync(ct);
        HasMore = rows.Count > PageSize;
        Entries = rows.Take(PageSize).ToList();
        UserNames = await db.AuditLog.AsNoTracking().Select(a => a.UserName).Where(n => n != "").Distinct().OrderBy(n => n).Take(500).ToListAsync(ct);
    }

    public string Link(int page) => $"?q={Uri.EscapeDataString(Q ?? "")}&user={Uri.EscapeDataString(UserFilter ?? "")}&kind={Kind}&p={page}";

    public static string Css(string action) => action switch
    {
        "login.failed" or "login.locked" or "login.2fa.failed" => "bad",
        "device.remove" or "device.uninstall" or "user.delete" or "group.delete" or "customer.delete" or "site.delete" or "recover" => "warn",
        _ => "",
    };
}
