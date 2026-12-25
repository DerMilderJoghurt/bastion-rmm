using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Updates;

/// <summary>
/// Startet den Agent-Dienst eines Geräts neu (ab 0.68.8). Agents ab 0.72.0 können das selbst. Ältere bleiben beim Laden eines Updates hängen, wenn die Verbindung
/// abreißt, und nehmen dann kein Update mehr an. Bei ihnen gibt der Server den Befehl über die Remote-Shell, die dort als SYSTEM oder root läuft.
/// Ein hängendes Update löst Bastion so einmal von selbst. Klappt das nicht, steht es im Agent-Status. Das Gerät startet nie von allein neu.
/// </summary>
public sealed class AgentRestarts(IServiceScopeFactory scopes, AgentConnectionTracker tracker, RemoteSessionStore sessions, IHubContext<AgentHub, IAgentHubClient> hub,
    AgentActionService actions, AgentReleases releases, IOptions<BastionOptions> options, IHostApplicationLifetime lifetime, ILogger<AgentRestarts> logger) : BackgroundService
{
    /// <summary>Frisch verbundene Agents bekommen ihr Update ohnehin gerade angeboten.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan BackWithin = TimeSpan.FromMinutes(3);
    private readonly ConcurrentDictionary<Guid, byte> _running = new();

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await SolveAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Hängende Agent-Updates nicht geprüft"); }
        }
    }

    /// <summary>Hängende Updates suchen und deren Agent einmal neu starten.</summary>
    internal async Task SolveAsync(CancellationToken ct)
    {
        if (!options.Value.AgentAutoUpdate) return;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var now = DateTimeOffset.UtcNow;
        foreach (var agent in await db.Agents.AsNoTracking().Where(a => a.AgentUpdateJson != null && a.RemovalRequestedUtc == null).WithoutInventory().ToListAsync(ct))
        {
            if (AgentUpdateStatus.StuckFor(agent, now) is not { RestartUtc: null } || tracker.ConnectedSince(agent.Id) is not { } since || now - since < Settled) continue;
            if (releases.PendingFor(agent.Id, agent.AgentVersion, AgentPackageCatalog.RidOf(agent)) is null || sessions.HasActive(agent.Id)) continue;
            Start(agent, null, AuditLog.SystemActor, null);
        }
    }

    /// <summary>Läuft im Hintergrund weiter, das Ergebnis steht im Activity Feed. false, wenn für dieses Gerät schon ein Neustart läuft.</summary>
    public bool Start(AgentEntity agent, Guid? userId, string user, string? ip)
    {
        if (!_running.TryAdd(agent.Id, 0)) return false;
        _ = Task.Run(async () =>
        {
            try { await RunAsync(agent, userId, user, ip); }
            catch (Exception ex) { logger.LogWarning(ex, "Neustart des Agents {AgentId} fehlgeschlagen", agent.Id); }
            finally { _running.TryRemove(agent.Id, out _); }
        });
        return true;
    }

    private async Task RunAsync(AgentEntity agent, Guid? userId, string user, string? ip)
    {
        var ct = lifetime.ApplicationStopping;
        var stuck = AgentUpdateStatus.StuckFor(agent, DateTimeOffset.UtcNow);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        if (stuck is not null)
        {
            var json = (stuck with { RestartUtc = DateTimeOffset.UtcNow }).ToJson();
            await db.Agents.Where(a => a.Id == agent.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.AgentUpdateJson, json), ct);
        }
        logger.LogInformation("Starte den Agent {AgentId} ({Version}) neu", agent.Id, agent.AgentVersion);
        var before = tracker.ConnectionIdOf(agent.Id);
        string? error;
        if (before is null) error = "Das Gerät ist offline.";
        else if (AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AgentRestartMinVersion))
            error = (await actions.RunAsync(agent.Id, AgentActions.AgentRestart, new Dictionary<string, string>(), user, ct)).Failure();
        else error = await ThroughShellAsync(agent, user, ct);
        error ??= await IsBackAsync(agent.Id, before, ct) ? null : "Der Agent hat sich danach nicht neu verbunden.";
        await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(userId, user, "agent.restart", agent,
            stuck is null ? "" : $"Das Update auf {stuck.Version} hing seit {stuck.Utc.ToLocalTime():dd.MM. HH:mm}", error: error, ip: ip);
    }

    private async Task<bool> IsBackAsync(Guid id, string? before, CancellationToken ct)
    {
        for (var until = DateTimeOffset.UtcNow + BackWithin; DateTimeOffset.UtcNow < until; await Task.Delay(1000, ct))
            if (tracker.ConnectionIdOf(id) is { } now && now != before) return true;
        return false;
    }

    /// <summary>Befehl für den eigenen Dienst. Er muss das Ende der Shell überleben, denn die endet mit dem Agent.</summary>
    internal static (string Shell, string Command)? CommandFor(string platform) => platform switch
    {
        // Eine Aufgabe der Aufgabenplanung hängt nicht am Dienst. Das zweite Starten fängt ein zu langsames Beenden ab.
        "windows" => ("powershell",
            "$a = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -NonInteractive -Command \"Restart-Service BastionAgent -Force; Start-Sleep 60; Start-Service BastionAgent; Unregister-ScheduledTask BastionAgentRestart -Confirm:$false\"'; "
            + "$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries; "
            + "Register-ScheduledTask BastionAgentRestart -Action $a -Settings $s -User SYSTEM -RunLevel Highest -Force | Out-Null; Start-ScheduledTask BastionAgentRestart"),
        // launchd und systemd führen den Neustart selbst aus.
        "macos" => ("bash", "launchctl kickstart -k system/de.bastion-rmm.agent"),
        "linux" => ("bash", "systemctl --no-block restart bastion-agent"),
        _ => null,
    };

    private async Task<string?> ThroughShellAsync(AgentEntity agent, string user, CancellationToken ct)
    {
        if ((agent.SmallJson is null ? CommandFor(agent.OsPlatform) : null) is not var (shell, command)) return "Für dieses Betriebssystem kennt Bastion keinen Weg.";
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = sessions.Create(agent.Id, user, kind: RemoteChannelKinds.Shell, deviceName: agent.Hostname, option: shell);
        session.TryClaimViewer(); // hier sieht kein Browser zu
        session.Handler = async socket =>
        {
            try { done.TrySetResult(await TypeAsync(socket, command, session.Ended.Token)); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException) { done.TrySetResult(null); } // mit dem Agent endet die Verbindung
        };
        await hub.Clients.Group(AgentHub.GroupFor(agent.Id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Shell, user, shell));
        try { return await done.Task.WaitAsync(TimeSpan.FromSeconds(90), ct); }
        catch (TimeoutException)
        {
            sessions.Remove(session);
            return "Die Shell auf dem Gerät hat nicht geantwortet.";
        }
    }

    /// <summary>Wartet auf die Eingabeaufforderung, gibt den Befehl ein und lässt ihm Zeit. Antwort: Fehlermeldung oder null.</summary>
    private static async Task<string?> TypeAsync(WebSocket socket, string command, CancellationToken ct)
    {
        await socket.SendAsync(new byte[] { RemoteShellProtocol.Resize, 0xF4, 0x01, 50, 0 }, WebSocketMessageType.Binary, true, ct); // 500 × 50, damit nichts umbricht
        var buffer = new byte[64 * 1024];
        var ready = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            WebSocketReceiveResult part;
            try { part = await socket.ReceiveAsync(buffer, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return ready ? null : "Die Shell auf dem Gerät hat nicht geantwortet."; }
            if (part.MessageType == WebSocketMessageType.Close) return ready ? null : "Die Shell auf dem Gerät hat sich gleich wieder beendet.";
            if (ready || part.Count == 0) continue;
            if (buffer[0] == RemoteShellProtocol.Exited) return "Die Shell auf dem Gerät hat sich gleich wieder beendet.";
            if (buffer[0] != RemoteShellProtocol.Stdout) continue;
            await Task.Delay(1500, ct); // Begrüßung und Eingabeaufforderung zu Ende schreiben lassen
            await socket.SendAsync((byte[])[RemoteShellProtocol.Input, .. Encoding.UTF8.GetBytes(command + "\r")], WebSocketMessageType.Binary, true, ct);
            ready = true;
            limit.CancelAfter(TimeSpan.FromSeconds(30));
        }
    }
}
