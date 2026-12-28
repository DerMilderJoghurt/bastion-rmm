using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Pages.Devices;

/// <summary>„URL im Agentennetz öffnen“: Ziel eingeben, Tunnel über den Agent aufbauen, Gerät im eingebetteten Rahmen zeigen.</summary>
public sealed class TunnelModel(
    BastionDbContext db,
    UserAccess userAccess,
    AgentActionService actions,
    RemoteSessionStore sessions,
    TunnelStore tunnels,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    AuditLog audit) : DeviceToolPage(db, userAccess, actions)
{
    public TunnelSession? Tunnel { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Schon offene Tunnel zu diesem Gerät, z. B. in eigenen Tabs.</summary>
    public IReadOnlyList<TunnelSession> Open => tunnels.ForUser(Access.UserId, Device.Id);
    public string Address { get; private set; } = "";
    public bool Online { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, string? t, string? url, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteTunnel, ct) is { } denied) return denied;
        Online = tracker.IsConnected(id);
        Address = url ?? "";
        if (!string.IsNullOrEmpty(t))
        {
            var tunnel = tunnels.Find(t);
            if (tunnel is null || tunnel.AgentId != id || tunnel.UserId != Access.UserId)
            {
                Error = "Der Tunnel ist abgelaufen. Bitte neu öffnen.";
                return Page();
            }
            Tunnel = tunnel;
            Address = tunnel.Target.ToString();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, string? url, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteTunnel, ct) is { } denied) return denied;
        Online = tracker.IsConnected(id);
        Address = url?.Trim() ?? "";
        var target = RemoteTunnelProtocol.NormalizeTarget(url);
        if (target is null)
        {
            Error = "Bitte eine Adresse wie http://192.0.2.10 oder https://drucker.local:8443 eingeben.";
            return Page();
        }
        if (await Gate.DenyTargetAsync(Device, target.Host, ct, RemoteFunctions.Web) is { } locked) { Error = locked; return Page(); }
        if (!Online)
        {
            Error = "Das Gerät ist offline.";
            await audit.WriteAsync("tunnel.open", Device, target.ToString(), ct, Error);
            return Page();
        }
        var name = User.Identity?.Name ?? "unbekannt";
        var relay = sessions.Create(id, name, Access.UserId, kind: RemoteChannelKinds.Tunnel, deviceName: Device.Hostname);
        var tunnel = tunnels.Create(relay.Id, id, Access.UserId, name, Device.Hostname, target);
        tunnel.LockedHosts = await Gate.LockedHostsAsync(Device, RemoteFunctions.Web, ct);
        // Der Agent bekommt nur Schema, Host und Port; der Pfad kommt mit der ersten Anfrage.
        var origin = target.GetLeftPart(UriPartial.Authority);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(relay.Id, RemoteChannelKinds.Tunnel, name, origin));
        await audit.WriteAsync("tunnel.open", Device, target.ToString(), ct);
        return RedirectToPage(new { id, t = tunnel.Token, path = target.PathAndQuery + target.Fragment });
    }

    public async Task<IActionResult> OnPostCloseAsync(Guid id, string? t, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, Permissions.RemoteTunnel, ct) is { } denied) return denied;
        if (t is not null && tunnels.Find(t) is { } tunnel && tunnel.UserId == Access.UserId) tunnels.Close(tunnel);
        return new NoContentResult();
    }
}
