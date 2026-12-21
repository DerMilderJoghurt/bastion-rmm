using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Hub, zu dem jeder Agent eine dauerhafte ausgehende Verbindung hält.</summary>
[Authorize(AuthenticationSchemes = AgentAuthenticationHandler.SchemeName)]
public sealed class AgentHub(
    BastionDbContext db,
    AgentConnectionTracker tracker,
    UpdateSigningKey updateKey,
    AgentUpdateOffers updateOffers,
    ILogger<AgentHub> logger) : Hub<IAgentHubClient>, IAgentHubServer
{
    private const int MaxText = 255;

    private Guid AgentId => Guid.Parse(Context.User!.FindFirst(AgentAuthenticationHandler.AgentIdClaim)!.Value);

    /// <summary>Gruppenname, über den der Server später gezielt einen Agent anspricht.</summary>
    public static string GroupFor(Guid agentId) => $"agent:{agentId:N}";

    public override async Task OnConnectedAsync()
    {
        var id = AgentId;
        tracker.Connected(id, Context);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(id));

        var ip = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.LastSeenUtc, DateTimeOffset.UtcNow)
            .SetProperty(a => a.LastRemoteIp, ip));

        logger.LogInformation("Agent {AgentId} verbunden von {Ip}", id, ip);
        await Clients.Caller.ServerInfo(new ServerInfoDto(AppInfo.Version, updateKey.PublicKeyBase64));

        // Gerät wurde zum Entfernen vorgemerkt, während es offline war: jetzt deinstallieren.
        if (await db.Agents.AnyAsync(a => a.Id == id && a.RemovalRequestedUtc != null))
        {
            logger.LogInformation("Agent {AgentId} ist zum Entfernen vorgemerkt, sende Deinstallationsauftrag", id);
            await Clients.Caller.Uninstall();
        }
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var id = AgentId;
        tracker.Disconnected(id, Context.ConnectionId);
        logger.LogInformation("Agent {AgentId} getrennt", id);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task Heartbeat(HeartbeatDto heartbeat)
    {
        var id = AgentId;
        await db.Agents.Where(a => a.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, DateTimeOffset.UtcNow));
    }

    public async Task ReportInventory(InventoryDto inventory)
    {
        var id = AgentId;
        var now = DateTimeOffset.UtcNow;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.Hostname, Clip(inventory.Hostname))
            .SetProperty(a => a.OsPlatform, Clip(inventory.OsPlatform, 32))
            .SetProperty(a => a.OsDescription, Clip(inventory.OsDescription))
            .SetProperty(a => a.OsVersion, Clip(inventory.OsVersion, 64))
            .SetProperty(a => a.Architecture, Clip(inventory.Architecture, 32))
            .SetProperty(a => a.CpuModel, Clip(inventory.CpuModel))
            .SetProperty(a => a.CpuCores, Math.Max(0, inventory.CpuCores))
            .SetProperty(a => a.TotalMemoryBytes, Math.Max(0, inventory.TotalMemoryBytes))
            .SetProperty(a => a.AgentVersion, Clip(inventory.AgentVersion, 64))
            .SetProperty(a => a.LastInventoryUtc, now)
            .SetProperty(a => a.LastSeenUtc, now));

        var offer = updateOffers.For(inventory.AgentVersion, inventory.RuntimeIdentifier);
        if (offer is not null)
        {
            logger.LogInformation("Agent {AgentId}: Update von {Old} auf {New} angeboten", id, inventory.AgentVersion, offer.Version);
            await Clients.Caller.OfferUpdate(offer);
        }
    }

    public async Task ConfirmUninstall()
    {
        var id = AgentId;
        // Nur löschen, wenn das Entfernen wirklich angefordert war.
        var deleted = await db.Agents.Where(a => a.Id == id && a.RemovalRequestedUtc != null).ExecuteDeleteAsync();
        if (deleted > 0)
            logger.LogInformation("Agent {AgentId} deinstalliert sich, Gerät entfernt", id);
    }

    private static string Clip(string? value, int max = MaxText)
        => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];
}
