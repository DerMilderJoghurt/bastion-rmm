using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>
/// Stündliches Aufräumen: Geräte, die zum Entfernen vorgemerkt sind und sich nicht gemeldet haben,
/// und Verfügbarkeitsdaten, die älter als 90 Tage sind.
/// </summary>
public sealed class RemovalCleanupService(
    IServiceScopeFactory scopes,
    IOptions<BastionOptions> options,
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
        var deleted = await db.Agents.Where(a => a.RemovalRequestedUtc != null && a.RemovalRequestedUtc < limit).ExecuteDeleteAsync(ct);
        await AvailabilityLog.PruneAsync(db, time.GetUtcNow());
        await Bastion.Server.Users.AuditLog.PruneAsync(db, time.GetUtcNow());
        // Werte eigener Felder an Geräten, die es nicht mehr gibt (Geräte werden an mehreren Stellen gelöscht).
        await db.CustomFieldValues.Where(v => v.Scope == "device" && !db.Agents.Any(a => a.Id == v.TargetId)).ExecuteDeleteAsync(ct);
        if (deleted > 0)
            logger.LogInformation("{Count} vorgemerkte Geräte nach Ablauf der Frist entfernt (Agent hat sich nicht gemeldet)", deleted);
        return deleted;
    }
}
