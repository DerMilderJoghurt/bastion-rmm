using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Gesicherte Einstellungen einer OPNsense oder pfSense (ab 0.81.0), im Reiter „System“ unter „Änderungen an der Konfiguration“.</summary>
public sealed partial class DetailsModel
{
    /// <summary>Sicherungen ansehen, laden und löschen.</summary>
    public bool CanConfigBackup { get; private set; }
    /// <summary>Für den Hinweis beim Entfernen: So viele Sicherungen gehen mit verloren.</summary>
    public int ConfigBackupCount { get; private set; }

    public async Task<IActionResult> OnGetConfigBackupsAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ConfigBackupView, track: false, ct);
        if (agent is null) return denied!;
        var rows = await db.ConfigBackups.AsNoTracking().Where(b => b.AgentId == id).OrderByDescending(b => b.AtUtc)
            .Select(b => new { b.Id, at = b.AtUtc, changed = b.ChangedUtc, b.Title, b.Account, b.Version, b.Size, by = b.CreatedBy }).ToListAsync(ct);
        return new JsonResult(new { ok = true, automatic = !agent.ConfigBackupOff, keep = ConfigBackups.Keep, rows });
    }

    public async Task<IActionResult> OnPostConfigBackupAsync(Guid id, [FromServices] ConfigBackups backups, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ConfigBackupCreate, track: false, ct);
        if (agent is null) return denied!;
        if (!ConfigBackups.Supports(agent)) return BadRequest();
        // Der Auftrag läuft am Gerät weiter, er soll nicht am geschlossenen Tab scheitern.
        var (result, row) = await backups.TakeAsync(db, id, CurrentUser, CancellationToken.None);
        await audit.WriteAsync("device.config.backup", agent, row is null ? "" : $"Stand vom {Local(row.ChangedUtc ?? row.AtUtc)}", CancellationToken.None, result.Failure());
        return new JsonResult(new { ok = result.Ok, message = result.Message });
    }

    public async Task<IActionResult> OnPostConfigBackupAutomaticAsync(Guid id, bool on, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ConfigBackupAutomatic, track: false, ct);
        if (agent is null) return denied!;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ConfigBackupOff, !on), ct);
        await audit.WriteAsync("device.config.automatic", agent, on ? "eingeschaltet" : "ausgeschaltet", ct);
        return new JsonResult(new { ok = true });
    }

    public async Task<IActionResult> OnGetConfigBackupFileAsync(Guid id, Guid backup, [FromServices] ConfigBackups backups, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ConfigBackupDownload, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        if (await db.ConfigBackups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == backup && b.AgentId == id, ct) is not { } row) return NotFound();
        var name = $"config-{string.Concat(agent.Hostname.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' ? c : '_'))}-{(row.ChangedUtc ?? row.AtUtc).ToLocalTime():yyyyMMdd-HHmmss}.xml";
        if (backups.Reveal(row) is not { } data) return StatusCode(StatusCodes.Status500InternalServerError, "Die Sicherung lässt sich nicht mehr entschlüsseln.");
        // Erst protokollieren, dann herausgeben.
        await audit.WriteAsync("device.config.download", agent, $"Stand vom {Local(row.ChangedUtc ?? row.AtUtc)}", ct);
        return File(data, "application/xml", name);
    }

    public async Task<IActionResult> OnPostConfigBackupDeleteAsync(Guid id, Guid backup, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.ConfigBackupDelete, track: false, ct);
        if (agent is null) return denied!;
        if (await db.ConfigBackups.AsNoTracking().Where(b => b.Id == backup && b.AgentId == id).Select(b => new { b.ChangedUtc, b.AtUtc }).FirstOrDefaultAsync(ct) is not { } row)
            return new JsonResult(new { ok = false, message = "Diese Sicherung gibt es nicht mehr." });
        await db.ConfigBackups.Where(b => b.Id == backup).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("device.config.delete", agent, $"Stand vom {Local(row.ChangedUtc ?? row.AtUtc)}", ct);
        return new JsonResult(new { ok = true });
    }

    private static string Local(DateTimeOffset at) => at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
