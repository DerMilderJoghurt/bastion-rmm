using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Gespeicherter Stand der Reiter auf der Geräteseite (ab 0.46.0): kommt mit der Inventarisierung und wird von jeder
/// Live-Abfrage aufgefrischt. Die Reiter zeigen ihn sofort, auch wenn das Gerät offline ist.
/// </summary>
public static class SnapshotStore
{
    /// <summary>Größter Stand je Art, den das Inventar annimmt.</summary>
    public const int MaxChars = AgentActions.MaxSnapshotChars;

    /// <summary>Mehr Arten nimmt ein Inventar nicht an.</summary>
    public const int MaxKinds = 200;
    public static int MaxFor(string kind) => AdKinds.All.Contains(kind) ? AdKinds.MaxChars(kind) : kind.StartsWith(ServerServices.Prefix, StringComparison.Ordinal) ? ServerServices.MaxChars : MaxChars;

    /// <summary>Prüft die Antwort des Geräts und bringt sie in die gespeicherte Form; null = unbekannte Art oder unlesbar.</summary>
    public static string? Normalize(string kind, string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return kind switch
            {
                AgentActions.Software => SoftwareStore.Serialize(Read<List<SoftwareDto>>(json)),
                AgentActions.Services => SoftwareStore.Serialize(Read<List<ServiceDto>>(json)),
                AgentActions.LocalUsers => SoftwareStore.Serialize(Read<LocalUsersDto>(json)),
                AgentActions.Roles => SoftwareStore.Serialize(Read<List<RoleDto>>(json)),
                AgentActions.HyperVList => List<VmDto>(json, 2000),
                AgentActions.TerminalSessions => List<TerminalSessionDto>(json, 2000),
                AgentActions.DockerList => List<ContainerDto>(json, 2000),
                AgentActions.ProxmoxList => List<PveGuestDto>(json, 5000),
                AgentActions.Autostart => AutostartDto.Unpack(json) is { } auto ? (auto with { Items = auto.Items.Take(AutostartDto.MaxItems).ToList() }).ToJson() : null,
                // Laufende Installationen mit ihrer Ausgabe gehören nicht in den gespeicherten Stand.
                AgentActions.Firewall => FirewallDto.Unpack(json)?.ToJson(),
                AgentActions.Updates => Write(Read<UpdateStateDto>(json) with { Installs = null }),
                AgentActions.SystemSecurity => List<SystemFactDto>(json, 200),
                AgentActions.SystemNetwork => Write(Read<SystemNetworkDto>(json) is var n ? n with { Dns = n.Dns.Take(50).ToList(), Suffixes = n.Suffixes.Take(50).ToList(), Routes = n.Routes.Take(1000).ToList(), Hosts = n.Hosts.Take(1000).ToList() } : null),
                AgentActions.SystemPorts => List<OpenPortDto>(json, 2000),
                AgentActions.SystemShares => List<ShareDto>(json, 1000),
                AgentActions.SystemPrinters => List<PrinterDto>(json, 1000),
                AgentActions.SystemDrivers => List<DriverDto>(json, 3000),
                AgentActions.SystemCertificates => List<CertificateDto>(json, 1000),
                AgentActions.SystemEvents => List<SystemEventDto>(json, 500),
                AvArea.Area => Write(Read<AntivirusStateDto>(json) is var av && av.Products is null ? throw new JsonException() : av with
                {
                    Products = av.Products.Take(50).ToList(), Threats = av.Threats?.Take(AvArea.MaxThreats).Select(t => t.Tidy()).ToList(), Searched = av.Searched?.Take(20).ToList(),
                    Defender = av.Defender is null ? null : av.Defender with { Exclusions = av.Defender.Exclusions?.Take(AvArea.MaxExclusions).ToList(), Values = (av.Defender.Values ?? new Dictionary<string, string>()).Where(v => DefenderSettings.Find(v.Key) is not null).ToDictionary(v => v.Key, v => v.Value) },
                }),
                AgentActions.HyperVDetails => Write(Read<Dictionary<string, VmDetailDto>>(json)),
                AgentActions.ProxmoxDetails => Write(Read<Dictionary<string, PveDetailDto>>(json)),
                AgentActions.ProxmoxAllSnapshots => Write(Read<Dictionary<string, List<PveSnapshotDto>>>(json)),
                AgentActions.DockerDetails => Write(Read<Dictionary<string, ContainerDetailDto>>(json)),
                AdKinds.Base => Write(Read<AdBaseDto>(json)),
                AdKinds.Objects => Packed.Read<AdObjectsDto>(json, AdKinds.MaxPlain, CleanTextConverter.Web) is { } objects && ActiveDirectory.AdTree.Sound(objects) ? Write(objects) : null,
                AdKinds.Replication => Write(Read<AdReplicationDto>(json) is var r ? r with { Links = r.Links.Take(5000).ToList() } : null),
                AdKinds.Policies => Write(Read<AdPoliciesDto>(json) is var p ? p with { Items = p.Items.Take(5000).ToList() } : null),
                AdKinds.Deleted => Write(Read<AdDeletedDto>(json) is var b ? b with { Items = b.Items.Take(5000).ToList() } : null),
                AdKinds.GpoResult => Write(Read<GpoResultDto>(json) is var g ? g with { Items = g.Items.Take(2000).ToList() } : null),
                AdKinds.Entra => Write(Read<EntraSyncDto>(json)),
                _ when ServerServices.OfKind(kind) is { } service => ServerRoles.Services.ServiceStore.Normalize(service, json),
                _ => SystemAreas.Find(kind) is { } area ? AreaRows.Normalize(area, json) : null,
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Der Agent sucht nach seinem Start zum ersten Mal und kennt noch keine Paketverwaltung. Gespeichert verdrängte so eine leere Antwort den letzten
    /// bekannten Stand, und offline sähe es aus, als hätte das Gerät keine.
    /// </summary>
    internal static bool StillSearching(string kind, string json)
        => kind == AgentActions.Updates && Read<UpdateStateDto>(json) is { Job: not null, ScannedUtc: null, Managers: null or { Count: 0 } };

    /// <summary>Bereiche, die das Gerät nicht lesen konnte, für <see cref="AgentEntity.InventoryErrorsJson"/>; null = alles gelesen.</summary>
    public static string? Errors(IReadOnlyDictionary<string, string>? errors)
        => errors?.Where(e => e.Key.Length <= 32).Take(100).ToDictionary(e => CleanText.Of(e.Key)!, e => CleanText.Of(e.Value) is { } text ? text.Length > 400 ? text[..400] : text : "") is { Count: > 0 } known ? Write(known) : null;

    public static IReadOnlyDictionary<string, string> ParseErrors(string? json)
    {
        try { return json is null ? new Dictionary<string, string>() : Read<Dictionary<string, string>>(json); }
        catch (JsonException) { return new Dictionary<string, string>(); }
    }

    public static async Task SaveAsync(BastionDbContext db, Guid agentId, string kind, string json, DateTimeOffset at, CancellationToken ct = default, bool agentUpdated = false)
    {
        var agent = db.Agents.Where(a => a.Id == agentId);
        // Der Stand weicht jetzt womöglich vom letzten Inventar ab, also beim nächsten wieder ganz schicken lassen.
        await db.Database.ExecuteSqlAsync($"UPDATE agents SET inventory_sums_json = inventory_sums_json - {kind} WHERE id = {agentId} AND jsonb_exists(inventory_sums_json, {kind})", ct);
        await db.Database.ExecuteSqlAsync($"UPDATE agents SET inventory_errors_json = inventory_errors_json - {kind} WHERE id = {agentId} AND jsonb_exists(inventory_errors_json, {kind})", ct);
        switch (kind)
        {
            case AgentActions.Software:
                await DeviceChanges.ReplaceAsync(db, agentId, "software_json", () => agent.ExecuteUpdateAsync(s => s.SetProperty(a => a.SoftwareJson, json).SetProperty(a => a.SoftwareUtc, at), ct),
                    Read<List<SoftwareDto>>(json), DeviceChanges.CompareSoftware, agentUpdated, at, ct);
                break;
            case AgentActions.Services:
                await agent.ExecuteUpdateAsync(s => s.SetProperty(a => a.ServicesJson, json).SetProperty(a => a.ServicesUtc, at), ct);
                break;
            case AgentActions.LocalUsers:
                await DeviceChanges.ReplaceAsync(db, agentId, "users_json", () => agent.ExecuteUpdateAsync(s => s.SetProperty(a => a.UsersJson, json).SetProperty(a => a.UsersUtc, at), ct),
                    Read<LocalUsersDto>(json), DeviceChanges.CompareUsers, agentUpdated, at, ct);
                break;
            case AgentActions.Roles:
                await agent.ExecuteUpdateAsync(s => s.SetProperty(a => a.RolesJson, json).SetProperty(a => a.RolesUtc, at), ct);
                break;
            default:
                if (ServerServices.OfKind(kind) is not null) json = ServerRoles.Services.ServiceStore.Keep(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct), json);
                if (kind == BackupAreas.Runs) json = AreaRows.KeepRuns(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct), json, at);
                // In einem Befehl, weil Inventar und Live-Abfrage gleichzeitig schreiben können.
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO agent_snapshots (agent_id, kind, data_json, at_utc) VALUES ({agentId}, {kind}, {json}::jsonb, {at})
                    ON CONFLICT (agent_id, kind) DO UPDATE SET data_json = excluded.data_json, at_utc = excluded.at_utc
                    """, ct);
                break;
        }
    }

    /// <summary>Unter diesem Namen steht an live geholten Einzelheiten, von wann sie sind. Die übrigen im selben Bereich sind so alt wie das Inventar.</summary>
    private const string EntryAt = "$at";

    /// <summary>
    /// Live geholte Einzelheiten zu einer VM oder einem Container ersetzen im gespeicherten Stand nur diesen Eintrag (ab 0.106.0). Die Prüfsumme des Bereichs bleibt:
    /// Ältere Agents hielten sonst beim nächsten Inventar ihren bis zu sechs Stunden alten Stand dagegen.
    /// </summary>
    /// <returns>false = die Antwort ist unlesbar, gespeichert ist nichts.</returns>
    public static async Task<bool> SaveEntryAsync(BastionDbContext db, Guid agentId, string kind, string id, string? output, DateTimeOffset at, CancellationToken ct = default)
    {
        if (Entry(kind, id, output, at) is not { Length: <= MaxChars } entry) return false;
        var known = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        // Hyper-V schreibt seine Kennungen mal groß, mal klein. Es bleibt bei der Schreibweise aus dem Inventar.
        if (FindEntry(known, id) is { Key: var same } && same != id) entry = Entry(kind, same, output, at)!;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO agent_snapshots (agent_id, kind, data_json, at_utc) VALUES ({agentId}, {kind}, {entry}::jsonb, {at})
            ON CONFLICT (agent_id, kind) DO UPDATE SET data_json = agent_snapshots.data_json || excluded.data_json
            """, ct);
        return true;
    }

