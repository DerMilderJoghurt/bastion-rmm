using System.Text.Json;
using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Gibt einem Gerät nach einer Neuinstallation seinen bisherigen Eintrag zurück (ab 0.67.0).
/// Sicher ist das nur mit den alten Zugangsdaten des Agents. Seriennummer, Kennung, MAC-Adresse und Name kann jeder angeben, der ein
/// Installations-Token hat, und geklonte VMs teilen sie sich. Damit schlägt Bastion einen früheren Eintrag nur vor. Von selbst übernimmt es
/// ihn (ab 0.91.0, <see cref="AutomaticReturn"/>) nur, wenn alles aus <see cref="CertainAsync"/> zutrifft.
/// </summary>
public sealed class DeviceReturn(BastionDbContext db, AgentConnectionTracker tracker, AgentActionService actions, BitLockerKeys bitLocker)
{
    /// <param name="Reasons">Was übereinstimmt, zum Anzeigen.</param>
    public sealed record Candidate(Guid Id, string Hostname, DateTimeOffset? LastSeenUtc, IReadOnlyList<string> Reasons);

    private const string SameSerial = "gleiche Seriennummer", SameMac = "gleiche MAC-Adresse", SameMachine = "gleiche Geräte-Kennung";
    /// <summary>Zwei Übernahmen zugleich gäben dem Agent Zugangsdaten, die am Server schon überschrieben sind.</summary>
    private static readonly SemaphoreSlim One = new(1);

    /// <summary>Angaben, an denen sich ein Gerät wiedererkennen lässt.</summary>
    /// <param name="MachineId">Kennung aus dem BIOS oder von der VM (ab 0.92.0). Viele VMs haben keine Seriennummer, aber die.</param>
    public sealed record Traits(string Hostname, string? SerialNumber, string? NetworkJson, string? MachineId = null);

    /// <summary>
    /// Registrierung mit alten Zugangsdaten. Null: Es wird ein neuer Eintrag. Das gilt auch, wenn das Gerät verbunden ist (dann ist der
    /// Neue ein Klon), wenn es entfernt werden soll oder wenn das Token zu einem anderen Kunden gehört.
    /// </summary>
    public static async Task<AgentEntity?> ReclaimAsync(BastionDbContext db, AgentConnectionTracker tracker, PreviousRegistration? previous, Guid? siteId,
        byte[] newSecretHash, CancellationToken ct)
    {
        if (previous is null || string.IsNullOrEmpty(previous.AgentSecret)) return null;
        var agent = await DeviceArchive.All(db).AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == previous.AgentId, ct);
        if (agent is null || !SecretHasher.Verify(previous.AgentSecret, agent.SecretHash)) return null;
        if (agent.RemovalRequestedUtc is not null || tracker.IsConnected(agent.Id)) return null;
        if (siteId is not null && agent.Site is { } site && !await db.Sites.AnyAsync(s => s.Id == siteId && s.CustomerId == site.CustomerId, ct)) return null;

