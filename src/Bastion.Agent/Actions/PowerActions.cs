using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Energieeinstellungen ändern (ab 0.79.0).</summary>
internal static class PowerActions
{
    public static AgentActionResult Run(string op, string data)
    {
        if (op != "save") return new(false, "Diese Aktion kennt der Agent nicht.");
        var order = JsonSerializer.Deserialize<PowerOrder>(data, JsonSerializerOptions.Web) ?? throw new JsonException();
        if (PowerRules.Error(order) is { } error) return new(false, error);
        var missing = PowerSettings.Write(order);
        return new(true, missing.Count == 0 ? "Energieeinstellungen gespeichert." : $"Gespeichert. Auf diesem Gerät nicht möglich: {PowerSettings.Names(missing)}.");
    }
}
