using System.Collections.Concurrent;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ActiveDirectory;

/// <summary>
/// Liest nach einer Änderung im Verzeichnis die betroffenen Bereiche neu, damit Inventar und Anzeige stimmen (ab 0.103.0).
/// Kommen mehrere Änderungen kurz hintereinander, liest es höchstens noch einmal.
/// </summary>
public sealed class AdRefresher(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<AdRefresher> logger)
{
    private sealed class Desk
    {
        public readonly Lock Gate = new();
        public HashSet<string> Waiting = [];
        public Task Running = Task.CompletedTask;
    }
    private readonly ConcurrentDictionary<Guid, Desk> _desks = new();

    /// <summary>Was eine Änderung im gespeicherten Stand veraltet.</summary>
    public static string[] Touched(string op) => op switch
    {
        AdOps.Unlock or AdOps.Password => [AdKinds.Objects, AdKinds.Base],
        AdOps.Delete or AdOps.Restore => [AdKinds.Objects, AdKinds.Deleted],
        AdOps.RuleSave or AdOps.RuleDelete or AdOps.Roles or AdOps.Bin => [AdKinds.Base],
        AdOps.Sync => [AdKinds.Replication],
        _ => [AdKinds.Objects],
    };

    public Task Ask(Guid agent, string user, params string[] kinds)
    {
        var desk = _desks.GetOrAdd(agent, _ => new());
        lock (desk.Gate)
        {
            desk.Waiting.UnionWith(kinds);
            if (desk.Running.IsCompleted) desk.Running = Task.Run(() => LoopAsync(agent, user, desk));
            return desk.Running;
        }
    }

    /// <summary>Wartet, bis alles Angeforderte gelesen ist; false = dauert noch.</summary>
    public async Task<bool> WaitAsync(Guid agent, TimeSpan max, CancellationToken ct)
    {
        if (!_desks.TryGetValue(agent, out var desk)) return true;
        Task running;
        lock (desk.Gate) running = desk.Running;
        try { await running.WaitAsync(max, ct); return true; } catch (TimeoutException) { return false; }
    }

    private async Task LoopAsync(Guid agent, string user, Desk desk)
    {
        while (true)
        {
            string[] kinds;
            lock (desk.Gate)
            {
                // Unter der Sperre beenden: Eine Änderung in diesem Augenblick startet dann einen neuen Durchgang.
                if (desk.Waiting.Count == 0 || lifetime.ApplicationStopping.IsCancellationRequested) { desk.Running = Task.CompletedTask; return; }
                (kinds, desk.Waiting) = ([.. desk.Waiting], []);
            }
            await Task.WhenAll(kinds.Select(k => ReadAsync(agent, user, k)));
        }
    }

    private readonly SemaphoreSlim _policies = new(8, 8);

    /// <summary>Lässt Geräte ihre Gruppenrichtlinien neu laden und liest danach, was angekommen ist. Höchstens acht zugleich, sonst hätte der Domänencontroller alle auf einmal.</summary>
    public void Policies(IReadOnlyList<Guid> devices, string user) => _ = Task.WhenAll(devices.Select(async id =>
    {
        await _policies.WaitAsync(lifetime.ApplicationStopping);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<AgentActionService>().RunAsync(id, AgentActions.GpoRefresh, new Dictionary<string, string>(), user, lifetime.ApplicationStopping);
            logger.LogInformation("Gruppenrichtlinien auf {AgentId} neu laden: {Result}", id, result.Ok ? "in Ordnung" : result.Message);
            if (result.Ok) await ReadAsync(id, user, AdKinds.GpoResult);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { logger.LogWarning(ex, "Gruppenrichtlinien auf {AgentId} ließen sich nicht neu laden", id); }
        finally { _policies.Release(); }
    }));

    private async Task ReadAsync(Guid agent, string user, string kind)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await ReadAsync(scope.ServiceProvider, agent, user, kind, lifetime.ApplicationStopping);
            if (!result.Ok) logger.LogWarning("{Kind} von {AgentId} ließ sich nach einer Änderung nicht neu lesen: {Message}", kind, agent, result.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { logger.LogWarning(ex, "{Kind} von {AgentId} ließ sich nach einer Änderung nicht neu lesen", kind, agent); }
    }

    /// <summary>Fragt einen Bereich live ab und speichert ihn als neuen Stand.</summary>
    public static async Task<AgentActionResult> ReadAsync(IServiceProvider services, Guid agent, string user, string kind, CancellationToken ct)
    {
        var result = await services.GetRequiredService<AgentActionService>().RunAsync(agent, AgentActions.AdRead, new Dictionary<string, string> { ["op"] = "state", ["kind"] = kind }, user, ct);
        if (!result.Ok) return result with { Output = null };
        if (result.Output is null || result.Output.Length > SnapshotStore.MaxFor(kind) || SnapshotStore.Normalize(kind, result.Output) is not { } json) return new(false, "Die Antwort des Geräts war unlesbar oder zu groß.");
        await SnapshotStore.SaveAsync(services.GetRequiredService<BastionDbContext>(), agent, kind, json, DateTimeOffset.UtcNow, ct);
        return new(true, "");
    }
}
