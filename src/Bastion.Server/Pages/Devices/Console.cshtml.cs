using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>
/// VM-Konsole einer Proxmox-VM (QEMU) im eigenen Fenster (ab 0.22.0). Der Agent öffnet per vncproxy einen VNC-Zugang,
/// der Browser zeigt ihn mit noVNC. POST startet eine neue Sitzung.
/// </summary>
public sealed partial class ConsoleModel(
    BastionDbContext db,
    RemoteSessionStore sessions,
    UserAccess userAccess,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    RemoteGate gate,
    AuditLog audit) : PageModel
{
    [GeneratedRegex(@"^qemu/(\d{1,9})$")] private static partial Regex GuestPattern();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]{0,62}$")] private static partial Regex NodePattern();

    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    public string GuestName { get; private set; } = "";
    public string VmId { get; private set; } = "";

    private async Task<(AgentEntity? Agent, IActionResult? Denied)> AuthorizeAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return (null, NotFound());
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return (null, NotFound());
        if (!access.Has(Permissions.ProxmoxConsole, agent.Site?.CustomerId)) return (null, Forbid());
        return await gate.RefuseAsync(this, agent, Permissions.ProxmoxConsole, ct) is { } locked ? (null, locked) : (agent, null);
    }

    private static string Clip(string? s) => (s ?? "").Trim() is var t && t.Length > 80 ? t[..80] : (s ?? "").Trim();

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, string? guest, string? node, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct);
        if (agent is null) return denied!;
        var s = sessions.Find(session);
        var m = GuestPattern().Match(guest ?? "");
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.Kind != RemoteChannelKinds.Console || s.UserId is { } owner && owner != userAccess.UserId
            || !m.Success || s.Option != $"{node}:{m.Groups[1].Value}")
        {
            // Neu laden (F5): neue Sitzung für dieselbe VM.
            var fields = new List<(string, string)> { ("guest", guest ?? ""), ("node", node ?? ""), ("name", Clip(name)) };
            return Partial("_Reconnect", new Shared.ReconnectView($"Konsole · {agent.Hostname}", Url.Page("Console", new { id })!, fields));
        }
        Device = agent;
        SessionId = s.Id;
        VmId = m.Groups[1].Value;
        GuestName = Clip(name);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, string? guest, string? node, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync("proxmox.console", agent, Clip(name), ct, "Das Gerät ist offline.");
            return Shared.OfflineView.Result(this, "Konsole", agent.Hostname, id, Url.Page("Console", new { id })!,
                ("guest", guest), ("node", node), ("name", Clip(name)));
        }
        var m = GuestPattern().Match(guest ?? "");
        if (!m.Success || node is null || !NodePattern().IsMatch(node)) return BadRequest();
        var user = User.Identity?.Name ?? "unbekannt";
        var option = $"{node}:{m.Groups[1].Value}";
        var session = sessions.Create(id, user, userAccess.UserId, kind: RemoteChannelKinds.Console, deviceName: agent.Hostname, option: option);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Console, user, option));
        await audit.WriteAsync("proxmox.console", agent, $"VM {m.Groups[1].Value}" + (Clip(name).Length > 0 ? $" ({Clip(name)})" : ""), ct);
        return RedirectToPage(new { id, session = session.Id, guest, node, name = Clip(name) });
    }
}
