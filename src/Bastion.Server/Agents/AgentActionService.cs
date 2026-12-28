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
    Patching.PatchGuard patches,
    SnapshotRefresh refresh,
    IHostApplicationLifetime lifetime,
    ILogger<AgentActionService> logger)
{
    public const string Offline = "Das Gerät ist offline.";
    /// <summary>Das Gerät ist mitten im Auftrag weggegangen, etwa beim Neustart oder beim Update des Agents. Ob es ihn noch ausgeführt hat, weiß niemand.</summary>
    public const string Lost = "Die Verbindung zum Gerät ist während des Auftrags abgebrochen. Vielleicht hat es ihn trotzdem noch ausgeführt.";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);
    /// <summary>Rechte an einem großen Ordner zu setzen dauert.</summary>
    public static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(4);

    /// <param name="ct">Bricht nur ab, was noch nicht zum Gerät unterwegs ist.</param>
    public async Task<AgentActionResult> RunAsync(Guid agentId, string kind, IReadOnlyDictionary<string, string> args, string user, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var connection = tracker.ConnectionIdOf(agentId);
        if (connection is null)
            return new AgentActionResult(false, Offline);
        var (installed, small) = await AgentAsync(agentId, ct);
        if (!SmallAgents.Can(small, kind)) return new AgentActionResult(false, SmallAgents.Refusal);
        if (AgentFeatures.MinVersionFor(kind, args) is { } min && installed is not null && !AgentFeatures.Supports(installed, min))
            return new AgentActionResult(false, $"Dafür braucht das Gerät mindestens Agent {min}, installiert ist {installed}. "
                                                + (options.Value.AgentAutoUpdate ? "Das Update kommt von selbst." : "Bitte den Agent aktualisieren."));
        if (patches.Packages.Filter(agentId, kind, args) is not { } unexcepted) return new AgentActionResult(false, Packages.PackageGuard.Refusal);
        args = unexcepted;
        if (patches.Filter(agentId, kind, args) is not { } allowed) return new AgentActionResult(false, Patching.PatchGuard.Refusal);
        args = allowed;
        try
        {
            var result = await hub.Clients.Client(connection)
                .RunAction(new AgentActionRequest(kind, args, user))
                // Nicht an die Anfrage gebunden: Schließt jemand den Tab, läuft der Auftrag auf dem Gerät weiter und gehört mit Ergebnis ins Protokoll.
                .WaitAsync(kind is AgentActions.SystemAction or AgentActions.RoleList or AgentActions.RoleAction or AgentActions.Check or AgentActions.Ssh or AgentActions.Rest or AgentActions.AppCatalog
                    or AgentActions.AdRead or AgentActions.AdAction or AgentActions.EntraAction or AgentActions.GpoRefresh or AgentActions.ConnectLink ? LongTimeout : Timeout, lifetime.ApplicationStopping);
            result = result with { Output = CleanText.Json(result.Output) };
            if (result.Ok && (kind is AgentActions.Shutdown or AgentActions.Restart) && args.GetValueOrDefault("delay") is null or "0") await ExpectShutdownAsync(agentId, kind);
            if (result.Ok) refresh.After(agentId, kind, args, user);
            return result;
        }
        catch (TimeoutException)
        {
            return new AgentActionResult(false, "Das Gerät hat nicht rechtzeitig geantwortet.");
        }
        // Die Prüfung beim Neustart antwortet erst, wenn Windows herunterfährt. Ist die Verbindung schneller weg, hat es geklappt.
        catch (Exception ex) when (ex is IOException && Defender.OfflineRisk.Concerns(args.GetValueOrDefault("area"), args.GetValueOrDefault("op")))
        {
            logger.LogInformation("{AgentId} hat sich nach dem Auftrag zur Prüfung beim Neustart getrennt", agentId);
            return new AgentActionResult(true, "Das Gerät hat sich getrennt und startet neu. Die Prüfung vor dem Start von Windows dauert bis zu 15 Minuten.");
        }
        // Alltag und kein Fehler von Bastion: ohne die Ausnahme, sonst stünde es im Fehler-Protokoll.
        catch (IOException ex)
        {
            logger.LogInformation("Auftrag {Kind} an {AgentId} ohne Antwort, die Verbindung ist abgebrochen ({Reason})", kind, agentId, ex.Message);
            return new AgentActionResult(false, Lost);
        }
        catch (Exception ex) when (ex is HubException or InvalidOperationException)
        {
            // Ältere Agents kennen RunAction nicht: SignalR meldet dann einen Fehler.
            logger.LogWarning(ex, "Auftrag {Kind} an {AgentId} fehlgeschlagen", kind, agentId);
            return new AgentActionResult(false, "Der Agent konnte den Auftrag nicht annehmen. Bitte Agent aktualisieren.");
        }
    }

    /// <summary>
    /// Agents vor 0.60.0 kündigen ein sofortiges Ausschalten auf dem Mac nicht an. Der bestätigte Auftrag reicht: Solange das Gerät online ist,
    /// zählt der Eintrag nicht, und mit der nächsten Verbindung verschwindet er.
    /// </summary>
    private async Task ExpectShutdownAsync(Guid agentId, string kind)
    {
        await using var scope = scopes.CreateAsyncScope();
        var state = kind == AgentActions.Restart ? ShutdownKind.Restart : ShutdownKind.Shutdown;
        await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.Where(a => a.Id == agentId && a.OsPlatform == "macos" && a.ShutdownKind == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.ShutdownKind, state).SetProperty(a => a.ShutdownUtc, DateTimeOffset.UtcNow));
    }

    private async Task<(string? Version, string? Small)> AgentAsync(Guid agentId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var agent = await scope.ServiceProvider.GetRequiredService<BastionDbContext>().Agents.Where(a => a.Id == agentId).Select(a => new { a.AgentVersion, a.SmallJson }).FirstOrDefaultAsync(ct);
        return (agent?.AgentVersion, agent?.SmallJson);
    }
}
