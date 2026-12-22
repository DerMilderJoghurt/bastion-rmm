using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>Ist auf dem PC des Technikers ein Agent, baut der die Verbindung auf und das Zusatzprogramm muss nicht installiert werden.</summary>
public sealed class ConnectLauncher(AgentActionService actions, AgentToolCatalog tools, IHubContext<AgentHub, IAgentHubClient> hub,
    IServiceScopeFactory scopes, ILogger<ConnectLauncher> logger)
{
    /// <summary>Server scheiden aus: Dort arbeiten mehrere Personen, das VPN gälte für alle.</summary>
    public static bool CanBeOwnComputer(AgentEntity a)
        => a is { OsPlatform: "windows", Architecture: "x64" } && a.EffectiveDeviceType != "Server" && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.ConnectMinVersion);

    public async Task OfferToolAsync(Guid agentId)
    {
        if (tools.Offer(AgentToolCatalog.Connect, "win-x64") is { } offer)
            await hub.Clients.Group(AgentHub.GroupFor(agentId)).OfferTools([offer]);
    }

    /// <summary>Läuft im Hintergrund weiter, die Seite fragt den Stand der Verbindung ab.</summary>
    public void Start(ConnectSession session, Guid computer) => _ = Task.Run(async () =>
    {
        try
        {
            await OfferToolAsync(computer);
            var args = new Dictionary<string, string> { ["userId"] = session.UserId.ToString(), ["mode"] = session.Mode, ["ticket"] = session.Ticket };
            var result = await actions.RunAsync(computer, AgentActions.ConnectOpen, args, session.UserName, CancellationToken.None);
            if (result.Ok) return;
            if (result.Output == OwnComputerResults.NotLinked)
            {
                // Agent neu installiert: Die Zustimmung auf dem PC ist weg, also auch hier.
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BastionDbContext>().UserComputers
                    .Where(c => c.UserId == session.UserId && c.AgentId == computer).ExecuteDeleteAsync();
            }
            session.Finish("error", result.Message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Verbindung {Session} ließ sich auf {Computer} nicht starten", session.Id, computer);
            session.Finish("error", "Dein PC konnte die Verbindung nicht starten.");
        }
    });
}
