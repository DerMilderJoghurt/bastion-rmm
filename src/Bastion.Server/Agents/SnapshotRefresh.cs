using System.Collections.Concurrent;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Liest nach einer Aktion am Gerät den betroffenen Teil des Inventars neu (ab 0.106.0), egal ob sie aus dem Browser, der API oder von einem KI-Programm kam.
/// Hat die Seite den Stand inzwischen selbst abgefragt, bleibt es dabei.
/// </summary>
public sealed class SnapshotRefresh(IServiceProvider services, IServiceScopeFactory scopes, AgentConnectionTracker tracker, TimeProvider time, IHostApplicationLifetime lifetime, ILogger<SnapshotRefresh> logger)
{
    /// <summary>So lange braucht das Gerät, bis sich die Änderung in seinen Listen zeigt. Mehrere Aktionen kurz hintereinander lösen nur eine Abfrage aus.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(4);

    /// <param name="Kind">Auftrag, der die Einzelheiten liefert.</param>
    /// <param name="Saved">Unter dieser Art liegen sie im gespeicherten Stand.</param>
    internal sealed record Detail(string Kind, string Saved);

    /// <summary>Was sich durch einen Auftrag ändert: die Liste und die Einzelheiten zu dem Eintrag. Null = nichts, oder der Auftrag bringt seinen neuen Stand selbst mit.</summary>
    internal static (string List, IReadOnlyList<Detail> Details)? For(string kind, IReadOnlyDictionary<string, string> args) => kind switch
    {
        AgentActions.ServiceControl when args.GetValueOrDefault("op") is not ("inspect" or "deleted") => (AgentActions.Services, []),
        AgentActions.LocalUserAction => (AgentActions.LocalUsers, []),
        AgentActions.TerminalLogoff => (AgentActions.TerminalSessions, []),
        AgentActions.HyperVAction => (AgentActions.HyperVList, [new(AgentActions.HyperVDetail, AgentActions.HyperVDetails)]),
        AgentActions.DockerAction => (AgentActions.DockerList, [new(AgentActions.DockerDetail, AgentActions.DockerDetails)]),
        AgentActions.ProxmoxAction => (AgentActions.ProxmoxList, [new(AgentActions.ProxmoxDetail, AgentActions.ProxmoxDetails), new(AgentActions.ProxmoxSnapshots, AgentActions.ProxmoxAllSnapshots)]),
        _ => null,
    };

    /// <summary>Kennung → Angaben, mit denen der Agent die Einzelheiten liefert, dazu wann die letzte Aktion fertig war.</summary>
    private sealed class Pending { public DateTimeOffset Last; public string User = ""; public bool Closed; public readonly Dictionary<string, Dictionary<string, string>> Entries = new(StringComparer.OrdinalIgnoreCase); }
    private readonly ConcurrentDictionary<(Guid Agent, string List), Pending> _pending = new();

    public void After(Guid agent, string kind, IReadOnlyDictionary<string, string> args, string user)
    {
        if (For(kind, args) is not { } what) return;
        var key = (agent, what.List);
        while (true)
        {
            var fresh = new Pending();
            var pending = _pending.GetOrAdd(key, fresh);
            lock (pending)
            {
                if (pending.Closed) continue; // wird gerade gelesen, die neue Aktion braucht eine eigene Abfrage
                (pending.Last, pending.User) = (time.GetUtcNow(), user);
                if (what.Details.Count > 0 && args.GetValueOrDefault("id") is { Length: > 0 } id)
                    pending.Entries[id] = args.TryGetValue("node", out var node) ? new() { ["id"] = id, ["node"] = node } : new() { ["id"] = id };
            }
            if (ReferenceEquals(pending, fresh)) _ = Task.Run(() => LaterAsync(key, pending, what.Details));
            return;
        }
    }

    private async Task LaterAsync((Guid Agent, string List) key, Pending pending, IReadOnlyList<Detail> details)
    {
        try
        {
            while (true)
            {
                TimeSpan left;
                lock (pending)
                {
                    left = pending.Last + Wait - time.GetUtcNow();
                    if (left <= TimeSpan.Zero) { pending.Closed = true; _pending.TryRemove(key, out _); break; }
                }
                await Task.Delay(left, time, lifetime.ApplicationStopping);
            }
            if (!tracker.IsConnected(key.Agent)) { logger.LogDebug("{List} an {AgentId} nach einer Aktion nicht neu gelesen: Gerät ist offline", key.List, key.Agent); return; }
            await ReadAsync(key.Agent, key.List, pending, details, lifetime.ApplicationStopping);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogWarning(ex, "{List} an {AgentId} nach einer Aktion nicht neu gelesen", key.List, key.Agent); }
        finally { lock (pending) { pending.Closed = true; _pending.TryRemove(new KeyValuePair<(Guid, string), Pending>(key, pending)); } }
    }

    private async Task ReadAsync(Guid id, string list, Pending pending, IReadOnlyList<Detail> details, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        // Erst hier holen: Der Dienst braucht seinerseits diesen.
        var actions = services.GetRequiredService<AgentActionService>();
        if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return;
        if ((await SnapshotStore.LoadAsync(db, agent, list, ct)).At > pending.Last) logger.LogDebug("{List} an {AgentId}: Die Seite hat den Stand nach der Aktion schon abgefragt", list, id);
        else
        {
            var live = await actions.RunAsync(id, list, new Dictionary<string, string>(), pending.User, ct);
            var json = live is { Ok: true, Partial: null } ? SnapshotStore.Normalize(list, live.Output) : null;
            if (json is not null) await SnapshotStore.SaveAsync(db, id, list, json, time.GetUtcNow(), ct);
            logger.LogInformation("{List} an {AgentId} nach einer Aktion neu gelesen: {Result}", list, id, json is not null ? "gespeichert" : live.Ok ? "Antwort unvollständig, der alte Stand bleibt" : live.Message);
        }
        foreach (var (entry, args) in pending.Entries)
            foreach (var detail in details)
                if (await actions.RunAsync(id, detail.Kind, args, pending.User, ct) is { Ok: true, Partial: null } one) await SnapshotStore.SaveEntryAsync(db, id, detail.Saved, entry, one.Output, time.GetUtcNow(), ct);
                else logger.LogDebug("{Kind} zu {Entry} an {AgentId} nach einer Aktion nicht gelesen", detail.Kind, entry, id);
    }
}
