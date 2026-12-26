using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Agents;

public static class InventoryRequests
{
    /// <summary>Fordert ein neues Inventar an. Am Gerät steht „Angefordert“, bis der Agent den Beginn meldet, dann „Läuft“ (ab 0.84.3).</summary>
    public static Task RequestInventoryAsync(this IHubContext<AgentHub, IAgentHubClient> hub, AgentConnectionTracker tracker, Guid agentId)
    {
        if (tracker.IsConnected(agentId)) tracker.InventoryRequested(agentId, DateTimeOffset.UtcNow);
        return hub.Clients.Group(AgentHub.GroupFor(agentId)).RequestInventory();
    }
}
