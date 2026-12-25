using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Dateibrowser im eigenen Fenster.</summary>
public sealed class FilesModel(BastionDbContext db, RemoteSessionStore sessions, UserAccess userAccess, AgentActionService actions) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    public bool ReadOnly { get; private set; }
    /// <summary>Kennt der Agent Suche und Aufräumen?</summary>
    public bool Storage => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.StorageMinVersion);
    public string? StorageHint => Storage ? null : $"Braucht mindestens Agent {AgentFeatures.StorageMinVersion}.";
    public bool Folders => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.FolderUploadMinVersion);
    public string? FoldersHint => Folders ? null : $"Ganze Ordner brauchen mindestens Agent {AgentFeatures.FolderUploadMinVersion}.";
    public bool Windows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);

    /// <summary>Als wer der Dateibrowser läuft, null = Dienst.</summary>
    public string? Account { get; private set; }
    /// <summary>Darf der Betrachter in die Sitzung eines angemeldeten Benutzers wechseln?</summary>
    public bool CanSwitch { get; private set; }

    public static bool HasSessions(AgentEntity agent) => agent.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase) && AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.ManageMinVersion);

    /// <summary>Wer am Gerät angemeldet ist, frisch vom Gerät.</summary>
    public async Task<IActionResult> OnGetPeopleAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null || !(await userAccess.GetAsync(ct)).Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.FilesSession, agent.Site?.CustomerId)) return Forbid();
        var result = await actions.RunAsync(id, AgentActions.ChatPeople, new Dictionary<string, string>(), User.Identity?.Name ?? "", ct);
        var people = result.Ok ? System.Text.Json.JsonSerializer.Deserialize<List<ChatPersonDto>>(result.Output ?? "[]", System.Text.Json.JsonSerializerOptions.Web) : null;
        return new JsonResult(new { ok = result.Ok, message = result.Message, people });
    }

    /// <param name="account">Nach dem Umzug in einen Tab: in derselben Sitzung weitermachen.</param>
    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, string? account, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var s = sessions.Find(session);
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.Kind != RemoteChannelKinds.Files || s.UserId is { } owner && owner != userAccess.UserId)
            return Partial("_Reconnect", new Shared.ReconnectView($"Dateien · {agent.Hostname}", Url.Page("Details", "Files", new { id })!, account is { Length: > 0 } ? [("account", account)] : []));
        Device = agent;
        SessionId = s.Id;
        ReadOnly = s.ViewOnly;
        Account = RemoteFilesProtocol.AccountOf(s.Option);
        CanSwitch = HasSessions(agent) && (await userAccess.GetAsync(ct)).Has(Permissions.FilesSession, agent.Site?.CustomerId);
        return Page();
    }
}
