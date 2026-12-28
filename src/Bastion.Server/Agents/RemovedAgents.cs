using Bastion.Server.Auth;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Agents, deren Kunde oder Standort schon gelöscht ist (ab 0.98.0). Bastion merkt sich Id und Geheimnis des Geräts. Meldet sich der Agent damit,
/// darf er nur noch eins: sich deinstallieren. Unbekannte Agents bekommen den Auftrag nie, sonst wäre nach dem Einspielen einer älteren
/// Datenbank jeder Agent weg, den sie noch nicht kennt.
/// </summary>
public sealed class RemovedAgents(BastionDbContext db, AuditLog audit, TimeProvider time, ILogger<RemovedAgents> logger)
{
    /// <summary>Steht in der Anmeldung eines Agents, dessen Gerät gelöscht ist.</summary>
    public const string Claim = "bastion:agent_removed";
    /// <summary>Hier fragt das Installations-Skript nach, siehe <see cref="ReinstallEndpoint"/>.</summary>
    public const string ReinstallPath = "/api/agent/reinstall";
    /// <summary>So oft versucht es Bastion hintereinander, danach nach jeder <see cref="Pause"/> noch einmal.</summary>
    public const int MaxTries = 3;
    public static readonly TimeSpan Pause = TimeSpan.FromDays(1);

    /// <summary>Merkt sich die Geräte. Wessen Agent nachweislich schon weg ist, kommt nicht wieder und fehlt hier.</summary>
    /// <remarks>Gespeichert wird beim Aufrufer, zusammen mit dem Löschen der Geräte.</remarks>
    public void Remember(IEnumerable<(AgentEntity Agent, string Place)> agents, Func<AgentEntity, string> by)
    {
        foreach (var (a, place) in agents.Where(x => !UninstallFailure.IsGone(x.Agent)))
            db.RemovedAgents.Add(new()
            {
                Id = a.Id, SecretHash = a.SecretHash, Hostname = a.Hostname, Place = AgentHub.Clip(place, 400), RemovedBy = AgentHub.Clip(by(a), 64), RemovedUtc = time.GetUtcNow(),
                // Läuft die Deinstallation schon, kommt ihr Ergebnis noch.
                UninstallStartedUtc = a.UninstallStartedUtc, UninstallTicketHash = a.UninstallTicketHash, UninstallTries = a.UninstallStartedUtc is null ? 0 : 1,
            });
    }

