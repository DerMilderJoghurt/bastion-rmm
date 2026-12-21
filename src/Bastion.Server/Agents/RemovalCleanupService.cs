using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>Löscht Geräte, die zum Entfernen vorgemerkt sind, sich aber innerhalb der Frist nicht gemeldet haben.</summary>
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
        if (deleted > 0)
            logger.LogInformation("{Count} vorgemerkte Geräte nach Ablauf der Frist entfernt (Agent hat sich nicht gemeldet)", deleted);
        return deleted;
    }
}
