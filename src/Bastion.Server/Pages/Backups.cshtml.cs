using Bastion.Server.Agents;
using Bastion.Server.Backups;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using static Bastion.Server.Pages.Patching.IndexModel;

namespace Bastion.Server.Pages;

/// <summary>
/// Sicherungen aller Geräte über alle Kunden (ab 0.102.0): Server, Jobs, VMs und Server ohne Backup. Gezeichnet wird in backups.js. Starten, Abbrechen und Live-Abfrage laufen
/// über die Seite des Geräts, damit Rechte und Activity Feed überall gleich sind.
/// </summary>
[RequirePermission(Permissions.ServicesViewBackuppage)]
public sealed class BackupsModel(BastionDbContext db, UserAccess userAccess, BackupBook book, VmBackups vms, AuditLog audit, TimeProvider time, ILogger<BackupsModel> logger) : PageModel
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
            vms = (await VmsAsync(access, ct)).Select(v => new
            {
                key = v.Kind + "|" + v.HostId + "|" + v.GuestId, name = new Raw(v.Name), v.Type, v.Running, host = new Raw(v.Host), hostUrl = v.Kind == VmBackups.Vmware ? $"/network-devices/{v.HostId}/vmware" : $"/devices/{v.HostId}?tab={v.Kind}",
                program = new Raw(v.Kind switch { VmBackups.Vmware => "VMware", Virtual.VmGuests.HyperV => "Hyper-V", _ => "Proxmox VE" }), v.CustomerId, customer = v.Customer is null ? null : new Raw(v.Customer), v.DeviceId, device = v.Device is null ? null : new Raw(v.Device),
                v.State, v.Why, v.Good, v.By, v.Reason, reasonBy = v.ReasonBy is null ? null : new Raw(v.ReasonBy), v.ReasonAt, v.FromDevice, change = !v.FromDevice && access.Has(Permissions.BackupExempt, v.CustomerId),
            }),
        });
    }

    /// <summary>VMs der Hosts, die der Benutzer sehen darf. Das Gerät in der VM steht nur dabei, wenn er auch das sieht.</summary>
    private async Task<List<VmBackup>> VmsAsync(EffectiveAccess access, CancellationToken ct)
    {
        HashSet<Guid> hosts = [];
        foreach (var right in new[] { Permissions.HyperVView, Permissions.ProxmoxView })
            if (access.HasAny(right)) hosts.UnionWith(await UserAccess.FilterDevices(Visible(db, access), access, right).Select(a => a.Id).ToListAsync(ct));
        var customers = await db.Vmwares.AsNoTracking().Select(v => new { v.DeviceId, v.Device!.CustomerId }).ToListAsync(ct);
        foreach (var v in customers)
            if (access.Has(Permissions.ServicesViewBackuppage, v.CustomerId) && access.Has(Permissions.DevicesViewNetdevices, v.CustomerId) && access.Has(Permissions.SrvVmwareView, v.CustomerId)) hosts.Add(v.DeviceId);
        if (hosts.Count == 0) return [];
        var devices = (await Visible(db, access).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
        return [.. (await vms.LoadAsync(null, ct)).Where(v => v.Hosts.Any(hosts.Contains)).Select(v => v.DeviceId is { } id && !devices.Contains(id) ? v with { DeviceId = null, Device = null } : v)];
    }

    /// <summary>Festlegen, dass VMs keine Sicherung brauchen, oder das zurücknehmen.</summary>
    /// <param name="keys">Kennungen aus der Liste, durch Komma getrennt.</param>
    /// <param name="reason">Warum sie keine brauchen. Ohne Grund stehen sie wieder in der Liste.</param>
    public async Task<IActionResult> OnPostExemptVmsAsync(string? keys, string? reason, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        if (!Allowed(access)) return Forbid();
        var wanted = (keys ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(MaxDevices).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return BadRequest();
        var text = CleanText.Of(reason)?.Trim();
        if (text is { Length: 0 }) text = null;
        if (text is { Length: > MaxReason }) return Answer(false, $"Der Grund darf höchstens {MaxReason} Zeichen lang sein.");
        var found = (await VmsAsync(access, ct)).Where(v => !v.FromDevice && wanted.Contains(v.Kind + "|" + v.HostId + "|" + v.GuestId)).ToList();
        if (found.Count == 0) return Answer(false, "Diese VMs gibt es nicht mehr. Bitte die Seite neu laden.");
        var rows = found.Where(v => access.Has(Permissions.BackupExempt, v.CustomerId)).ToList();
        if (rows.Count == 0) return Answer(false, "Dafür fehlt dir das Recht.");
        var who = User.FindFirst("bastion:display")?.Value ?? User.Identity?.Name ?? "";
        foreach (var v in rows)
        {
            await db.VmBackupExempts.Where(x => x.CustomerId == v.CustomerId && x.Kind == v.Kind && x.GuestId == v.GuestId && (v.Hosts.Contains(x.HostId) || x.Name == v.Name)).ExecuteDeleteAsync(ct);
            if (text is not null) db.VmBackupExempts.Add(new() { Id = Guid.CreateVersion7(), CustomerId = v.CustomerId, HostId = v.HostId, Kind = v.Kind, GuestId = v.GuestId, Name = v.Name, Reason = text, By = who, AtUtc = time.GetUtcNow() });
        }
        await db.SaveChangesAsync(ct);
        foreach (var v in rows)
            await audit.WriteAsync("backup.exempt", v.Kind == VmBackups.Vmware ? new AuditTarget("network", v.Host) { Id = v.HostId, CustomerId = v.CustomerId } : AuditTarget.Device(v.HostId, v.Host, null), text is null ? $"VM {v.Name} braucht doch ein Backup" : $"VM {v.Name} braucht kein Backup: {text}", ct);
        return Answer(true, (text, rows.Count) switch
        {
            (null, 1) => $"{rows[0].Name} steht wieder in der Liste.",
            (null, var n) => $"{n} VMs stehen wieder in der Liste.",
            (_, 1) => $"{rows[0].Name} ist ausgeblendet.",
            (_, var n) => $"{n} VMs sind ausgeblendet.",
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
