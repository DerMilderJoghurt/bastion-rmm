using Bastion.Server.Data;
using Bastion.Server.Remote;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

public sealed class RemoteModel(BastionDbContext db, RemoteSessionStore sessions) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public Guid SessionId { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, Guid session, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();

        // Abgelaufene oder fremde Sitzung (z. B. Seite neu geladen): zurück zur Geräteseite, dort neu starten.
        var s = sessions.Find(session);
        if (s is null || s.AgentId != id)
            return RedirectToPage("Details", new { id });

        Device = agent;
        SessionId = s.Id;
        return Page();
    }
}
