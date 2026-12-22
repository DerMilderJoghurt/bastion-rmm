using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>Baut das signierte Angebot, wenn für einen Agent eine neuere Version freigegeben ist oder er sie testen soll.</summary>
public sealed class AgentUpdateOffers(
    AgentReleases releases,
    UpdateSigningKey signingKey,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    IOptions<BastionOptions> options)
{
    public UpdateOfferDto? For(Guid agentId, string? agentVersion, string? runtimeIdentifier, bool now = false)
    {
        if (!options.Value.AgentAutoUpdate || !signingKey.IsLoaded) return null;
        var platform = AgentPackageCatalog.FindPlatform(runtimeIdentifier);
        if (platform is null || releases.PendingFor(agentId, agentVersion, platform.Rid) is null) return null;
        var release = releases.For(agentId, platform.Rid)!;
        if (releases.Package(release, platform) is not { } package) return null;
        releases.Offered(agentId, release);
        return new UpdateOfferDto(release.Version, platform.Rid, package.Sha256, package.SizeBytes, signingKey.Sign(platform.Rid, release.Version, package.Sha256), now);
    }

    /// <summary>Bietet einem verbundenen Gerät sein Update sofort an, auch wenn ein früherer Versuch gescheitert ist.</summary>
    public async Task<bool> PushAsync(AgentEntity agent)
    {
        if (!tracker.IsConnected(agent.Id) || For(agent.Id, agent.AgentVersion, AgentPackageCatalog.RidOf(agent), now: true) is not { } offer) return false;
        await hub.Clients.Group(AgentHub.GroupFor(agent.Id)).OfferUpdate(offer);
        return true;
    }

    /// <summary>Nach der Freigabe nacheinander, damit nicht alle Geräte im selben Moment laden. Wer offline ist, bekommt das Angebot beim nächsten Verbinden.</summary>
    public void PushInBackground(IReadOnlyList<AgentEntity> agents, ILogger logger) => _ = Task.Run(async () =>
    {
        foreach (var agent in agents)
        {
            try { if (await PushAsync(agent)) await Task.Delay(500); }
            catch (Exception ex) { logger.LogWarning("Agent-Update für {AgentId} nicht angeboten: {Message}", agent.Id, ex.Message); }
        }
    });
}
