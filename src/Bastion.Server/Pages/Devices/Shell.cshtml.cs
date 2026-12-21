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

/// <summary>Remote-Shell im eigenen Fenster. POST startet eine neue Sitzung (auch beim Wechsel der Shell).</summary>
public sealed class ShellModel(
    BastionDbContext db,
    RemoteSessionStore sessions,
    UserAccess userAccess,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    AuditLog audit) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    public string Shell { get; private set; } = "";
    public bool Windows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);

    public static readonly string[] WindowsShells = ["powershell", "cmd"];
    public static readonly string[] UnixShells = ["bash", "sh"];

    private async Task<(AgentEntity? Agent, IActionResult? Denied)> AuthorizeAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return (null, NotFound());
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return (null, NotFound());
        if (!access.Has(Permissions.RemoteShell, agent.Site?.CustomerId)) return (null, Forbid());
        return (agent, null);
    }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, string? shell, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct);
        if (agent is null) return denied!;
        var s = sessions.Find(session);
        if (s is null || s.AgentId != id || s.Kind != RemoteChannelKinds.Shell || s.UserId is { } owner && owner != userAccess.UserId)
            return RedirectToPage("Details", new { id });
        Device = agent;
        SessionId = s.Id;
        Shell = shell ?? "";
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, string? shell, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(id))
        {
            TempData["ActionError"] = "Das Gerät ist offline.";
            return RedirectToPage("Details", new { id });
        }
        Device = agent;
        var allowed = Windows ? WindowsShells : UnixShells;
        shell = shell is not null && allowed.Contains(shell) ? shell : allowed[0];
        var user = User.Identity?.Name ?? "unbekannt";
        var session = sessions.Create(id, user, userAccess.UserId, kind: RemoteChannelKinds.Shell, deviceName: agent.Hostname);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Shell, user, shell));
        await audit.WriteAsync("shell.start", agent.Hostname, shell, ct);
        return RedirectToPage(new { id, session = session.Id, shell });
    }
}
