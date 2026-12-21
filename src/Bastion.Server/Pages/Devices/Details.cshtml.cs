using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Pages.Devices;

public sealed class DetailsModel(
    BastionDbContext db,
    AgentConnectionTracker tracker,
    RemoteSessionStore remoteSessions,
    IHubContext<AgentHub, IAgentHubClient> hub,
    ILogger<DetailsModel> logger,
    IOptions<BastionOptions> options) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public bool Online { get; private set; }
    public SiteOption? CurrentSite { get; private set; }
    public IReadOnlyList<SiteOption> SiteOptions { get; private set; } = [];

    /// <summary>Gewählter Standort, leer = nicht zugeordnet.</summary>
    [BindProperty] public Guid? SiteId { get; set; }

    public string? Error { get; private set; }
    [TempData] public string? Message { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        SiteId = agent.SiteId;
        await LoadAsync(agent, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAssignAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        if (SiteId is { } siteId && !await db.Sites.AnyAsync(s => s.Id == siteId, ct))
        {
            Error = "Standort nicht gefunden.";
            await LoadAsync(agent, ct);
            return Page();
        }
        agent.SiteId = SiteId;
        await db.SaveChangesAsync(ct);
        Message = SiteId is null ? "Zuordnung entfernt." : "Standort gespeichert.";
        return RedirectToPage(new { id });
    }

    /// <summary>Startet eine Fernwartungssitzung und öffnet die Ansicht.</summary>
    public async Task<IActionResult> OnPostRemoteAsync(Guid id, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        if (!tracker.IsConnected(id))
        {
            Message = "Das Gerät ist offline, die Fernwartung ist nicht möglich.";
            return RedirectToPage(new { id });
        }

        var user = User.Identity?.Name ?? "unbekannt";
        var session = remoteSessions.Create(id, user);
        await hub.Clients.Group(AgentHub.GroupFor(id)).StartRemoteDesktop(new RemoteDesktopRequest(session.Id, user));
        logger.LogInformation("Fernwartung {Session} für {Host} ({AgentId}) gestartet von {User}", session.Id, agent.Hostname, id, user);
        return RedirectToPage("Remote", new { id, session = session.Id });
    }

    /// <summary>Angebotene Update-Version, falls der Agent älter ist als die Pakete auf dem Server.</summary>
    public string? PendingUpdate =>
        UpdateSignature.IsValidVersion(Device.AgentVersion) && UpdateSignature.IsValidVersion(AgentUpdateOffers.PackageVersion)
        && UpdateSignature.CompareVersions(AgentUpdateOffers.PackageVersion, Device.AgentVersion) > 0
            ? AgentUpdateOffers.PackageVersion : null;

    private async Task LoadAsync(AgentEntity agent, CancellationToken ct)
    {
        Device = agent;
        Online = tracker.IsConnected(agent.Id) && agent.LastSeenUtc >= DateTimeOffset.UtcNow - options.Value.OfflineAfter;
        SiteOptions = await SiteOption.LoadAsync(db, ct);
        CurrentSite = SiteOptions.FirstOrDefault(s => s.SiteId == agent.SiteId);
    }
}
