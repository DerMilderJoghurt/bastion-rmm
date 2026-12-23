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
public sealed class FilesModel(BastionDbContext db, RemoteSessionStore sessions, UserAccess userAccess) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }
    public bool ReadOnly { get; private set; }
    /// <summary>Kennt der Agent Suche und Aufräumen?</summary>
    public bool Storage => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.StorageMinVersion);
    public string? StorageHint => Storage ? null : $"Braucht mindestens Agent {AgentFeatures.StorageMinVersion}.";
    public bool Windows => Device.OsPlatform.Contains("Windows", StringComparison.OrdinalIgnoreCase);

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var s = sessions.Find(session);
        if (s is null || s.ViewerClaimed || s.AgentId != id || s.Kind != RemoteChannelKinds.Files || s.UserId is { } owner && owner != userAccess.UserId)
            return Partial("_Reconnect", new Shared.ReconnectView($"Dateien · {agent.Hostname}", Url.Page("Details", "Files", new { id })!, []));
        Device = agent;
        SessionId = s.Id;
        ReadOnly = s.ViewOnly;
        return Page();
    }
}
