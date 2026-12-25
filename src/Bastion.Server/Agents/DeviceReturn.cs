using System.Text.Json;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Gibt einem Gerät nach einer Neuinstallation seinen bisherigen Eintrag zurück (ab 0.67.0).
/// Von selbst geht das nur mit den alten Zugangsdaten, die der Agent beim Deinstallieren zurücklässt. Seriennummer, MAC-Adresse und Name
/// kann jeder angeben, der ein Installations-Token hat, und geklonte VMs teilen sie sich. Damit schlägt Bastion einen früheren
/// Eintrag nur vor, übernehmen muss ihn ein Benutzer.
/// </summary>
public sealed class DeviceReturn(BastionDbContext db, AgentConnectionTracker tracker, AgentActionService actions, BitLockerKeys bitLocker)
{
    /// <param name="Reasons">Was übereinstimmt, zum Anzeigen.</param>
    public sealed record Candidate(Guid Id, string Hostname, DateTimeOffset? LastSeenUtc, IReadOnlyList<string> Reasons);

    /// <summary>Angaben, an denen sich ein Gerät wiedererkennen lässt.</summary>
    public sealed record Traits(string Hostname, string? SerialNumber, string? NetworkJson);

    /// <summary>
    /// Registrierung mit alten Zugangsdaten. Null: Es wird ein neuer Eintrag. Das gilt auch, wenn das Gerät verbunden ist (dann ist der
    /// Neue ein Klon), wenn es entfernt werden soll oder wenn das Token zu einem anderen Kunden gehört.
    /// </summary>
    public static async Task<AgentEntity?> ReclaimAsync(BastionDbContext db, AgentConnectionTracker tracker, PreviousRegistration? previous, Guid? siteId,
        byte[] newSecretHash, CancellationToken ct)
    {
        if (previous is null || string.IsNullOrEmpty(previous.AgentSecret)) return null;
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == previous.AgentId, ct);
        if (agent is null || !SecretHasher.Verify(previous.AgentSecret, agent.SecretHash)) return null;
        if (agent.RemovalRequestedUtc is not null || tracker.IsConnected(agent.Id)) return null;
        if (siteId is not null && agent.Site is { } site && !await db.Sites.AnyAsync(s => s.Id == siteId && s.CustomerId == site.CustomerId, ct)) return null;

