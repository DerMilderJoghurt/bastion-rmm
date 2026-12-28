using Bastion.Server.Agents;
using Bastion.Server.Backups;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages;

/// <summary>
/// Sicherungen aller Geräte über alle Kunden (ab 0.102.0): Server, Jobs und Server ohne Backup. Gezeichnet wird in backups.js. Starten, Abbrechen und Live-Abfrage laufen
/// über die Seite des Geräts, damit Rechte und Activity Feed überall gleich sind.
/// </summary>
[RequirePermission(Permissions.ServicesViewBackuppage)]
public sealed class BackupsModel(BastionDbContext db, UserAccess userAccess, BackupBook book, AuditLog audit, TimeProvider time, ILogger<BackupsModel> logger) : PageModel
{
    public const int MaxReason = 300, MaxDevices = 500;

    public bool CanExempt { get; private set; }
    public bool CanStart { get; private set; }

    /// <summary>Geräte, deren Dienste und Bereiche der Benutzer sehen darf.</summary>
    private static IQueryable<AgentEntity> Visible(BastionDbContext db, EffectiveAccess access)
        => UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, Permissions.ServicesViewBackuppage).Where(a => a.RemovalRequestedUtc == null);

    private static bool Allowed(EffectiveAccess access) => access.HasAny(Permissions.DevicesView) && access.HasAny(Permissions.ServicesViewBackuppage);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!Allowed(access)) return Forbid();
        (CanExempt, CanStart) = (access.HasAny(Permissions.BackupExempt), access.HasAny(Permissions.BackupStart));
        return Page();
    }

    /// <summary>Alles auf einmal, aus dem gespeicherten Stand.</summary>
    public async Task<IActionResult> OnGetDataAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!Allowed(access)) return Forbid();
        var agents = Visible(db, access);
        var devices = await book.JoinAsync(await book.LoadAsync(agents, ct), ct);
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();
        return new JsonResult(new
        {
            servers = devices.Where(d => d.Data.Jobs.Count > 0).Select(d => BackupBook.Row(d, now, p => access.Has(p, d.CustomerId))),
            missing = await book.MissingAsync(agents, devices, customer => access.Has(Permissions.BackupExempt, customer), ct),
        });
    }

    /// <summary>Festlegen, dass Server keine Sicherung brauchen, oder das zurücknehmen.</summary>
    /// <param name="ids">Geräte, durch Komma getrennt.</param>
    /// <param name="reason">Warum sie keine brauchen. Ohne Grund stehen sie wieder in der Liste.</param>
    public async Task<IActionResult> OnPostExemptAsync(string? ids, string? reason, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!Allowed(access)) return Forbid();
        var wanted = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => Guid.TryParse(i, out var id) ? id : Guid.Empty).Where(i => i != Guid.Empty).Distinct().Take(MaxDevices).ToList();
        if (wanted.Count == 0) return BadRequest();
        var text = CleanText.Of(reason)?.Trim();
        if (text is { Length: 0 }) text = null;
        if (text is { Length: > MaxReason }) return Answer(false, $"Der Grund darf höchstens {MaxReason} Zeichen lang sein.");
        var known = await UserAccess.FilterDevices(Visible(db, access), access, Permissions.BackupExempt).Where(a => wanted.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        if (known.Count == 0) return Answer(false, "Dafür fehlt dir das Recht.");
        var who = User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
        var rows = await db.Agents.Where(a => known.Contains(a.Id)).ToListAsync(ct);
        var changed = rows.Where(a => a.BackupExempt != text).ToList();
        foreach (var agent in changed)
        {
            agent.BackupExempt = text;
            agent.BackupExemptBy = text is null ? null : who;
            agent.BackupExemptUtc = text is null ? null : time.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
        foreach (var agent in changed) await audit.WriteAsync("backup.exempt", AuditTarget.Device(agent.Id, agent.Hostname, agent.SiteId), text is null ? "Braucht doch ein Backup" : $"Braucht kein Backup: {text}", ct);
        logger.LogInformation("Ohne Backup: {Count} Geräte {What} von {User}", changed.Count, text is null ? "wieder in der Liste" : "ausgeblendet", who);
        return Answer(true, (text, rows.Count) switch
        {
            (null, 1) => $"{rows[0].Hostname} steht wieder in der Liste.",
            (null, var n) => $"{n} Server stehen wieder in der Liste.",
            (_, 1) => $"{rows[0].Hostname} ist ausgeblendet.",
            (_, var n) => $"{n} Server sind ausgeblendet.",
        });
    }

    private static JsonResult Answer(bool ok, string message) => new(new { ok, message = Texts.Say(message) });
}
