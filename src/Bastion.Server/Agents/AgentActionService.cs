using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Agents;

/// <summary>Schickt Aufträge aus dem „…“-Menü an einen verbundenen Agent und wartet auf seine Antwort.</summary>
public sealed class AgentActionService(
    IHubContext<AgentHub, IAgentHubClient> hub,
    AgentConnectionTracker tracker,
    IServiceScopeFactory scopes,
    IOptions<BastionOptions> options,
    IHostApplicationLifetime lifetime,
    ILogger<AgentActionService> logger)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    /// <param name="ct">Bricht nur ab, was noch nicht zum Gerät unterwegs ist.</param>
    public async Task<AgentActionResult> RunAsync(Guid agentId, string kind, IReadOnlyDictionary<string, string> args, string user, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var connection = tracker.ConnectionIdOf(agentId);
        if (connection is null)
            return new AgentActionResult(false, "Das Gerät ist offline.");
        if (AgentFeatures.MinVersionFor(kind, args) is { } min && await VersionAsync(agentId, ct) is { } installed && !AgentFeatures.Supports(installed, min))
            return new AgentActionResult(false, $"Dafür braucht das Gerät mindestens Agent {min}, installiert ist {installed}. "
                                                + (options.Value.AgentAutoUpdate ? "Das Update kommt von selbst." : "Bitte den Agent aktualisieren."));
        try
        {
            return await hub.Clients.Client(connection)
                .RunAction(new AgentActionRequest(kind, args, user))
                // Nicht an die Anfrage gebunden: Schließt jemand den Tab, läuft der Auftrag auf dem Gerät weiter und gehört mit Ergebnis ins Protokoll.
                .WaitAsync(Timeout, lifetime.ApplicationStopping);
        }
        catch (TimeoutException)
        {
            return new AgentActionResult(false, "Das Gerät hat nicht rechtzeitig geantwortet.");
        }
        catch (Exception ex) when (ex is HubException or IOException or InvalidOperationException)
        {
            // Ältere Agents kennen RunAction nicht: SignalR meldet dann einen Fehler.
            logger.LogWarning(ex, "Auftrag {Kind} an {AgentId} fehlgeschlagen", kind, agentId);
            return new AgentActionResult(false, "Der Agent konnte den Auftrag nicht annehmen. Bitte Agent aktualisieren.");
        }
    }

    private async Task<string?> VersionAsync(Guid agentId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.Where(a => a.Id == agentId).Select(a => a.AgentVersion).FirstOrDefaultAsync(ct);
    }
}
