using Bastion.Server.Auth;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Agents;

/// <summary>
/// Probeverbindung einer neuen Agent-Version (ab 0.59.0). Bewusst ein eigener Hub: Sie zählt nicht als Verbindung des Geräts
/// und bekommt keine Aufträge, die laufende Version bleibt zuständig.
/// </summary>
[Authorize(AuthenticationSchemes = AgentAuthenticationHandler.SchemeName)]
public sealed class AgentTrialHub(UpdateSigningKey key, ILogger<AgentTrialHub> logger) : Hub, IAgentTrialHubServer
{
    public Task<string> Check(string version)
    {
        logger.LogInformation("Agent {AgentId}: Probeverbindung mit Version {Version} steht",
            Context.User!.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value, UpdateSignature.IsValidVersion(version) ? version : "?");
        return Task.FromResult(key.PublicKeyBase64);
    }
}