    internal static string? Entry(string kind, string id, string? output, DateTimeOffset at)
    {
        try
        {
            if (string.IsNullOrEmpty(output) || Normalize(kind, new JsonObject { [id] = JsonNode.Parse(output) }.ToJsonString()) is not { } json || JsonNode.Parse(json) is not JsonObject { Count: 1 } all) return null;
            if (all[id] is null) return null;
            if (all[id] is JsonObject one) one[EntryAt] = at.ToString("O");
            return all.ToJsonString(JsonSerializerOptions.Web);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Ein Eintrag aus den gespeicherten Einzelheiten, dazu sein eigener Zeitpunkt, wenn er live geholt wurde.</summary>
    internal static (string Key, JsonNode Data, DateTimeOffset? At)? FindEntry(string? json, string id)
    {
        if (json is null || (JsonNode.Parse(json) as JsonObject)?.FirstOrDefault(p => string.Equals(p.Key, id, StringComparison.OrdinalIgnoreCase)) is not { Value: { } found, Key: var key }) return null;
        var data = found.DeepClone();
        DateTimeOffset? at = data is JsonObject one && one[EntryAt] is JsonValue text && DateTimeOffset.TryParse(text.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var time) ? time : null;
        (data as JsonObject)?.Remove(EntryAt);
        return (key, data, at);
    }

    public static async Task<(string? Json, DateTimeOffset? At)> LoadAsync(BastionDbContext db, AgentEntity agent, string kind, CancellationToken ct)
    {
        switch (kind)
        {
            case AgentActions.Software: return (agent.SoftwareJson, agent.SoftwareUtc);
            case AgentActions.Services: return (agent.ServicesJson, agent.ServicesUtc);
            case AgentActions.LocalUsers: return (agent.UsersJson, agent.UsersUtc);
            case AgentActions.Roles: return (agent.RolesJson, agent.RolesUtc);
        }
        var row = await db.AgentSnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agent.Id && s.Kind == kind, ct);
        return (row?.DataJson, row?.AtUtc);
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, CleanTextConverter.Web) ?? throw new JsonException();
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static string List<T>(string json, int max) => Write(Read<List<T>>(json).Take(max));
}
