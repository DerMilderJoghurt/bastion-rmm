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

    /// <summary>Wort, das zum Bestätigen des Entfernens eingetippt werden muss.</summary>
    public const string ConfirmWord = "entfernen";

    public double RemovalDeadlineDays => Math.Round(options.Value.RemovalGracePeriod.TotalDays);

    public DateTimeOffset? RemovalDeadline => Device.RemovalRequestedUtc + options.Value.RemovalGracePeriod;

    /// <summary>Entfernt das Gerät, auf Wunsch mit Deinstallation des Agents.</summary>
    public async Task<IActionResult> OnPostRemoveAsync(Guid id, bool uninstall, string? confirm, CancellationToken ct)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        if (!string.Equals(confirm?.Trim(), ConfirmWord, StringComparison.OrdinalIgnoreCase))
        {
            Message = $"Nicht entfernt: Zum Bestätigen „{ConfirmWord}“ eintippen.";
            return RedirectToPage(new { id });
        }

        var user = User.Identity?.Name ?? "unbekannt";
        if (!uninstall)
        {
            db.Agents.Remove(agent);
            await db.SaveChangesAsync(ct);
            tracker.Abort(id);
            logger.LogInformation("Gerät {Host} ({AgentId}) entfernt von {User}, Agent bleibt installiert", agent.Hostname, id, user);
            TempData["Message"] = $"{agent.Hostname} wurde entfernt. Der Agent ist noch installiert und meldet sich neu an, solange er läuft.";
            return Redirect("/");
        }

        agent.RemovalRequestedUtc ??= DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Gerät {Host} ({AgentId}) zum Entfernen mit Deinstallation vorgemerkt von {User}", agent.Hostname, id, user);

        if (tracker.IsConnected(id))
        {
            await hub.Clients.Group(AgentHub.GroupFor(id)).Uninstall();
            TempData["Message"] = $"{agent.Hostname} deinstalliert den Agent und verschwindet in wenigen Sekunden aus der Liste.";
            return Redirect("/");
        }

        Message = "Das Gerät ist offline. Der Agent deinstalliert sich, sobald er sich wieder meldet.";
        return RedirectToPage(new { id });
    }

    /// <summary>Hebt ein vorgemerktes Entfernen wieder auf.</summary>
    public async Task<IActionResult> OnPostCancelRemovalAsync(Guid id, CancellationToken ct)
    {
        var updated = await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.RemovalRequestedUtc, (DateTimeOffset?)null), ct);
        if (updated == 0) return NotFound();
        Message = "Entfernen abgebrochen.";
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