        // Die Bedingung auf das alte Geheimnis lässt von zwei gleichzeitigen Klonen nur einen durch.
        var target = siteId ?? agent.SiteId;
        var updated = await db.Agents.Where(a => a.Id == agent.Id && a.SecretHash == agent.SecretHash && a.RemovalRequestedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.SecretHash, newSecretHash).SetProperty(a => a.SiteId, target), ct);
        if (updated == 0) return null;
        (agent.SiteId, agent.Site) = (target, null);
        return agent;
    }

    /// <summary>Frühere Einträge beim selben Kunden, die zu diesem Gerät passen und seit seiner Anmeldung nicht mehr online waren.</summary>
    public async Task<IReadOnlyList<Candidate>> FindAsync(AgentEntity agent, CancellationToken ct, Guid? only = null)
    {
        if (agent.PredecessorDismissed || agent.RemovalRequestedUtc is not null || !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RejoinMinVersion)) return [];
        var customer = await db.Sites.Where(s => s.Id == agent.SiteId).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);
        var list = await db.Agents.AsNoTracking()
            .Where(a => a.Id != agent.Id && (only == null || a.Id == only) && a.OsPlatform == agent.OsPlatform && a.RemovalRequestedUtc == null
                        && a.CreatedUtc < agent.CreatedUtc && (a.LastSeenUtc == null || a.LastSeenUtc < agent.CreatedUtc)
                        && (customer == null ? a.SiteId == null : a.Site!.CustomerId == customer))
            .Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.SerialNumber, a.NetworkJson, a.LastSeenUtc })
            .ToListAsync(ct);
        var own = new Traits(agent.ComputerName, agent.SerialNumber, agent.NetworkJson);
        return list.Where(a => !tracker.IsConnected(a.Id))
            .Select(a => new Candidate(a.Id, a.Hostname, a.LastSeenUtc, Match(own, new Traits(a.SystemHostname ?? a.Hostname, a.SerialNumber, a.NetworkJson))))
            .Where(c => c.Reasons.Count > 0)
            .OrderByDescending(c => c.Reasons.Count).ThenByDescending(c => c.LastSeenUtc)
            .Take(3).ToList();
    }

    /// <summary>Was bei beiden gleich ist. Verschiedene Seriennummern schließen dasselbe Gerät aus.</summary>
    internal static IReadOnlyList<string> Match(Traits a, Traits b)
    {
        var reasons = new List<string>();
        if (Serial(a.SerialNumber) is { } serial && Serial(b.SerialNumber) is { } other)
        {
            if (!string.Equals(serial, other, StringComparison.OrdinalIgnoreCase)) return [];
            reasons.Add("gleiche Seriennummer");
        }
        if (Macs(a.NetworkJson).Overlaps(Macs(b.NetworkJson))) reasons.Add("gleiche MAC-Adresse");
        if (a.Hostname.Length > 0 && string.Equals(a.Hostname, b.Hostname, StringComparison.OrdinalIgnoreCase)) reasons.Add("gleicher Name");
        return reasons;
    }

    /// <summary>Viele Mainboards und VMs tragen nur einen Platzhalter ein.</summary>
    private static string? Serial(string? value)
    {
        var text = value?.Trim() ?? "";
        string[] placeholders = ["o.e.m.", "to be filled", "default", "system serial", "not specified", "not applicable", "none", "unknown", "123456789", "chassis serial"];
        return text.Length < 4 || text.Distinct().Count() < 3 || placeholders.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)) ? null : text;
    }

    private static HashSet<string> Macs(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? [])
                .Select(n => new string((n.Mac ?? "").Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant())
                // Selbst vergebene Adressen (zweites Bit) gehören zu Docker, VPN und Ähnlichem und kommen auf vielen Geräten vor.
                .Where(m => m.Length == 12 && m.Distinct().Count() > 1 && (Convert.ToByte(m[..2], 16) & 2) == 0)
                .ToHashSet();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Übernimmt einen früheren Eintrag: Der Agent bekommt neue Zugangsdaten für ihn, der neue Eintrag geht darin auf.
    /// </summary>
    public async Task<AgentActionResult> AdoptAsync(AgentEntity agent, Guid previousId, string user, CancellationToken ct)
    {
        // Noch einmal prüfen, was die Seite angeboten hat: Der alte Eintrag kann inzwischen wieder online oder weg sein.
        if ((await FindAsync(agent, ct, previousId)).Count == 0) return new(false, "Der alte Eintrag passt nicht mehr zu diesem Gerät oder ist inzwischen online.");
        if (!tracker.IsConnected(agent.Id)) return new(false, "Das Gerät ist offline.");

        var secret = SecretHasher.NewSecret();
        var hash = SecretHasher.Hash(secret);
        // Zuerst am Server: Sobald der Agent die Daten hat, verbindet er sich damit.
        await db.Agents.Where(a => a.Id == previousId).ExecuteUpdateAsync(s => s.SetProperty(a => a.SecretHash, hash), CancellationToken.None);
        var result = await actions.RunAsync(agent.Id, AgentActions.Rejoin, new Dictionary<string, string> { ["id"] = previousId.ToString(), ["secret"] = secret }, user, CancellationToken.None);
        if (!result.Ok) return result;
        await MergeAsync(db, agent.Id, previousId);
        await bitLocker.RebindAsync(db, agent.Id, previousId);
        tracker.Abort(agent.Id);
        return result;
    }

    /// <summary>Was seit der Neuinstallation am neuen Eintrag dazukam, zieht zum alten um. Dann wird der neue gelöscht.</summary>
    internal static async Task MergeAsync(BastionDbContext db, Guid from, Guid to)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE agents o SET
                site_id = COALESCE(n.site_id, o.site_id),
                notes = CASE WHEN n.notes = '' OR n.notes = o.notes THEN o.notes WHEN o.notes = '' THEN n.notes ELSE LEFT(o.notes || E'\n\n' || n.notes, 8000) END,
                tags = o.tags || ARRAY(SELECT t FROM unnest(n.tags) t WHERE t <> ALL (o.tags)),
                contact_user_id = COALESCE(o.contact_user_id, n.contact_user_id),
                hostname = CASE WHEN o.system_hostname IS NULL AND n.system_hostname IS NOT NULL THEN n.hostname ELSE o.hostname END,
                system_hostname = COALESCE(o.system_hostname, n.system_hostname)
            FROM agents n WHERE o.id = {to} AND n.id = {from};
            UPDATE maintenance_periods SET agent_id = {to} WHERE agent_id = {from};
            UPDATE agent_availability SET agent_id = {to}, end_utc = COALESCE(end_utc, GREATEST(start_utc, now())) WHERE agent_id = {from};
            UPDATE audit_log SET agent_id = {to} WHERE agent_id = {from};
            UPDATE device_links SET agent_id = {to} WHERE agent_id = {from};
            UPDATE network_devices SET monitor_id = {to} WHERE monitor_id = {from};
            UPDATE custom_field_values v SET target_id = {to} WHERE v.scope = 'device' AND v.target_id = {from}
                AND NOT EXISTS (SELECT 1 FROM custom_field_values x WHERE x.field_id = v.field_id AND x.target_id = {to});
            DELETE FROM custom_field_values WHERE scope = 'device' AND target_id = {from};
            UPDATE custom_field_changes SET target_id = {to} WHERE target_id = {from};
            UPDATE user_computers c SET agent_id = {to} WHERE c.agent_id = {from}
                AND NOT EXISTS (SELECT 1 FROM user_computers x WHERE x.user_id = c.user_id AND x.agent_id = {to});
            UPDATE favorites f SET target_id = {to} WHERE f.kind = 'device' AND f.target_id = {from}
                AND NOT EXISTS (SELECT 1 FROM favorites x WHERE x.user_id = f.user_id AND x.kind = f.kind AND x.target_id = {to});
            DELETE FROM favorites WHERE target_id = {from};
            UPDATE vm_links l SET agent_id = {to} WHERE l.agent_id = {from} AND NOT EXISTS (SELECT 1 FROM vm_links x WHERE x.agent_id = {to});
            UPDATE vm_links SET host_id = {to} WHERE host_id = {from};
            UPDATE bitlocker_keys k SET agent_id = {to} WHERE k.agent_id = {from}
                AND NOT EXISTS (SELECT 1 FROM bitlocker_keys x WHERE x.agent_id = {to} AND x.drive = k.drive AND x.key_id = k.key_id);
            DELETE FROM bitlocker_keys WHERE agent_id = {from};
            UPDATE assignment_rules SET filter_json = REPLACE(filter_json::text, {from.ToString()}, {to.ToString()})::jsonb,
                rules_json = REPLACE(rules_json::text, {from.ToString()}, {to.ToString()})::jsonb, exceptions_json = REPLACE(exceptions_json::text, {from.ToString()}, {to.ToString()})::jsonb,
                pilot_json = REPLACE(pilot_json::text, {from.ToString()}, {to.ToString()})::jsonb, pilot_devices = ARRAY_REPLACE(pilot_devices, {from}, {to})
                WHERE CONCAT(filter_json, rules_json, exceptions_json, pilot_json, pilot_devices) LIKE {"%" + from + "%"};
            UPDATE settings SET value = REPLACE(value, {from.ToString()}, {to.ToString()}) WHERE key = {Assignments.GlobalExceptions.SettingKey};
            DELETE FROM agents WHERE id = {from};
            """);
        await transaction.CommitAsync();
    }
}
