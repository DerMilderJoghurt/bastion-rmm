using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Users;

/// <summary>Wer sich wann und von wo angemeldet oder es versucht hat (ab 0.89.0).</summary>
[RequirePermission(Permissions.UsersViewLogins, global: true)]
public sealed class LoginsModel(BastionDbContext db, AccessGuard guard, UserAdmin admin, UserAccess access, LoginSessions sessions, AuditLog audit) : PageModel
{
    public const string All = "all", Open = "open", Failed = "failed", Good = "ok";
    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = All;
    /// <summary>Nur Einträge dieses Benutzers.</summary>
    [BindProperty(SupportsGet = true, Name = "user")] public Guid? OnlyUser { get; set; }

    public IReadOnlyList<LoginLog.Row> Rows { get; private set; } = [];
    public string? OnlyName { get; private set; }
    public int OpenCount { get; private set; }
    /// <summary>Abhaken und löschen sind zwei Rechte (ab 0.107.0).</summary>
    public bool CanSee { get; private set; }
    public bool CanDelete { get; private set; }
    public bool CanBlock { get; private set; }
    public IReadOnlySet<string> BlockedIps { get; private set; } = new HashSet<string>();
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (Tab is not (Open or Failed or Good)) Tab = All;
        (CanSee, CanDelete) = (await admin.MayAsync(Permissions.UsersManageLoginseen, ct), await admin.MayAsync(Permissions.UsersManageLogindelete, ct));
        CanBlock = (await access.GetAsync(ct)).HasGlobal(Permissions.SettingsAccessBlock);
        if (OnlyUser is { } id && (OnlyName = await db.Users.Where(u => u.Id == id).Select(u => u.DisplayName == "" ? u.Username : u.DisplayName).FirstOrDefaultAsync(ct)) is null) OnlyUser = null;
        var query = db.LoginAttempts.Where(a => OnlyUser == null || a.UserId == OnlyUser);
        OpenCount = await query.CountAsync(a => !a.Seen, ct);
        Rows = await LoginLog.ReadAsync(Tab switch { Open => query.Where(a => !a.Seen), Failed => query.Where(a => a.Result != LoginLog.Ok), Good => query.Where(a => a.Result == LoginLog.Ok), _ => query }, guard, LoginLog.MaxRows, ct);
        BlockedIps = Rows.Select(r => r.Ip).Distinct().Where(ip => System.Net.IPAddress.TryParse(ip, out var a) && guard.Check(a)?.Block is not null).ToHashSet();
    }

    private IActionResult Back() => RedirectToPage(new { Tab = Tab == All ? null : Tab, user = OnlyUser });

    /// <param name="ids">leer = alle offenen</param>
    public async Task<IActionResult> OnPostSeenAsync(long[]? ids, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageLoginseen, ct)) return Forbid();
        var some = ids is { Length: > 0 };
        var n = await db.LoginAttempts.Where(a => !a.Seen && (!some || ids!.Contains(a.Id)) && (some || OnlyUser == null || a.UserId == OnlyUser)).ExecuteUpdateAsync(u => u.SetProperty(a => a.Seen, true), ct);
        if (n > 0) await audit.WriteAsync("login.seen", null, n == 1 ? "1 Fehlversuch" : $"{n} Fehlversuche", ct);
        Message = n == 1 ? "1 Fehlversuch bestätigt." : $"{n} Fehlversuche bestätigt.";
        return Back();
    }

    public async Task<IActionResult> OnPostDeleteAsync(long id, CancellationToken ct)
    {
        if (!await admin.MayAsync(Permissions.UsersManageLogindelete, ct)) return Forbid();
        if (await db.LoginAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } entry)
        {
            await db.LoginAttempts.Where(a => a.Id == id).ExecuteDeleteAsync(ct);
            await audit.WriteAsync("login.delete", entry.UserName, $"{entry.AtUtc.ToLocalTime():dd.MM.yyyy HH:mm}, {entry.Ip}, {LoginLog.Label(entry.Result)}", ct);
        }
        Message = "Eintrag gelöscht.";
        return Back();
    }

    public async Task<IActionResult> OnPostBlockAsync(string? address, int minutes, CancellationToken ct)
    {
        if (!(await access.GetAsync(ct)).HasGlobal(Permissions.SettingsAccessBlock)) return Forbid();
        var line = System.Net.IPAddress.TryParse(address, out var ip) ? AccessEntry.LineOf(ip).Text : address;
        var (block, error) = await guard.BlockAsync(db, line, "Aus dem Anmeldeverlauf", minutes, access.UserName, auto: false, HttpContext.Connection.RemoteIpAddress, ct);
        if (block is null) Error = error;
        else
        {
            await audit.WriteAsync("access.block", block.Entry.Text, $"{(minutes == 0 ? "dauerhaft" : "für " + AccessRules.Span(minutes))}, {block.Note}", ct);
            await guard.EndSessionsAsync(sessions, UserService.SessionId(User), audit);
            Message = $"{block.Entry.Text} ist gesperrt.";
        }
        return Back();
    }
}
