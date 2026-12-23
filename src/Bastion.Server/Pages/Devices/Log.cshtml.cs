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
    public string Level { get; private set; } = AgentLogLevels.Info;
    /// <summary>Agents vor 0.72.0 halten das Log nur im Speicher.</summary>
    public bool Keeps => AgentFeatures.Supports(Device.AgentVersion, AgentFeatures.LogFileMinVersion);

    /// <summary>Zeilen mit der Schwere ihrer Meldung. Fortsetzungszeilen gehören zur Meldung davor. Ältere Agents filtern nicht selbst.</summary>
    public IEnumerable<(string Text, string? Style)> Entries()
    {
        string? style = null;
        var wanted = true;
        foreach (var line in (Result?.Output ?? "").Split('\n'))
        {
            if (AgentLogLevels.LevelOf(line) is { } rank)
            {
                wanted = AgentLogLevels.Includes(Level, line);
                style = rank switch { >= 3 => "bad", 2 => "warn", 0 => "muted", _ => null };
            }
            if (wanted) yield return (line, style);
        }
    }

    /// <summary>Gerätename und Zeitpunkt des Abrufs.</summary>
    public string FileName => $"agent-log-{new string(Device.Hostname.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray())}-{DateTime.Now:yyyy-MM-dd_HH-mm}.txt";

    public async Task<IActionResult> OnGetAsync(Guid id, int? lines, string? level, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return NotFound();
        var access = await userAccess.GetAsync(ct);
        if (!access.Has(Permissions.DevicesView, agent.Site?.CustomerId)) return NotFound();
        if (!access.Has(Permissions.AgentsLog, agent.Site?.CustomerId)) return Forbid();

        Device = agent;
        Lines = Math.Clamp(lines ?? 500, 10, 10_000);
        Level = AgentLogLevels.All.Any(l => l.Value == level) ? level! : AgentLogLevels.Info;
        Result = await actions.RunAsync(id, AgentActions.Log, new Dictionary<string, string> { ["lines"] = Lines.ToString(), ["level"] = Level },
            User.Identity?.Name ?? "", ct);
        await audit.WriteAsync("agent.log", agent, $"{Lines} Zeilen", ct, Result.Failure());
        return Page();
    }
}
