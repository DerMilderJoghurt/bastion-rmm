using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Agents;

public static class InventoryRequests
{
    /// <summary>Fordert ein neues Inventar an und merkt sich, dass es läuft (Anzeige „Läuft“ am Gerät; ab 0.58.0).</summary>
    public static Task RequestInventoryAsync(this IHubContext<AgentHub, IAgentHubClient> hub, AgentConnectionTracker tracker, Guid agentId)
    {
        if (tracker.IsConnected(agentId)) tracker.InventoryStarted(agentId, DateTimeOffset.UtcNow);
        return hub.Clients.Group(AgentHub.GroupFor(agentId)).RequestInventory();
    }
}
