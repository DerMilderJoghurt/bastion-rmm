using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Schreibt die Verbindungszeiträume der Agents mit, Grundlage für die Verfügbarkeit.</summary>
public static class AvailabilityLog
{
    /// <summary>So lange bleibt der Verlauf erhalten.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    public static async Task OpenAsync(BastionDbContext db, Guid agentId, DateTimeOffset now)
    {
        if (await db.Availability.AnyAsync(a => a.AgentId == agentId && a.EndUtc == null))
            return;
        db.Availability.Add(new AvailabilityEntity { AgentId = agentId, StartUtc = now });
        await db.SaveChangesAsync();
    }

    public static Task CloseAsync(BastionDbContext db, Guid agentId, DateTimeOffset now)
        => db.Availability.Where(a => a.AgentId == agentId && a.EndUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndUtc, now));

    /// <summary>
    /// Beim Serverstart: Zeiträume, die beim letzten Beenden offen blieben, enden beim letzten Lebenszeichen
    /// des Agents. Die Zeit, in der der Server selbst aus war, zählt damit als offline.
    /// </summary>
    public static Task<int> CloseDanglingAsync(BastionDbContext db)
        => db.Database.ExecuteSqlRawAsync("""
            UPDATE agent_availability v
               SET end_utc = GREATEST(v.start_utc, COALESCE(a.last_seen_utc, v.start_utc))
              FROM agents a
             WHERE a.id = v.agent_id AND v.end_utc IS NULL
            """);

    public static Task<int> PruneAsync(BastionDbContext db, DateTimeOffset now)
    {
        var limit = now - Retention;
        return db.Availability.Where(a => a.EndUtc != null && a.EndUtc < limit).ExecuteDeleteAsync();
    }
}
