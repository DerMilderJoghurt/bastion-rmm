using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Löst geplante Neustarts aus. Ist das Gerät zur geplanten Zeit offline, wird es bis zu
/// <see cref="Grace"/> später nachgeholt, danach verfällt der Auftrag (Eintrag im Protokoll).
/// </summary>
public sealed class ScheduledRestartService(IServiceScopeFactory scopes, AgentActionService actions, TimeProvider time,
    ILogger<ScheduledRestartService> logger) : BackgroundService
{
    public static readonly TimeSpan Grace = TimeSpan.FromHours(1);
    /// <summary>Vorwarnung für angemeldete Benutzer vor einem geplanten Neustart.</summary>
    public const int WarningSeconds = 120;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunDueAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Geplante Neustarts fehlgeschlagen");
            }
        }
    }

    public async Task RunDueAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        var now = time.GetUtcNow();
        var due = await db.Agents.Where(a => a.ScheduledRestartUtc != null && a.ScheduledRestartUtc <= now).ToListAsync(ct);
        foreach (var agent in due)
        {
            var by = agent.ScheduledRestartBy ?? "";
            if (now - agent.ScheduledRestartUtc!.Value > Grace)
            {
                agent.ScheduledRestartUtc = null;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsAsync(null, "System", "device.restart.missed", agent.Hostname, $"geplant von {by}, Gerät war offline", ct);
                continue;
            }
            var args = new Dictionary<string, string> { ["delay"] = WarningSeconds.ToString() };
            if (!string.IsNullOrWhiteSpace(agent.ScheduledRestartMessage)) args["message"] = agent.ScheduledRestartMessage!;
            var result = await actions.RunAsync(agent.Id, AgentActions.Restart, args, by, ct);
            if (!result.Ok) continue; // offline o. Ä.: später erneut versuchen
            agent.ScheduledRestartUtc = null;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsAsync(null, "System", "device.restart.scheduled", agent.Hostname, $"geplant von {by}", ct);
        }
    }
}
