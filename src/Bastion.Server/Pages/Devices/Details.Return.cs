using Bastion.Server.Agents;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>„Gab es dieses Gerät schon?“: früheren Eintrag nach einer Neuinstallation übernehmen (ab 0.67.0).</summary>
public sealed partial class DetailsModel
{
    /// <summary>Frühere Einträge, die zu diesem Gerät passen.</summary>
    public IReadOnlyList<DeviceReturn.Candidate> Predecessors { get; private set; } = [];

    /// <summary>Beim Übernehmen ändert sich ein Eintrag und einer verschwindet, also braucht es beide Rechte.</summary>
    private bool CanAdopt => CanEditAdopt && CanRemove;

    public async Task<IActionResult> OnPostAdoptAsync(Guid id, Guid previous, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditAdopt, track: false, ct);
        if (agent is null) return denied!;
        if (!(await userAccess.GetAsync(ct)).Has(Permissions.DevicesRemoveDevice, agent.Site?.CustomerId)) return Forbid();
        var old = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == previous, ct);
        if (old is null) return NotFound();
        var result = await deviceReturn.AdoptAsync(agent, previous, CurrentUser, ct);
        await audit.WriteAsync("device.adopt", result.Ok ? old : agent, $"{old.Hostname}, zuletzt online {old.LastSeenUtc?.ToLocalTime():dd.MM.yyyy HH:mm}", CancellationToken.None,
            error: result.Ok ? null : result.Message);
        if (!result.Ok)
        {
            TempData["ActionError"] = result.Message;
            return RedirectToPage(new { id, tab = ReturnTab });
        }
        Message = "Alter Eintrag übernommen. Das Gerät ist in wenigen Sekunden wieder online.";
        return RedirectToPage(new { id = previous, tab = ReturnTab });
    }

    public async Task<IActionResult> OnPostDismissPredecessorAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEditAdopt, track: false, ct);
        if (agent is null) return denied!;
        await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PredecessorDismissed, true), ct);
        await audit.WriteAsync("device.adopt.dismiss", agent, ct: ct);
        Message = "Gut, die beiden Einträge bleiben getrennt.";
        return RedirectToPage(new { id, tab = ReturnTab });
    }
}
