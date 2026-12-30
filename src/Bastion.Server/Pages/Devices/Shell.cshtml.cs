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

/// <summary>Was die Leiste eines Terminals anbietet, siehe <c>_ShellRecord.cshtml</c>.</summary>
public sealed record CaptureRights(bool Screenshot, bool Record);

/// <summary>Remote-Shell im eigenen Fenster. POST startet eine neue Sitzung (auch beim Wechsel der Shell).</summary>
public sealed class ShellModel(
    BastionDbContext db,
    RemoteSessionStore sessions,
    UserAccess userAccess,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    RemoteGate gate,
    AuditLog audit) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    public string Shell { get; private set; } = "";
    public bool Windows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);

    public static readonly string[] WindowsShells = ["powershell", "cmd", "pwsh"];
    public static readonly string[] UnixShells = ["bash", "sh"];

    /// <summary>Proxmox-Container (LXC), der betreten wird (Konsole), sonst null = Shell auf dem Gerät.</summary>
    public uint? Container { get; private set; }

    /// <summary>Für die Container-Konsole reicht „Proxmox-Konsole öffnen“; eine Shell auf dem Host braucht „Remote-Shell“.</summary>
    private async Task<(AgentEntity? Agent, IActionResult? Denied)> AuthorizeAsync(Guid id, CancellationToken ct, bool container = false)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return (null, NotFound());
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return (null, NotFound());
        var permission = container ? Permissions.ProxmoxConsole : Permissions.RemoteShell;
        if (!access.Has(permission, agent.Site?.CustomerId)) return (null, Forbid());
        return await gate.RefuseAsync(this, agent, permission, ct) is { } locked ? (null, locked) : (agent, null);
    }

    /// <summary>KI-Befehle zum Einfügen anbieten (ab 0.96.0).</summary>
    public bool CanCommands { get; private set; }

    /// <summary>Screenshot und Aufzeichnung (ab 0.113.0), dieselben Rechte wie in der Fernwartung.</summary>
    public bool CanScreenshot { get; private set; }
    public bool CanRecord { get; private set; }

    /// <summary>Windows: als angemeldeter Benutzer dieser Sitzung statt als SYSTEM.</summary>
    public uint? UserSession { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, string? shell, uint? user, uint? ct2, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct, ct2 is > 0);
        if (agent is null) return denied!;
        var s = sessions.Find(session);
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.Kind != RemoteChannelKinds.Shell || s.UserId is { } owner && owner != userAccess.UserId)
        {
            // Neu laden (F5): gleiche Shell im selben Fenster neu starten.
            var fields = new List<(string, string)>();
            if (!string.IsNullOrEmpty(shell)) fields.Add(("shell", shell));
            if (user is > 0) fields.Add(("user", user.Value.ToString()));
            if (ct2 is > 0) fields.Add(("ct2", ct2.Value.ToString()));
            return Partial("_Reconnect", new Shared.ReconnectView($"Remote-Shell · {agent.Hostname}", Url.Page("Shell", new { id })!, fields));
        }
        Device = agent;
        SessionId = s.Id;
        Shell = shell ?? "";
        UserSession = user is > 0 ? user : null;
        Container = ct2 is > 0 ? ct2 : null;
        var rights = await userAccess.GetAsync(ct);
        (CanScreenshot, CanRecord) = (rights.Has(Permissions.RemoteScreenshot, agent.Site?.CustomerId), rights.Has(Permissions.RemoteRecord, agent.Site?.CustomerId));
        CanCommands = Container is null && rights.Has(Permissions.CommandsRunStart, agent.Site?.CustomerId);
        // Sitzung gehört zu genau einem Ziel: Container-Konsole nicht als Host-Shell weiterverwenden und umgekehrt.
        var isContainer = s.Option?.StartsWith("pct:", StringComparison.Ordinal) == true;
        if (Container is { } c ? s.Option != $"pct:{c}" : isContainer) return NotFound();
        return Page();
    }

    /// <summary>Hält einen Screenshot im Protokoll fest. Das Bild selbst bleibt im Browser.</summary>
    public Task<IActionResult> OnPostScreenshotAsync(Guid id, Guid session, bool file, CancellationToken ct) => ShellCapture.ScreenshotAsync(db, sessions, userAccess, audit, id, session, file, ct);

    /// <summary>Anfang und Ende einer Aufzeichnung. Erst nach der Antwort nimmt der Browser auf.</summary>
    public Task<IActionResult> OnPostRecordAsync(Guid id, Guid session, bool on, CancellationToken ct) => ShellCapture.RecordAsync(db, sessions, userAccess, audit, id, session, on, ct);

    public async Task<IActionResult> OnPostAsync(Guid id, string? shell, uint? user, uint? ct2, string? name, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, ct, ct2 is > 0);
        if (agent is null) return denied!;
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync(ct2 is > 0 ? "proxmox.console" : "shell.start", agent, ct2 is > 0 ? $"Container {ct2}" : shell ?? "", ct, "Das Gerät ist offline.");
            return Shared.OfflineView.Result(this, "Remote-Shell", agent.Hostname, id, Url.Page("Shell", new { id })!,
                ("shell", shell), ("user", user?.ToString()), ("ct2", ct2?.ToString()), ("name", name));
        }
        Device = agent;
        if (ct2 is > 0)
        {
            // Proxmox-Container betreten (pct enter), ab 0.22.0.
            if (Windows) return BadRequest();
            var who = User.Identity?.Name ?? "unbekannt";
            var cs = sessions.Create(id, who, userAccess.UserId, kind: RemoteChannelKinds.Shell, deviceName: agent.Hostname, option: $"pct:{ct2}");
            await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(cs.Id, RemoteChannelKinds.Shell, who, $"pct:{ct2}"));
            await audit.WriteAsync("proxmox.console", agent, $"Container {ct2}" + (string.IsNullOrWhiteSpace(name) ? "" : $" ({name.Trim()[..Math.Min(80, name.Trim().Length)]})"), ct);
            return RedirectToPage(new { id, session = cs.Id, ct2 });
        }
        var allowed = Windows ? WindowsShells : UnixShells;
        shell = shell is not null && allowed.Contains(shell) ? shell : allowed[0];
        if (!Windows || user is 0) user = null;
        name = User.Identity?.Name ?? "unbekannt";
        var option = user is { } u ? $"{shell}@{u}" : shell;
        var session = sessions.Create(id, name, userAccess.UserId, kind: RemoteChannelKinds.Shell, deviceName: agent.Hostname, option: option);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Shell, name, option));
        await audit.WriteAsync("shell.start", agent, user is { } us ? $"{shell}, als Benutzer in Sitzung {us}" : Windows ? $"{shell}, als SYSTEM" : shell, ct);
        return RedirectToPage(new { id, session = session.Id, shell, user });
    }
}
