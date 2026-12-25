using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Schreibt die Verbindungszeiträume der Agents mit, Grundlage für die Verfügbarkeit.</summary>
public static class AvailabilityLog
{
    /// <summary>Zeiträume ab <paramref name="from"/> und je Gerät der letzte davor: Er sagt, ob das Gerät am Anfang heruntergefahren war.</summary>
    public static IQueryable<AvailabilityEntity> Since(BastionDbContext db, DateTimeOffset from) => db.Availability.AsNoTracking()
        .Where(p => p.EndUtc == null || p.EndUtc > from || p.EndKind != null && !db.Availability.Any(o => o.AgentId == p.AgentId && o.StartUtc > p.StartUtc && o.EndUtc <= from));

    /// <summary>Danach war Bastion selbst aus. Ob das Gerät in dieser Zeit lief, weiß niemand, ein Ausfall ist es deshalb nicht (ab 0.76.0).</summary>
    public const string ServerDown = "bastion";
    /// <summary>So lange haben die Agents nach einem Start von Bastion Zeit, sich wieder zu melden.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromMinutes(OfflineSettings.DefaultWarn), Mark = TimeSpan.FromSeconds(1);
    private static DateTimeOffset? _started;

    public static async Task OpenAsync(BastionDbContext db, Guid agentId, DateTimeOffset now)
    {
        if (_started is { } started && now - started < Grace) await db.Availability.Where(a => a.AgentId == agentId && a.StartUtc == started && a.EndUtc == started + Mark).ExecuteDeleteAsync();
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
    /// Beim Serverstart: Zeiträume, die beim letzten Beenden offen blieben, enden beim letzten Lebenszeichen des Agents. Die Zeit bis zum Start zählt nicht.
    /// Eine Sekunde beim Start hält fest, ab wann ein Gerät wieder fehlt. Meldet es sich rechtzeitig, nimmt <see cref="OpenAsync"/> sie zurück.
    /// </summary>
    public static Task<int> CloseDanglingAsync(BastionDbContext db, DateTimeOffset now)
    {
        // Auf Millisekunden, damit der Zeitpunkt nach dem Speichern noch derselbe ist.
        var started = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
        _started = started;
        return db.Database.ExecuteSqlAsync($"""
            WITH ended AS (
                UPDATE agent_availability v
                   SET end_utc = GREATEST(v.start_utc, COALESCE(a.last_seen_utc, v.start_utc)),
                       end_kind = CASE WHEN a.shutdown_kind IN ({ShutdownKind.Shutdown}, {ShutdownKind.Removed}) THEN a.shutdown_kind ELSE {ServerDown} END
                  FROM agents a
                 WHERE a.id = v.agent_id AND v.end_utc IS NULL
             RETURNING v.agent_id, v.end_kind)
            INSERT INTO agent_availability (agent_id, start_utc, end_utc)
            SELECT DISTINCT agent_id, {started}, {started + Mark} FROM ended WHERE end_kind = {ServerDown}
            """);
    }
}
