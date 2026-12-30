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

public sealed class RemoteModel(
    BastionDbContext db,
    RemoteSessionStore sessions,
    UserAccess access,
    AgentConnectionTracker tracker,
    IHubContext<AgentHub, IAgentHubClient> hub,
    AuditLog audit,
    RemoteGate gate,
    Microsoft.Extensions.Options.IOptions<BastionOptions> options) : PageModel
{
    /// <summary>Adresse, unter der „Bastion Connect“ diesen Server kennt.</summary>
    public string ServerUrl => ConnectEndpoints.ServerUrl(HttpContext, options.Value);
    public bool ViewOnly { get; private set; }
    /// <summary>„Desktop entschlacken“ ist durch eine Regel gesperrt.</summary>
    public bool NoDeclutter { get; private set; }

    public bool CanInputLock { get; private set; }
    public bool CanScreenshot { get; private set; }
    /// <summary>Aufnehmen geht erst, wenn der Agent den Hinweis am Gerät zeigen kann.</summary>
    public bool CanRecord { get; private set; }
    /// <summary>Ende-zu-Ende verschlüsselt, siehe remote-seal.js.</summary>
    public bool Sealed { get; private set; }

    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    /// <summary>Über „Konsole“ einer Hyper-V-VM geöffnet (ab 0.76.1). Dann tippt Strg+V die Zwischenablage, denn vmconnect kennt sonst kein Einfügen.</summary>
    public bool VmConsole { get; private set; }
    /// <summary>Monitor, den dieses Fenster zeigen soll (eigenes Fenster pro Monitor), sonst null.</summary>
    public int? Monitor { get; private set; }
    /// <summary>Einstellungen aus dem Profil, leer = noch nie geändert.</summary>
    public string PrefsJson { get; private set; } = "";
    public bool CanFiles { get; private set; }
    public bool CanEditFiles { get; private set; }
    /// <summary>Kennt der Agent ganze Ordner beim Hochladen?</summary>
    public bool Folders => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.FolderUploadMinVersion);
    public string? FoldersHint => Folders ? null : $"Ganze Ordner brauchen mindestens Agent {AgentFeatures.FolderUploadMinVersion}.";
    public bool CanChat { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, int? monitor, bool vm, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        (Monitor, VmConsole) = (monitor is >= -1 and < 16 ? monitor : null, vm);

        // Abgelaufene, schon benutzte oder fremde Sitzung (z. B. F5 oder ein weiteres Monitor-Fenster): neu verbinden.
        var s = sessions.Find(session);
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.UserId is { } owner && owner != access.UserId)
            return Partial("_Reconnect", new Shared.ReconnectView($"Fernwartung · {agent.Hostname}",
                Url.Page("Details", "Remote", new { id })!, [.. Monitor is { } m ? [("monitor", m.ToString())] : Array.Empty<(string, string)>(), .. vm ? [("vm", "true")] : Array.Empty<(string, string)>()]));

        var rights = await access.GetAsync(ct);
        CanFiles = rights.Has(Permissions.FilesView, agent.Site?.CustomerId) && await gate.LockAsync(agent, RemoteFunctions.Files, ct) is null;
        CanEditFiles = rights.Has(Permissions.Any.FilesEdit, agent.Site?.CustomerId);
        CanChat = rights.Has(Permissions.ChatView, agent.Site?.CustomerId);
        Device = agent;
        SessionId = s.Id;
        (ViewOnly, NoDeclutter, CanInputLock, CanScreenshot, Sealed) = (s.ViewOnly, s.NoDeclutter, s.InputLock, s.Screenshot, s.Sealed);
        CanRecord = s.Record && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.RemoteSealMinVersion);
        PrefsJson = Recent.RemotePrefs.Parse(await db.Users.Where(u => u.Id == access.UserId).Select(u => u.RemotePrefsJson).FirstOrDefaultAsync(ct))?.ToJson() ?? "";
        return Page();
    }

    /// <summary>Hält ein Bildschirmfoto im Protokoll fest. Das Bild selbst bleibt im Browser.</summary>
    public async Task<IActionResult> OnPostScreenshotAsync(Guid id, Guid session, bool file, CancellationToken ct)
    {
        var s = sessions.Find(session);
        if (s is null || s.AgentId != id || s.UserId != access.UserId || await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return NotFound();
        if (!s.Screenshot || !(await access.GetAsync(ct)).Has(Permissions.RemoteScreenshot, agent.Site?.CustomerId)) return Forbid();
        await audit.WriteAsync("remote.screenshot", agent, file ? "als Datei" : "in die Zwischenablage", ct);
        return new JsonResult(new { ok = true });
    }

    /// <summary>Dateiübertragung im Fernwartungsfenster: eigener Dateikanal, Antwort als JSON.</summary>
    public async Task<IActionResult> OnPostFilesSessionAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var rights = await access.GetAsync(ct);
        if (!rights.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!rights.Has(Permissions.FilesView, agent.Site?.CustomerId)) return Forbid();
        if (await gate.RefuseAsync(this, agent, Permissions.FilesView, ct) is { } locked) return locked;
        if (!tracker.IsConnected(id))
        {
            await audit.WriteAsync("files.start", agent, "aus der Fernwartung", ct, "Das Gerät ist offline.");
            return new JsonResult(new { ok = false, message = "Das Gerät ist offline." });
        }
        var files = FileRights.Of(rights, agent.Site?.CustomerId);
        var readOnly = FileRights.ReadOnly(files);
        var user = User.Identity?.Name ?? "unbekannt";
        var session = sessions.Create(id, user, access.UserId, readOnly, RemoteChannelKinds.Files, agent.Hostname, files: files);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Files, user));
        await audit.WriteAsync("files.start", agent, readOnly ? "aus der Fernwartung, nur lesen" : "aus der Fernwartung", ct);
        return new JsonResult(new { ok = true, session = session.Id.ToString("N"), readOnly });
    }
}
