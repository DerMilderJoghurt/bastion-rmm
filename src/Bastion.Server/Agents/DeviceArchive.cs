using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Geräte ins Archiv legen, zurückholen und endgültig löschen (ab 0.114.0). Archivierte Geräte bleiben samt Verlauf und Schlüsseln gespeichert, kommen aber in Listen, Alarmen, Jobs und Zählungen
/// nicht mehr vor: Ein Filter an <see cref="BastionDbContext.Agents"/> lässt sie überall weg. Wer sie braucht, fragt mit IgnoreQueryFilters.
/// </summary>
public sealed class DeviceArchive(BastionDbContext db, AgentConnectionTracker tracker, RemovedAgents removed, AuditLog audit, TimeProvider time, ILogger<DeviceArchive> logger)
{
    public const string EndReason = "Gerät archiviert";
    public const int MaxNote = 300;

    /// <summary>Alle Geräte, auch die im Archiv.</summary>
    public static IQueryable<AgentEntity> All(BastionDbContext db) => db.Agents.IgnoreQueryFilters();
    /// <summary>Nur die im Archiv.</summary>
    public static IQueryable<AgentEntity> Archived(BastionDbContext db) => All(db).Where(a => a.ArchivedUtc != null);

    /// <returns>null = geht, sonst warum nicht.</returns>
    public static string? Refuse(AgentEntity agent, bool online)
        => online ? "Das Gerät ist gerade online. Ins Archiv kommt nur, was sich nicht mehr meldet." : agent.RemovalRequestedUtc is not null ? "Das Gerät wird schon entfernt." : null;

    /// <summary>Legt Geräte ins Archiv. Offene Alarme enden still, wartende Aufträge fallen weg.</summary>
    /// <returns>So viele sind jetzt im Archiv. Was online ist oder schon entfernt wird, bleibt.</returns>
    public async Task<int> ArchiveAsync(IReadOnlyCollection<AgentEntity> agents, string by, string? note, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var list = agents.Where(a => Refuse(a, tracker.IsConnected(a.Id)) is null && a.ArchivedUtc is null).ToList();
        if (list.Count == 0) return 0;
        var ids = list.ConvertAll(a => a.Id);
        note = note?.Trim() is { Length: > 0 } text ? AgentHub.Clip(text, MaxNote) : null;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.CheckAlarms.Where(a => a.EndedUtc == null && ids.Contains(a.DeviceId)).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now).SetProperty(a => a.EndReason, EndReason), ct);
            await db.JobAlarms.Where(a => a.EndedUtc == null && ids.Contains(a.AgentId)).ExecuteUpdateAsync(s => s.SetProperty(a => a.EndedUtc, now).SetProperty(a => a.EndReason, EndReason), ct);
            await db.QueuedActions.Where(q => ids.Contains(q.AgentId) && q.State == QueuedActionEntity.Waiting).ExecuteUpdateAsync(s => s.SetProperty(q => q.State, QueuedActionEntity.Cancelled)
                .SetProperty(q => q.ArgsProtected, (string?)null).SetProperty(q => q.SeenJson, (string?)null).SetProperty(q => q.FinishedUtc, now).SetProperty(q => q.Message, EndReason), ct);
            await db.Agents.Where(a => ids.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArchivedUtc, now).SetProperty(a => a.ArchivedBy, AgentHub.Clip(by, 255)).SetProperty(a => a.ArchivedNote, note)
                .SetProperty(a => a.ScheduledRestartUtc, (DateTimeOffset?)null), ct);
            await tx.CommitAsync(ct);
        }
        foreach (var a in list) await audit.WriteAsync("device.archive", a, note ?? "", ct);
        logger.LogInformation("{Count} Geräte archiviert von {User}", list.Count, AuditLog.OneLine(by));
        // Hat sich eins genau jetzt verbunden, gehört es wieder in die Liste.
        foreach (var a in list.Where(a => tracker.IsConnected(a.Id))) await BackAsync(db, a.Id, ct);
        return list.Count;
    }

    public async Task<int> RestoreAsync(IReadOnlyCollection<AgentEntity> agents, CancellationToken ct)
    {
        foreach (var a in agents)
        {
            await BackAsync(db, a.Id, ct);
            await audit.WriteAsync("device.unarchive", a, ct: ct);
        }
        return agents.Count;
    }

    /// <summary>Holt ein Gerät aus dem Archiv, auch wenn sich sein Agent wieder meldet.</summary>
    /// <returns>true, wenn es im Archiv war.</returns>
    public static async Task<bool> BackAsync(BastionDbContext db, Guid id, CancellationToken ct)
        => await Archived(db).Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ArchivedUtc, (DateTimeOffset?)null).SetProperty(a => a.ArchivedBy, (string?)null).SetProperty(a => a.ArchivedNote, (string?)null), ct) > 0;

    /// <summary>Der Agent eines archivierten Geräts hat sich gemeldet.</summary>
    public async Task ConnectedAsync(Guid id)
    {
        if (await BackAsync(db, id, CancellationToken.None) && await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id) is { } agent)
        {
            await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.unarchive", agent, "Der Agent hat sich wieder gemeldet");
            logger.LogInformation("Agent {AgentId} ({Host}) meldet sich wieder, das Gerät kommt aus dem Archiv zurück", id, AuditLog.OneLine(agent.Hostname));
        }
    }

    /// <summary>Löscht Geräte samt Verlauf, ohne auf den Agent zu warten.</summary>
    /// <param name="uninstall">Meldet sich der Agent später doch noch, deinstalliert er sich. Sonst meldet er sich als neues Gerät an.</param>
    public async Task<int> DeleteAsync(IReadOnlyCollection<AgentEntity> agents, string by, bool uninstall, CancellationToken ct)
    {
        var ids = agents.Select(a => a.Id).ToList();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (uninstall)
            {
                var known = await db.RemovedAgents.Where(r => ids.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
                removed.Remember(agents.Where(a => !known.Contains(a.Id)).Select(a => (a, a.Site is { } s ? $"{s.Customer?.Name} · {s.Name}" : "")), _ => by);
                await db.SaveChangesAsync(ct);
            }
            await All(db).Where(a => ids.Contains(a.Id)).ExecuteDeleteAsync(ct);
            await CustomFields.CustomFieldService.RemoveTargetsAsync(db, [.. ids], ct);
            await tx.CommitAsync(ct);
        }
        foreach (var a in agents)
        {
            tracker.Abort(a.Id);
            await audit.WriteAsync("device.remove", new AuditTarget("device", a.Hostname) { AgentId = a.Id, CustomerId = a.Site?.CustomerId },
                (a.ArchivedUtc is null ? "Alte Geräte" : "Archiv") + (uninstall ? ", der Agent deinstalliert sich, falls er sich noch meldet" : ", Agent bleibt installiert"), CancellationToken.None);
        }
        logger.LogInformation("{Count} alte Geräte gelöscht von {User}", agents.Count, AuditLog.OneLine(by));
        return agents.Count;
    }
}
