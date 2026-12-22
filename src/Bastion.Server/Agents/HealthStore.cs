using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Lesen und Schreiben von <c>agents.health_json</c>.</summary>
public static class HealthStore
{
    public static string Serialize(AgentHealthDto health) => JsonSerializer.Serialize(health);

    public static AgentHealthDto? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<AgentHealthDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }
}
