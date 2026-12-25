using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Hält die erfundenen Geräte am Leben: verbindet sie beim Start, meldet sie regelmäßig, startet sie nach und holt sie nach einem Neustart zurück.</summary>
public sealed class DemoWorld(DemoMode demo, AgentConnectionTracker tracker, IServiceScopeFactory scopes, TimeProvider time, ILogger<DemoWorld> logger) : BackgroundService
{
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<Guid, byte> _online = new();

    public bool IsOnline(Guid agent) => _online.ContainsKey(agent);

    public override async Task StartAsync(CancellationToken ct)
    {
        // Vor der ersten Anfrage: Niemand soll eine Demo sehen, in der alles offline ist.
        if (demo.Enabled)
            foreach (var m in DemoMachine.All().Where(m => m.Online)) await ConnectAsync(m.Id);
        await base.StartAsync(ct);
    }

    private async Task ConnectAsync(Guid id)
    {
        tracker.Connected(id, new DemoHub.Connection(id, Lost));
        _online[id] = 0;
        await WithAsync(async db =>
        {
            var now = time.GetUtcNow();
            await AvailabilityLog.OpenAsync(db, id, now);
            return await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, now).SetProperty(a => a.ShutdownKind, (string?)null).SetProperty(a => a.ShutdownUtc, (DateTimeOffset?)null));
        });
    }

    private void Lost(Guid id) => _online.TryRemove(id, out _);

    /// <summary>Neustart oder Herunterfahren: Das Gerät meldet sich ab. Es kommt nach kurzer Zeit wieder, auch heruntergefahrene, sonst wäre die Demo bald leer.</summary>
    public void PowerOff(Guid id, bool restart) => Later(TimeSpan.FromSeconds(2), async () =>
    {
        if (!_online.TryRemove(id, out _)) return;
        tracker.Disconnected(id, DemoHub.ConnectionOf(id));
        await WithAsync(async db =>
        {
            var now = time.GetUtcNow();
            var changed = await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, now).SetProperty(a => a.ShutdownKind, restart ? ShutdownKind.Restart : ShutdownKind.Shutdown).SetProperty(a => a.ShutdownUtc, now));
            await AvailabilityLog.CloseAsync(db, id, now);
            return changed;
        });
        Later(TimeSpan.FromSeconds(restart ? 40 : 600), async () =>
        {
            if (!await WithAsync(db => db.Agents.AnyAsync(a => a.Id == id))) return;
            await WithAsync(db => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.BootTimeUtc, time.GetUtcNow())));
            await ConnectAsync(id);
        });
    });

    /// <summary>Führt etwas später aus, was am echten Gerät dauern würde.</summary>
    public void Later(TimeSpan delay, Func<Task> work) => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(delay, time);
            await work();
        }
        catch (Exception ex) { logger.LogWarning(ex, "Demo: nachgespielte Aktion fehlgeschlagen"); }
    });

    public async Task<T> WithAsync<T>(Func<BastionDbContext, Task<T>> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<BastionDbContext>());
    }

    public async Task WithServicesAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }

    /// <summary>Inventar angefordert: Es ändert sich nichts, aber der Stand ist danach neu.</summary>
    public void Inventory(Guid id) => Later(TimeSpan.FromSeconds(4), async () =>
    {
        await WithAsync(async db =>
        {
            var now = time.GetUtcNow();
            await db.AgentSnapshots.Where(s => s.AgentId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AtUtc, now));
            return await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastInventoryUtc, now).SetProperty(a => a.SoftwareUtc, a => a.SoftwareJson == null ? null : now)
                .SetProperty(a => a.ServicesUtc, a => a.ServicesJson == null ? null : now).SetProperty(a => a.UsersUtc, a => a.UsersJson == null ? null : now).SetProperty(a => a.HardwareUtc, a => a.HardwareJson == null ? null : now));
        });
        tracker.InventoryFinished(id);
    });

    /// <summary>Ein Auftrag, der am Gerät im Hintergrund laufen würde, ist fertig.</summary>
    public Task JobDoneAsync(Guid agent, string job, string message) => WithServicesAsync(async services =>
    {
        await services.GetRequiredService<AuditLog>().CompleteJobAsync(agent, job, true, message);
        await Queue.ActionQueue.CompleteAsync(services.GetRequiredService<BastionDbContext>(), agent, job, true, message);
    });

    /// <summary>Der Schritt hat diesmal geklappt, ein früherer Fehler dazu gilt als behoben.</summary>
    public Task InstalledAsync(Guid agent, string action, IEnumerable<string> keys) => WithServicesAsync(async services =>
    {
        foreach (var key in keys) await Updates.InstallErrors.SaveAsync(services.GetRequiredService<BastionDbContext>(), agent, new(action, key, key, "", true, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow);
    });

    /// <summary>„Gerät entfernen“ mit Deinstallation: Der Agent bestätigt, danach ist das Gerät weg.</summary>
    public void Remove(Guid id) => Later(TimeSpan.FromSeconds(3), async () =>
    {
        _online.TryRemove(id, out _);
        tracker.Disconnected(id, DemoHub.ConnectionOf(id));
        await WithAsync(db => db.Agents.Where(a => a.Id == id && a.RemovalRequestedUtc != null).ExecuteDeleteAsync());
    });

    /// <summary>Wake-on-LAN holt auch die Geräte zurück, die beim Start der Demo ausgeschaltet waren.</summary>
    public void Wake(Guid id) => Later(TimeSpan.FromSeconds(20), async () =>
    {
        if (_online.ContainsKey(id) || !await WithAsync(db => db.Agents.AnyAsync(a => a.Id == id))) return;
        await WithAsync(db => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.BootTimeUtc, time.GetUtcNow())));
        await ConnectAsync(id);
    });

    // ---- Gespeicherter Stand ----
    public Task<string?> ReadAsync(Guid agent, string kind) => WithAsync(async db => await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent) is { } device ? (await SnapshotStore.LoadAsync(db, device, kind, default)).Json : null);

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _edits = new();

    /// <summary>Ändert den gespeicherten Stand und speichert ihn auf dem normalen Weg.</summary>
    /// <param name="change">Liefert den neuen Stand oder null, wenn es das Gesuchte nicht gibt.</param>
    /// <returns>Der neue Stand, null = nichts geändert.</returns>
    public async Task<string?> EditAsync<T>(Guid agent, string kind, Func<T, T?> change) where T : class
    {
        var gate = _edits.GetOrAdd(agent, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            if (await ReadAsync(agent, kind) is not { } before || JsonSerializer.Deserialize<T>(before, JsonSerializerOptions.Web) is not { } value || change(value) is not { } after) return null;
            var json = JsonSerializer.Serialize(after, JsonSerializerOptions.Web);
            await WithAsync(async db =>
            {
                await SnapshotStore.SaveAsync(db, agent, kind, json, time.GetUtcNow());
                if (after is not UpdateStateDto state || await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent) is not { } device || PendingUpdates.Merge(HealthStore.Parse(device.HealthJson), state, device.OsPlatform == "windows") is not { } health) return 0;
                var text = HealthStore.Serialize(health with { RebootPending = state.RebootPending });
                return await db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, text));
            });
            return json;
        }
        finally { gate.Release(); }
    }

    // ---- Was nur im Speicher steht, solange die Demo läuft ----
    public sealed record Running(string Id, DateTimeOffset Started, string Data);
    private readonly ConcurrentDictionary<(Guid, string), Running> _running = new();
    public void Begin(Guid agent, string what, string data) => _running[(agent, what)] = new(Guid.NewGuid().ToString("N"), time.GetUtcNow(), data);
    public Running? Current(Guid agent, string what) => _running.GetValueOrDefault((agent, what));
    public void End(Guid agent, string what) => _running.TryRemove((agent, what), out _);

    private readonly ConcurrentDictionary<string, byte> _seen = new();
    public bool FirstTime(string key) => _seen.TryAdd(key, 0);

    private readonly ConcurrentDictionary<(Guid, int), byte> _killed = new();
    public void Kill(Guid agent, int pid) => _killed[(agent, pid)] = 0;
    public IReadOnlySet<int> Killed(Guid agent) => _killed.Keys.Where(k => k.Item1 == agent).Select(k => k.Item2).ToHashSet();

    private readonly ConcurrentDictionary<(Guid Agent, string Id), InstallJobDto> _installs = new();
    public void Install(Guid agent, InstallJobDto job) => _installs[(agent, job.Id)] = job;
    public void Dismiss(Guid agent, string id) => _installs.TryRemove((agent, id), out _);
    public List<InstallJobDto> Installs(Guid agent) => [.. _installs.Where(i => i.Key.Agent == agent).Select(i => i.Value).OrderBy(i => i.StartedUtc)];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!demo.Enabled) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var (now, ids) = (time.GetUtcNow(), _online.Keys.ToList());
                await WithAsync(db => db.Agents.Where(a => ids.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastSeenUtc, now), stop));
                await WithServicesAsync(services => DemoChecks.TickAsync(services, ids, now, stop));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Demo: Geräte nicht aufgefrischt"); }
            for (var waited = TimeSpan.Zero; waited < Beat; waited += DemoChecks.LiveBeat)
            {
                await Task.Delay(DemoChecks.LiveBeat, time, stop);
                await WithServicesAsync(services => { DemoChecks.ShowLive(services, time.GetUtcNow()); return Task.CompletedTask; });
            }
        }
    }
}
