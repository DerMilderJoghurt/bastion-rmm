using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Ob BitLocker auf einem Gerät überhaupt in Frage kommt (ab 0.68.8). Nur dann steht es im Menü. Fehlt es der Windows-Ausgabe (Home) oder
/// einem Server das Feature, ist der Punkt weg. Im Zweifel bleibt er, und immer, wenn es einen Schlüssel oder ein verschlüsseltes Laufwerk
/// gibt: Auch Windows Home verschlüsselt neue Geräte zum Teil von selbst.
/// </summary>
public static class BitLockerSupport
{
    /// <summary>Geräte mit gespeichertem Schlüssel oder verschlüsseltem Laufwerk.</summary>
    public static async Task<HashSet<Guid>> UsedAsync(BastionDbContext db, CancellationToken ct, Guid? only = null)
        => [.. await db.BitLockerKeys.Where(k => (only == null || k.AgentId == only) && (k.Secret != null || k.Current && (k.State != null ? k.State != BitLockerStates.Off : k.Protected != false)))
            .Select(k => k.AgentId).Distinct().ToListAsync(ct)];

    public static bool Possible(AgentEntity agent, IReadOnlySet<Guid> used)
    {
        if (agent.OsPlatform != "windows") return false;
        if (used.Contains(agent.Id) || !IsHome(agent.OsDescription) && !(IsServer(agent.OsDescription) && FeatureMissing(agent.RolesJson))) return true;
        // Noch kein Stand vom Gerät, dann lieber zeigen.
        return HealthStore.Parse(agent.HealthJson)?.Security?.BitLocker != false;
    }

    internal static bool IsHome(string? os) => os?.Split(' ').Contains("Home", StringComparer.OrdinalIgnoreCase) == true;

    private static bool IsServer(string? os) => os?.Contains("Server", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Die Liste nennt nur installierte Rollen und Features. Ohne Liste ist nichts bekannt.</summary>
    private static bool FeatureMissing(string? rolesJson)
    {
        if (string.IsNullOrEmpty(rolesJson)) return false;
        try { return JsonSerializer.Deserialize<List<RoleDto>>(rolesJson, JsonSerializerOptions.Web) is { Count: > 0 } roles && roles.All(r => !string.Equals(r.Name, "BitLocker", StringComparison.OrdinalIgnoreCase)); }
        catch (JsonException) { return false; }
    }
}
