using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Defender;

/// <summary>
/// Bis zur 0.106.0 standen bei Funden aus Downloads ganze Adressen samt Signatur und Token in der Datenbank. Beim Start kürzt Bastion, was davon noch da ist, auch nach dem Einspielen einer älteren Sicherung.
/// Ist nichts zu tun, bleibt es bei einer Abfrage.
/// </summary>
public static class ThreatCleanup
{
    public static async Task RunAsync(BastionDbContext db, ILogger logger, CancellationToken ct = default)
    {
        try
        {
            const string address = "://[^\"|[:space:]]*[?#]";
            var rows = await db.Database.SqlQuery<Row>($"SELECT agent_id, data_json::text AS json FROM agent_snapshots WHERE kind = {AvArea.Area} AND data_json::text ~ {address}").ToListAsync(ct);
            var cleaned = 0;
            foreach (var row in rows)
                if (SnapshotStore.Normalize(AvArea.Area, row.Json) is { } json)
                    // Zeitpunkt und Prüfsumme bleiben: Am Gerät hat sich nichts geändert.
                    cleaned += await db.Database.ExecuteSqlAsync($"UPDATE agent_snapshots SET data_json = {json}::jsonb WHERE agent_id = {row.AgentId} AND kind = {AvArea.Area}", ct);
            var feed = 0;
            foreach (var entry in await db.AuditLog.Where(a => (a.Action == "defender.restore" || a.Action == "defender.allow" || a.Action == "defender.unallow") && a.Details.Contains("://")).ToListAsync(ct))
                if (AvThreatDto.Plain(entry.Details) is var plain && plain != entry.Details) { entry.Details = plain; feed++; }
            if (feed > 0) await db.SaveChangesAsync(ct);
            if (cleaned + feed > 0) logger.LogInformation("Funde von Defender: Adressen von Downloads auf {Devices} Geräten und in {Feed} Einträgen des Activity Feeds gekürzt", cleaned, feed);
        }
        // Daran darf der Start nicht scheitern.
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Adressen in den Funden von Defender ließen sich nicht kürzen, der nächste Start versucht es wieder"); }
    }

    private sealed record Row(Guid AgentId, string Json);
}
