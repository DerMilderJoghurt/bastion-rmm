using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Screenshot und Aufzeichnung eines Terminals im Protokoll, für die Remote-Shell und SSH.</summary>
internal static class ShellCapture
{
    public static Task<IActionResult> ScreenshotAsync(BastionDbContext db, RemoteSessionStore sessions, UserAccess access, AuditLog audit, Guid id, Guid session, bool file, CancellationToken ct)
        => LogAsync(db, sessions, access, audit, id, session, Permissions.RemoteScreenshot, "shell.screenshot", file ? "als Datei" : "in die Zwischenablage", ct);

    public static Task<IActionResult> RecordAsync(BastionDbContext db, RemoteSessionStore sessions, UserAccess access, AuditLog audit, Guid id, Guid session, bool on, CancellationToken ct)
        => LogAsync(db, sessions, access, audit, id, session, Permissions.RemoteRecord, on ? "shell.record.start" : "shell.record.stop", "", ct);

    private static async Task<IActionResult> LogAsync(BastionDbContext db, RemoteSessionStore sessions, UserAccess access, AuditLog audit, Guid id, Guid session, string right, string action, string details, CancellationToken ct)
    {
        // Das Ende kommt manchmal erst, wenn die Sitzung schon zu ist.
        var s = sessions.Find(session);
        if (s is null ? action != "shell.record.stop" : s.AgentId != id || s.UserId != access.UserId) return new NotFoundResult();
        if (await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return new NotFoundResult();
        if (!(await access.GetAsync(ct)).Has(right, agent.Site?.CustomerId)) return new ForbidResult();
        if (s?.Kind == RemoteSession.SshKind) details = details.Length > 0 ? $"SSH, {details}" : "SSH";
        await audit.WriteAsync(action, agent, details, ct);
        return new JsonResult(new { ok = true });
    }
}