        // Die Bedingung auf das alte Geheimnis lässt von zwei gleichzeitigen Klonen nur einen durch.
        var target = siteId ?? agent.SiteId;
        var updated = await DeviceArchive.All(db).Where(a => a.Id == agent.Id && a.SecretHash == agent.SecretHash && a.RemovalRequestedUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.SecretHash, newSecretHash).SetProperty(a => a.SiteId, target), ct);
        if (updated == 0) return null;
        (agent.SiteId, agent.Site) = (target, null);
        return agent;
    }

    /// <summary>Frühere Einträge beim selben Kunden, die zu diesem Gerät passen und seit seiner Anmeldung nicht mehr online waren.</summary>
    public async Task<IReadOnlyList<Candidate>> FindAsync(AgentEntity agent, CancellationToken ct, Guid? only = null) => [.. (await AllAsync(agent, only, null, ct)).Take(3)];

    /// <summary>
    /// Der eine frühere Eintrag, bei dem es keinen Zweifel gibt, sonst null (ab 0.91.0): Seriennummer oder Geräte-Kennung stimmt überein und dazu die MAC-Adresse, er gehört zum selben Kunden und ist
    /// offline. Trägt noch ein anderes Gerät dort eine dieser Angaben, oder irgendeins, das seitdem online war, sind sie nicht eindeutig (geklonte VM, Attrappe).
    /// </summary>
    public async Task<Candidate?> CertainAsync(AgentEntity agent, CancellationToken ct)
    {
        var serial = Serial(agent.SerialNumber)?.ToLowerInvariant();
        var twins = await SameMachineAsync(agent, ct);
        // Die allermeisten neuen Geräte gab es noch nicht. Dafür nicht alle Einträge laden.
        if (twins.Count == 0 && (serial is null || !await DeviceArchive.All(db).AnyAsync(a => a.Id != agent.Id && a.SerialNumber != null && a.SerialNumber.Trim().ToLower() == serial, ct))) return null;
        var sure = (await AllAsync(agent, null, twins, ct)).Where(c => Proven(c.Reasons)).ToList();
        if (sure is not [var old]) return null;
        var customer = await CustomerAsync(agent, ct);
        var others = (await DeviceArchive.All(db).AsNoTracking().Where(a => a.Id != agent.Id && a.Id != old.Id && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, Customer = a.Site == null ? (Guid?)null : a.Site.CustomerId, a.SerialNumber, a.NetworkJson, a.LastSeenUtc }).ToListAsync(ct))
            .Where(a => a.Customer == customer || a.LastSeenUtc >= agent.CreatedUtc || tracker.IsConnected(a.Id)).Select(a => new Traits("", a.SerialNumber, a.NetworkJson, twins.Contains(a.Id) ? MachineOf(agent) : null));
        return Shared(TraitsOf(agent), others) ? null : old;
    }

    /// <summary>Trägt noch ein Gerät dieselbe Seriennummer, Kennung oder MAC-Adresse? Bei verschiedenen Seriennummern nicht, dann hängt nur dieselbe Dockingstation daran.</summary>
    internal static bool Shared(Traits own, IEnumerable<Traits> others) => others.Any(o => Match(own with { Hostname = "" }, o with { Hostname = "" }).Count > 0);

    /// <summary>Seriennummer oder Kennung und dazu die MAC-Adresse stimmen überein, der Name darf sich geändert haben.</summary>
    internal static bool Proven(IReadOnlyList<string> reasons) => (reasons.Contains(SameSerial) || reasons.Contains(SameMachine)) && reasons.Contains(SameMac);

    /// <summary>„Seriennummer und MAC-Adresse stimmen überein“</summary>
    internal static string Proof(IReadOnlyList<string> reasons) => reasons.Contains(SameSerial) ? "Seriennummer und MAC-Adresse stimmen überein" : "Geräte-Kennung und MAC-Adresse stimmen überein";

    private static Traits TraitsOf(AgentEntity agent) => new(agent.ComputerName, agent.SerialNumber, agent.NetworkJson, MachineOf(agent));

    private static string? MachineOf(AgentEntity agent)
    {
        if (string.IsNullOrEmpty(agent.HardwareJson)) return null;
        try { return Machine(JsonSerializer.Deserialize<HardwareDto>(agent.HardwareJson, JsonSerializerOptions.Web)?.Firmware?.MachineId); }
        catch (JsonException) { return null; }
    }

    /// <summary>Alle anderen Einträge mit derselben Kennung. Die Datenbank vergleicht, sonst müsste Bastion die Hardware aller Geräte laden.</summary>
    private async Task<HashSet<Guid>> SameMachineAsync(AgentEntity agent, CancellationToken ct)
        => MachineOf(agent) is not { } machine ? [] : [.. await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM agents WHERE id <> {agent.Id} AND LOWER(BTRIM(hardware_json -> 'firmware' ->> 'machineId')) = {machine}").ToListAsync(ct)];

    private Task<Guid?> CustomerAsync(AgentEntity agent, CancellationToken ct) => db.Sites.Where(s => s.Id == agent.SiteId).Select(s => (Guid?)s.CustomerId).FirstOrDefaultAsync(ct);

    private async Task<IReadOnlyList<Candidate>> AllAsync(AgentEntity agent, Guid? only, HashSet<Guid>? twins, CancellationToken ct)
    {
        if (agent.PredecessorDismissed || agent.RemovalRequestedUtc is not null || !AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RejoinMinVersion)) return [];
        var customer = await CustomerAsync(agent, ct);
        var list = await DeviceArchive.All(db).AsNoTracking()
            .Where(a => a.Id != agent.Id && (only == null || a.Id == only) && a.OsPlatform == agent.OsPlatform && a.RemovalRequestedUtc == null
                        && a.CreatedUtc < agent.CreatedUtc && (a.LastSeenUtc == null || a.LastSeenUtc < agent.CreatedUtc)
                        && (customer == null ? a.SiteId == null : a.Site!.CustomerId == customer))
            .Select(a => new { a.Id, a.Hostname, a.SystemHostname, a.SerialNumber, a.NetworkJson, a.LastSeenUtc })
            .ToListAsync(ct);
        if (list.Count == 0) return [];
        var own = TraitsOf(agent);
        twins ??= await SameMachineAsync(agent, ct);
        return list.Where(a => !tracker.IsConnected(a.Id))
            .Select(a => new Candidate(a.Id, a.Hostname, a.LastSeenUtc, Match(own, new Traits(a.SystemHostname ?? a.Hostname, a.SerialNumber, a.NetworkJson, twins.Contains(a.Id) ? own.MachineId : null))))
            .Where(c => c.Reasons.Count > 0)
            .OrderByDescending(c => c.Reasons.Count).ThenByDescending(c => c.LastSeenUtc).ToList();
    }

    /// <summary>Was bei beiden gleich ist. Verschiedene Seriennummern schließen dasselbe Gerät aus.</summary>
    internal static IReadOnlyList<string> Match(Traits a, Traits b)
    {
        var reasons = new List<string>();
        if (Serial(a.SerialNumber) is { } serial && Serial(b.SerialNumber) is { } other)
        {
            if (!string.Equals(serial, other, StringComparison.OrdinalIgnoreCase)) return [];
            reasons.Add(SameSerial);
        }
        var machine = Machine(a.MachineId) is { } id && id == Machine(b.MachineId);
        if (machine) reasons.Add(SameMachine);
        if (Macs(a.NetworkJson, machine).Overlaps(Macs(b.NetworkJson, machine))) reasons.Add(SameMac);
        if (a.Hostname.Length > 0 && string.Equals(a.Hostname, b.Hostname, StringComparison.OrdinalIgnoreCase)) reasons.Add("gleicher Name");
        return reasons;
    }

    /// <summary>Viele Mainboards und VMs tragen nur einen Platzhalter ein.</summary>
    internal static string? Serial(string? value)
    {
        var text = value?.Trim() ?? "";
        string[] placeholders = ["o.e.m.", "to be filled", "default", "system serial", "not specified", "not applicable", "none", "unknown", "123456789", "chassis serial",
            "serial number", "serialnumber", "not available", "filled by", "invalid", "undefined"];
        return text.Length < 4 || text.Distinct().Count() < 3 || placeholders.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)) ? null : text;
    }

    /// <summary>Kennung in einheitlicher Schreibweise, null bei Attrappen: lauter gleiche Zeichen, dazu zwei, die auf vielen Mainboards stehen, und Dell ohne Seriennummer.</summary>
    internal static string? Machine(string? text) => Guid.TryParse(text?.Trim(), out var id) && id.ToString() is var plain && plain.Distinct().Count() > 5
        && plain is not ("03000200-0400-0500-0006-000700080009" or "00020003-0004-0005-0006-000700080009" or "12345678-1234-5678-90ab-cddeefaabbcc" or "4c4c4544-0000-2010-8020-80c04f202020") ? plain : null;

    /// <summary>Netze im Gerät selbst und Tunnel, deren Adressen nichts über das Gerät sagen.</summary>
    private static readonly System.Text.RegularExpressions.Regex Inside = new("^(docker|br-|virbr|cni|flannel|lxc|veth|vmnet|podman|bastion|tun|tap|wg)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Diese Adressen vergeben VMware und VPN-Programme (Cisco, Fortinet) auf jedem Gerät gleich.</summary>
    private static readonly HashSet<string> SharedMacs = ["005056C00001", "005056C00008", "00059A3C7A00", "00090FFE0001", "00090FAA0001"];

    /// <param name="local">Auch selbst vergebene. Proxmox und KVM geben ihren VMs solche, als Beleg reichen sie nur zusammen mit der Kennung.</param>
    private static HashSet<string> Macs(string? json, bool local)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? [])
                .Where(n => !Inside.IsMatch(n.Name ?? ""))
                .Select(n => new string((n.Mac ?? "").Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant())
                // Selbst vergebene Adressen (zweites Bit) gehören zu Docker, VPN und Ähnlichem und kommen auf vielen Geräten vor. Feste fangen fast immer mit 02 an.
                .Where(m => m.Length == 12 && m.Distinct().Count() > 1 && ((Convert.ToByte(m[..2], 16) & 2) == 0 || local && !m.StartsWith("02", StringComparison.Ordinal)) && !SharedMacs.Contains(m))
                .ToHashSet();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Übernimmt einen früheren Eintrag: Der Agent bekommt neue Zugangsdaten für ihn, der neue Eintrag geht darin auf.
    /// </summary>
    public async Task<AgentActionResult> AdoptAsync(AgentEntity agent, Guid previousId, string user, CancellationToken ct)
    {
        await One.WaitAsync(ct);
        try { return await AdoptOneAsync(agent, previousId, user, ct); }
        finally { One.Release(); }
    }

    private async Task<AgentActionResult> AdoptOneAsync(AgentEntity agent, Guid previousId, string user, CancellationToken ct)
    {
        // Noch einmal prüfen, was die Seite angeboten hat: Der alte Eintrag kann inzwischen wieder online oder weg sein.
        if ((await FindAsync(agent, ct, previousId)).Count == 0) return new(false, "Der alte Eintrag passt nicht mehr zu diesem Gerät oder ist inzwischen online.");
        if (!tracker.IsConnected(agent.Id) || !await db.Agents.AnyAsync(a => a.Id == agent.Id, ct)) return new(false, "Das Gerät ist offline.");

        var secret = SecretHasher.NewSecret();
        var hash = SecretHasher.Hash(secret);
        // Zuerst am Server: Sobald der Agent die Daten hat, verbindet er sich damit.
        await DeviceArchive.All(db).Where(a => a.Id == previousId).ExecuteUpdateAsync(s => s.SetProperty(a => a.SecretHash, hash), CancellationToken.None);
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
                system_hostname = COALESCE(o.system_hostname, n.system_hostname),
                archived_utc = NULL, archived_by = NULL, archived_note = NULL
            FROM agents n WHERE o.id = {to} AND n.id = {from};
            UPDATE maintenance_periods SET agent_id = {to} WHERE agent_id = {from};
            UPDATE maintenance_window_devices d SET agent_id = {to} WHERE d.agent_id = {from}
                AND NOT EXISTS (SELECT 1 FROM maintenance_window_devices x WHERE x.window_id = d.window_id AND x.agent_id = {to});
            UPDATE patch_runs r SET agent_id = {to} WHERE r.agent_id = {from} AND (r.policy_id IS NULL OR NOT EXISTS (SELECT 1 FROM patch_runs x WHERE x.agent_id = {to} AND x.slot_utc = r.slot_utc AND x.policy_id IS NOT NULL));
            UPDATE patch_plans p SET agent_id = {to} WHERE p.agent_id = {from} AND NOT EXISTS (SELECT 1 FROM patch_plans x WHERE x.agent_id = {to} AND x.update_id = p.update_id AND x.state = 'planned');
            UPDATE agent_availability SET agent_id = {to}, end_utc = COALESCE(end_utc, GREATEST(start_utc, now())) WHERE agent_id = {from};
            UPDATE audit_log SET agent_id = {to} WHERE agent_id = {from};
            UPDATE device_links SET agent_id = {to} WHERE agent_id = {from};
            UPDATE network_devices SET monitor_id = {to} WHERE monitor_id = {from};
            UPDATE custom_field_values v SET target_id = {to} WHERE v.scope = 'device' AND v.target_id = {from}
                AND NOT EXISTS (SELECT 1 FROM custom_field_values x WHERE x.field_id = v.field_id AND x.target_id = {to});
            DELETE FROM custom_field_values WHERE scope = 'device' AND target_id = {from};
            UPDATE custom_field_changes SET target_id = {to} WHERE target_id = {from};
            UPDATE install_tokens SET enrolled_agent_id = {to} WHERE enrolled_agent_id = {from};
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
