using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// Stündliches Aufräumen: Geräte, die zum Entfernen vorgemerkt sind und sich nicht gemeldet haben,
/// und Verläufe, die älter sind als in den Einstellungen gewählt.
/// </summary>
public sealed class RemovalCleanupService(
    IServiceScopeFactory scopes,
    IOptions<BastionOptions> options,
    LogRetention retention,
    TimeProvider time,
    ILogger<RemovalCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Aufräumen vorgemerkter Geräte fehlgeschlagen");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var limit = time.GetUtcNow() - options.Value.RemovalGracePeriod;
        var expired = await db.Agents.AsNoTracking().Include(a => a.Site).ThenInclude(s => s!.Customer).Where(a => a.RemovalRequestedUtc != null && a.RemovalRequestedUtc < limit && (a.UninstallStartedUtc == null || a.UninstallStartedUtc < limit)).ToListAsync(ct);
        var ids = expired.Select(a => a.Id).ToList();
        // Gehört das Gerät zu einem Kunden oder Standort, der gelöscht wird, deinstalliert sich der Agent auch danach noch, sobald er sich meldet.
        var placed = expired.Where(a => a.Site is { } s && (s.DeletionRequestedUtc ?? s.Customer?.DeletionRequestedUtc) is not null).ToList();
        if (placed.Count > 0)
        {
            scope.ServiceProvider.GetRequiredService<RemovedAgents>().Remember(placed.Select(a => (a, $"{a.Site!.Customer?.Name} · {a.Site.Name}")), a => a.Site!.DeletionBy ?? a.Site.Customer?.DeletionBy ?? "");
            await db.SaveChangesAsync(ct);
        }
        if (scope.ServiceProvider.GetService<Ai.AiStore>() is { } ai)
        {
            var (now, old) = (time.GetUtcNow(), time.GetUtcNow().AddDays(-ai.Current.Days));
            // Alte Chats kommen erst in den Papierkorb, angepinnte bleiben. Endgültig weg ist etwas nur von dort aus.
            await db.AiChats.Where(c => c.DeletedUtc == null && !c.Pinned && c.ActiveUtc < old).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedUtc, now).SetProperty(c => c.Unread, 0), ct);
            var gone = now.AddDays(-ai.Current.TrashDays);
            await db.AiChats.Where(c => c.DeletedUtc < gone).ExecuteDeleteAsync(ct);
            // Hochgeladen, aber nie abgeschickt.
            var yesterday = now.AddDays(-1);
            await db.AiFiles.Where(f => f.MessageId == null && f.CreatedUtc < yesterday).ExecuteDeleteAsync(ct);
            var year = DateOnly.FromDateTime(now.UtcDateTime).AddMonths(-13);
            await db.AiUsage.Where(u => u.Day < year).ExecuteDeleteAsync(ct);
        }
        var deleted = ids.Count == 0 ? 0 : await db.Agents.Where(a => ids.Contains(a.Id) && a.RemovalRequestedUtc != null).ExecuteDeleteAsync(ct);
        foreach (var agent in deleted > 0 ? expired : [])
            await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "device.remove.expired", agent, agent.UninstallFailedUtc is null ? "Agent hat sich nicht gemeldet" : UninstallFailure.Parse(agent.UninstallFailureJson)?.Label ?? "Deinstallation fehlgeschlagen", ct);
        if (placed.Count > 0) await scope.ServiceProvider.GetRequiredService<Customers.PlaceDeletion>().FinishAsync(ct);
        await retention.PruneAsync(db, time.GetUtcNow(), ct);
        await scope.ServiceProvider.GetRequiredService<Chat.ChatService>().PruneFilesAsync(db, ct);
        // Werte eigener Felder an Geräten, die es nicht mehr gibt (Geräte werden an mehreren Stellen gelöscht). Archivierte gibt es noch.
        await db.CustomFieldValues.IgnoreQueryFilters().Where(v => v.Scope == "device" && !db.Agents.Any(a => a.Id == v.TargetId) && !db.NetworkDevices.Any(d => d.Id == v.TargetId)).ExecuteDeleteAsync(ct);
        await db.CustomFieldChanges.IgnoreQueryFilters().Where(v => !db.Agents.Any(a => a.Id == v.TargetId) && !db.NetworkDevices.Any(d => d.Id == v.TargetId) && !db.Sites.Any(s => s.Id == v.TargetId) && !db.Customers.Any(c => c.Id == v.TargetId)).ExecuteDeleteAsync(ct);
        await db.CheckOverrides.IgnoreQueryFilters().Where(s => !db.Agents.Any(a => a.Id == s.AgentId) && !db.NetworkDevices.Any(d => d.Id == s.AgentId) && !db.M365Tenants.Any(t => t.Id == s.AgentId)).ExecuteDeleteAsync(ct);
        await db.CheckMemories.IgnoreQueryFilters().Where(s => !db.Agents.Any(a => a.Id == s.DeviceId) && !db.NetworkDevices.Any(d => d.Id == s.DeviceId) && !db.M365Tenants.Any(t => t.Id == s.DeviceId)).ExecuteDeleteAsync(ct);
        await db.CheckStates.IgnoreQueryFilters().Where(s => !db.Agents.Any(a => a.Id == s.DeviceId) && !db.NetworkDevices.Any(d => d.Id == s.DeviceId) && !db.M365Tenants.Any(t => t.Id == s.DeviceId)).ExecuteDeleteAsync(ct);
        await db.CheckAlarms.IgnoreQueryFilters().Where(s => !db.Agents.Any(a => a.Id == s.DeviceId) && !db.NetworkDevices.Any(d => d.Id == s.DeviceId) && !db.M365Tenants.Any(t => t.Id == s.DeviceId)).ExecuteDeleteAsync(ct);
        await db.CheckResults.IgnoreQueryFilters().Where(s => !db.Agents.Any(a => a.Id == s.DeviceId) && !db.NetworkDevices.Any(d => d.Id == s.DeviceId) && !db.M365Tenants.Any(t => t.Id == s.DeviceId)).ExecuteDeleteAsync(ct);
        foreach (var job in await Jobs.JobService.ForgetDevicesAsync(db, ct))
        {
            logger.LogInformation("Job „{Job}“: Seine Geräte gibt es nicht mehr. Er bleibt stehen, läuft aber nirgends", job.Name);
            await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "job.empty", null, $"„{job.Name}“: Seine Geräte gibt es nicht mehr. Der Job bleibt stehen, bis ihn jemand löscht oder ihm ein Gerät gibt.", ct);
        }
        if (deleted > 0)
            logger.LogInformation("{Count} vorgemerkte Geräte nach Ablauf der Frist entfernt (Agent hat sich nicht gemeldet)", deleted);
        return deleted;
    }
}
