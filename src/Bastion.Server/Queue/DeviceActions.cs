using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Queue;

/// <summary>Führt einen Auftrag am Gerät aus und schreibt ihn in den Activity Feed. Ist das Gerät offline, merkt es ihn vor (ab 0.70.4), wenn das bei ihm geht.</summary>
public sealed class DeviceActions(BastionDbContext db, AgentConnectionTracker tracker, AgentActionService actions, ActionQueue queue, AuditLog audit, UserAccess access, Packages.PackageService packages)
{
    /// <param name="permission">Recht, das der Aufrufer schon geprüft hat. Beim Ausführen eines vorgemerkten Auftrags zählt es noch einmal.</param>
    /// <param name="details">Einzelheiten für den Activity Feed, nie Kennwörter.</param>
    public async Task<AgentActionResult> RunAsync(AgentEntity agent, string permission, string kind, IReadOnlyDictionary<string, string> args, string action, string details, CancellationToken ct)
    {
        var queued = QueueRules.Allows(kind, args);
        if (queued && !tracker.IsConnected(agent.Id)) return await QueueAsync();
        var result = await actions.RunAsync(agent.Id, kind, args, access.UserName, ct);
        if (queued && !result.Ok && result.Message == AgentActionService.Offline) return await QueueAsync();
        await audit.WriteAsync(action, agent, details, ct, result.Failure(), result.JobId());
        await packages.RecordAsync(db, audit, agent.Id, kind, args, access.UserName, result.JobId(), ct);
        return result;

        async Task<AgentActionResult> QueueAsync()
        {
            var answer = await queue.AddAsync(db, audit, agent, permission, kind, args, action, details, access, ct);
            if (!answer.Ok) await audit.WriteAsync(action, agent, details, ct, answer.Message);
            return answer;
        }
    }
}