    /// <summary>Der Agent eines gelöschten Geräts hat sich gemeldet.</summary>
    /// <returns>true, wenn er sich jetzt deinstallieren soll.</returns>
    public async Task<bool> ConnectedAsync(Guid id)
    {
        if (await db.RemovedAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is not { } agent) return false;
        if (agent.UninstallTries >= MaxTries)
        {
            if (agent.UninstallStartedUtc is { } last && time.GetUtcNow() - last < Pause)
            {
                logger.LogWarning("Agent {AgentId} ({Host}, {Place}) hat sich nach {Tries} Versuchen nicht deinstalliert, nächster Versuch frühestens {Next:u}", id, AuditLog.OneLine(agent.Hostname), AuditLog.OneLine(agent.Place), agent.UninstallTries, last + Pause);
                return false;
            }
            await db.RemovedAgents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.UninstallTries, 0));
        }
        logger.LogInformation("Agent {AgentId} ({Host}) meldet sich, „{Place}“ ist gelöscht. Er soll sich deinstallieren", id, AuditLog.OneLine(agent.Hostname), AuditLog.OneLine(agent.Place));
        return true;
    }

    public async Task<UninstallTicketDto?> StartAsync(Guid id)
    {
        var ticket = SecretHasher.NewSecret();
        var (hash, now) = (SecretHasher.Hash(ticket), time.GetUtcNow());
        if (await db.RemovedAgents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.UninstallStartedUtc, now).SetProperty(a => a.UninstallTicketHash, hash).SetProperty(a => a.UninstallTries, a => a.UninstallTries + 1)) == 0) return null;
        logger.LogInformation("Agent {AgentId} deinstalliert sich, sein Gerät ist schon gelöscht", id);
        return new(ticket);
    }

    /// <summary>Agents vor 0.95.0 melden nur, dass sie anfangen.</summary>
    public async Task ConfirmAsync(Guid id)
    {
        if (await db.RemovedAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is { } agent && await db.RemovedAgents.Where(a => a.Id == id).ExecuteDeleteAsync() > 0) await DoneAsync(agent, "");
    }

    /// <returns>false, wenn der Beleg nicht gilt.</returns>
    public async Task<bool> ReportAsync(UninstallReportDto report)
    {
        var agent = await db.RemovedAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == report.AgentId && a.UninstallTicketHash != null);
        if (agent is null || string.IsNullOrEmpty(report.Ticket) || !SecretHasher.Verify(report.Ticket, agent.UninstallTicketHash!)) return false;
        var (hash, failure) = (agent.UninstallTicketHash, UninstallFailure.From(report));
        var mine = db.RemovedAgents.Where(a => a.Id == agent.Id && a.UninstallTicketHash == hash);
        // Ist der Agent selbst weg, meldet er sich nie wieder, auch wenn etwas anderes geblieben ist.
        if ((report.Ok || failure.Gone ? await mine.ExecuteDeleteAsync() : await mine.ExecuteUpdateAsync(s => s.SetProperty(a => a.UninstallTicketHash, (byte[]?)null))) == 0) return false;
        if (report.Ok) { await DoneAsync(agent, Uninstalls.LeftOver(report)); return true; }
        logger.LogWarning("Deinstallation von {Host} ({AgentId}) nicht abgeschlossen, „{Place}“ ist schon gelöscht: {Reason}", AuditLog.OneLine(agent.Hostname), agent.Id, AuditLog.OneLine(agent.Place), AuditLog.OneLine(failure.Sentence));
        if (failure.Log is { } log) logger.LogInformation("Ausgabe der Deinstallation von {AgentId}: {Log}", agent.Id, AuditLog.OneLine(log));
        await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.uninstall.failed", Target(agent), agent.Place, error: failure.Sentence);
        return true;
    }

    private async Task DoneAsync(RemovedAgentEntity agent, string left)
    {
        logger.LogInformation("Agent {AgentId} ({Host}) ist deinstalliert, „{Place}“ war schon gelöscht. {Left}", agent.Id, AuditLog.OneLine(agent.Hostname), AuditLog.OneLine(agent.Place), AuditLog.OneLine(left));
        await audit.WriteAsAsync(null, AuditLog.AgentActor, "device.uninstalled", Target(agent), left.Length > 0 ? $"{agent.Place} · {left}" : agent.Place);
    }

    private static AuditTarget Target(RemovedAgentEntity agent) => AuditTarget.Device(agent.Id, agent.Hostname);

    /// <summary>Jemand installiert den Agent auf einem solchen Gerät absichtlich neu. Dann darf ihn der alte Eintrag nicht gleich wieder entfernen.</summary>
    /// <returns>null = steht hier nicht, false = der alte Agent deinstalliert sich gerade.</returns>
    public async Task<bool?> ForgetAsync(Guid id, string? secret)
    {
        if (string.IsNullOrEmpty(secret) || await db.RemovedAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id) is not { } agent || !SecretHasher.Verify(secret, agent.SecretHash)) return null;
        if (agent.UninstallTicketHash is not null && time.GetUtcNow() - agent.UninstallStartedUtc < Uninstalls.Patience) return false;
        await db.RemovedAgents.Where(a => a.Id == id).ExecuteDeleteAsync();
        logger.LogInformation("Agent auf {Host} wird neu installiert, der gelöschte Eintrag {AgentId} ({Place}) ist damit erledigt", AuditLog.OneLine(agent.Hostname), id, AuditLog.OneLine(agent.Place));
        return true;
    }

    /// <summary>Fragt das Installations-Skript, wenn es auf dem Gerät noch Zugangsdaten findet: removed = sie gelten nicht mehr, neu anmelden.</summary>
    public static async Task<IResult> ReinstallEndpoint(HttpContext http, RemovedAgents removed)
        => await (Guid.TryParse(http.Request.Headers[AgentProtocol.AgentIdHeader], out var id) ? removed.ForgetAsync(id, http.Request.Headers[AgentProtocol.AgentSecretHeader]) : Task.FromResult<bool?>(null)) switch
        {
            true => Results.Text("removed"), false => Results.Text("busy"), null => Results.Text("unknown"),
        };
}

/// <summary>Lässt einen Agent, dessen Gerät gelöscht ist, nur noch die Deinstallation melden. Alles andere von ihm hätte keinen Platz mehr.</summary>
public sealed class RemovedAgentFilter : IHubFilter
{
    private static readonly HashSet<string> Allowed = [nameof(IAgentHubServer.UninstallStarted), nameof(IAgentHubServer.ConfirmUninstall)];

    public ValueTask<object?> InvokeMethodAsync(HubInvocationContext call, Func<HubInvocationContext, ValueTask<object?>> next)
        => call.Context.User?.HasClaim(c => c.Type == RemovedAgents.Claim) == true && !Allowed.Contains(call.HubMethodName) ? ValueTask.FromResult<object?>(null) : next(call);
}
