using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Schreibt die Verbindungszeiträume der Agents mit, Grundlage für die Verfügbarkeit.</summary>
public static class AvailabilityLog
{
    /// <summary>Zeiträume ab <paramref name="from"/> und je Gerät der letzte davor: Er sagt, ob das Gerät am Anfang heruntergefahren war.</summary>
    public static IQueryable<AvailabilityEntity> Since(BastionDbContext db, DateTimeOffset from) => db.Availability.AsNoTracking()
        .Where(p => p.EndUtc == null || p.EndUtc > from || p.EndKind != null && !db.Availability.Any(o => o.AgentId == p.AgentId && o.StartUtc > p.StartUtc && o.EndUtc <= from));

    public static async Task OpenAsync(BastionDbContext db, Guid agentId, DateTimeOffset now)
    {
        if (await db.Availability.AnyAsync(a => a.AgentId == agentId && a.EndUtc == null))
            return;
        db.Availability.Add(new AvailabilityEntity { AgentId = agentId, StartUtc = now });
        await db.SaveChangesAsync();
    }

    /// <summary>Hat das Gerät sein Herunterfahren angekündigt, steht es dabei: Die Zeit danach ist kein Ausfall.</summary>
    public static Task CloseAsync(BastionDbContext db, Guid agentId, DateTimeOffset now)
        => db.Availability.Where(a => a.AgentId == agentId && a.EndUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.EndUtc, now).SetProperty(a => a.EndKind, a => db.Agents.Where(g => g.Id == a.AgentId).Select(g => g.ShutdownKind).FirstOrDefault()));

    /// <summary>
    /// Beim Serverstart: Zeiträume, die beim letzten Beenden offen blieben, enden beim letzten Lebenszeichen
    /// des Agents. Die Zeit, in der der Server selbst aus war, zählt damit als offline.
    /// </summary>
    public static Task<int> CloseDanglingAsync(BastionDbContext db)
        => db.Database.ExecuteSqlRawAsync("""
            UPDATE agent_availability v
               SET end_utc = GREATEST(v.start_utc, COALESCE(a.last_seen_utc, v.start_utc)), end_kind = a.shutdown_kind
              FROM agents a
             WHERE a.id = v.agent_id AND v.end_utc IS NULL
            """);
}
