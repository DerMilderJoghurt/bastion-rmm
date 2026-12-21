using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>Zeigt die letzten Log-Zeilen des Agents, frisch vom Gerät abgerufen.</summary>
public sealed class LogModel(BastionDbContext db, UserAccess userAccess, AgentActionService actions, AuditLog audit) : PageModel
{
    public AgentEntity Device { get; private set; } = new();
    public AgentActionResult? Result { get; private set; }
    public int Lines { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, int? lines, bool download, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!access.Has(Permissions.AgentsLog, agent.Site?.CustomerId)) return Forbid();

        Device = agent;
        Lines = Math.Clamp(lines ?? 500, 10, 2000);
        Result = await actions.RunAsync(id, AgentActions.Log, new Dictionary<string, string> { ["lines"] = Lines.ToString() },
            User.Identity?.Name ?? "", ct);
        if (Result.Ok) await audit.WriteAsync("agent.log", agent.Hostname, $"{Lines} Zeilen", ct);
        if (download && Result.Ok)
        {
            var name = $"bastion-agent-{new string(agent.Hostname.Where(char.IsAsciiLetterOrDigit).ToArray())}-{DateTime.Now:yyyyMMdd-HHmm}.log";
            return File(System.Text.Encoding.UTF8.GetBytes(Result.Output ?? ""), "text/plain; charset=utf-8", name);
        }
        return Page();
    }
}
