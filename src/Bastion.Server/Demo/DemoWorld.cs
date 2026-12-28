using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>Hält die erfundenen Geräte am Leben: verbindet sie beim Start, meldet sie regelmäßig, startet sie nach und holt sie nach einem Neustart zurück.</summary>
public sealed class DemoWorld(DemoMode demo, AgentConnectionTracker tracker, IServiceScopeFactory scopes, Updates.InstallQueues installs, TimeProvider time, ILogger<DemoWorld> logger) : BackgroundService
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
            await WithAsync(db => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.BootTimeUtc, time.GetUtcNow()).SetProperty(a => a.StartedUtc, time.GetUtcNow())));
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
    public void Inventory(Guid id) => Later(TimeSpan.FromSeconds(2), async () =>
    {
        tracker.InventoryStarted(id, time.GetUtcNow());
        await Task.Delay(TimeSpan.FromSeconds(4), time);
        await WithAsync(async db =>
        {
            var now = time.GetUtcNow();
            await db.AgentSnapshots.Where(s => s.AgentId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.AtUtc, now));
            return await db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastInventoryUtc, now).SetProperty(a => a.SoftwareUtc, a => a.SoftwareJson == null ? null : now)
                .SetProperty(a => a.ServicesUtc, a => a.ServicesJson == null ? null : now).SetProperty(a => a.UsersUtc, a => a.UsersJson == null ? null : now).SetProperty(a => a.HardwareUtc, a => a.HardwareJson == null ? null : now));
        });
        tracker.InventoryFinished(id, time.GetUtcNow());
    });

    /// <summary>Ein Auftrag, der am Gerät im Hintergrund laufen würde, ist fertig.</summary>
    public Task JobDoneAsync(Guid agent, string job, string message) => WithServicesAsync(async services =>
    {
        await services.GetRequiredService<AuditLog>().CompleteJobAsync(agent, job, true, message);
        var db = services.GetRequiredService<BastionDbContext>();
        await Queue.ActionQueue.CompleteAsync(db, agent, job, true, message);
        await services.GetRequiredService<Patching.PatchService>().CompleteAsync(db, agent, new(job, true, message), CancellationToken.None);
        await services.GetRequiredService<Packages.PackageService>().CompleteAsync(db, agent, new(job, true, message), CancellationToken.None);
        await services.GetRequiredService<Jobs.JobService>().CompleteAsync(db, agent, new(job, true, message), CancellationToken.None);
    });

    /// <summary>Meldet jedes Update eines Auftrags einzeln, wie der Agent. Die Firmware lässt sich in der Demo nur mit Fehlern installieren, damit man auch das einmal sieht.</summary>
    private Task ReportAsync(Guid agent, InstallJobDto job) => WithServicesAsync(async services =>
    {
        foreach (var key in job.Items ?? [])
            await services.GetRequiredService<Patching.PatchService>().ReportAsync(services.GetRequiredService<BastionDbContext>(), agent, new(InstallActions.Upgrade, key, key, "", true, time.GetUtcNow(), Code: key == "fw" ? unchecked((int)0x8024200B) : null, JobId: job.Id, Partial: key == "fw"), CancellationToken.None);
    });

    /// <summary>Ändert, was das Gerät über seinen Zustand meldet.</summary>
    public Task HealthAsync(Guid agent, Func<AgentHealthDto, AgentHealthDto> change) => WithAsync(async db =>
    {
        if (HealthStore.Parse(await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.HealthJson).FirstOrDefaultAsync()) is not { } health) return 0;
        var text = HealthStore.Serialize(change(health));
        return await db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.HealthJson, text));
    });

    /// <summary>Der Schritt hat diesmal geklappt, ein früherer Fehler dazu gilt als behoben.</summary>
    public Task InstalledAsync(Guid agent, string action, IEnumerable<string> keys) => WithServicesAsync(async services =>
    {
        foreach (var key in keys) await Updates.InstallErrors.SaveAsync(services.GetRequiredService<BastionDbContext>(), agent, new(action, key, key, "", true, DateTimeOffset.UtcNow), DateTimeOffset.UtcNow);
    });

    /// <summary>„Gerät entfernen“ mit Deinstallation: Der Agent fängt an, meldet sich ab und bestätigt nach einer Weile, dass er weg ist.</summary>
    public void Remove(Guid id) => Later(TimeSpan.FromSeconds(1), async () =>
    {
        UninstallTicketDto? ticket = null;
        await WithServicesAsync(async services => ticket = await services.GetRequiredService<Uninstalls>().StartAsync(id));
        if (ticket is null) return;
        _online.TryRemove(id, out _);
        tracker.Disconnected(id, DemoHub.ConnectionOf(id));
        await Task.Delay(TimeSpan.FromSeconds(20), time);
        await WithServicesAsync(services => services.GetRequiredService<Uninstalls>().ReportAsync(new(id, ticket.Ticket, true)));
    });

    /// <summary>Wake-on-LAN holt auch die Geräte zurück, die beim Start der Demo ausgeschaltet waren.</summary>
    public void Wake(Guid id) => Later(TimeSpan.FromSeconds(20), async () =>
    {
        if (_online.ContainsKey(id) || !await WithAsync(db => db.Agents.AnyAsync(a => a.Id == id))) return;
        await WithAsync(db => db.Agents.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.BootTimeUtc, time.GetUtcNow()).SetProperty(a => a.StartedUtc, time.GetUtcNow())));
        await ConnectAsync(id);
    });

    // ---- Gespeicherter Stand ----
    public Task<string?> ReadAsync(Guid agent, string kind) => WithAsync(async db => await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agent) is { } device ? (await SnapshotStore.LoadAsync(db, device, kind, default)).Json : null);

    public Task DrivesAsync(Guid agent, Func<List<DriveDto>, List<DriveDto>> change) => WithAsync(async db =>
    {
        if (await db.Agents.AsNoTracking().Where(a => a.Id == agent).Select(a => a.DrivesJson).FirstOrDefaultAsync() is not { } before || JsonSerializer.Deserialize<List<DriveDto>>(before) is not { } list) return 0;
        var json = JsonSerializer.Serialize(change(list));
        return await db.Agents.Where(a => a.Id == agent).ExecuteUpdateAsync(s => s.SetProperty(a => a.DrivesJson, json));
    });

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

    private readonly ConcurrentDictionary<Guid, List<DemoDirectory.Draft.Node>> _deleted = new();
    /// <summary>Was seit dem Start im Verzeichnis eines Domänencontrollers gelöscht wurde, samt allen Angaben zum Wiederherstellen.</summary>
    internal List<DemoDirectory.Draft.Node> Deleted(Guid agent) => _deleted.GetOrAdd(agent, _ => []);
    /// <summary>Die offene Rückfrage vor einem Neustart je Gerät. Eine neue löst die alte ab, eine abgesagte startet nichts mehr.</summary>
    private readonly ConcurrentDictionary<Guid, string> _asked = new();
    public void Ask(Guid agent, string job) => _asked[agent] = job;
    public bool Unask(Guid agent, string? job = null) => job is null ? _asked.TryRemove(agent, out _) : _asked.TryRemove(new(agent, job));

    private readonly ConcurrentDictionary<string, byte> _seen = new();
    public bool FirstTime(string key) => _seen.TryAdd(key, 0);

    private readonly ConcurrentDictionary<(Guid, int), byte> _killed = new();
    public void Kill(Guid agent, int pid) => _killed[(agent, pid)] = 0;
    public IReadOnlySet<int> Killed(Guid agent) => _killed.Keys.Where(k => k.Item1 == agent).Select(k => k.Item2).ToHashSet();

    // ---- Warteschlange der Installationen, wie am echten Gerät eine nach der anderen ----
    private sealed class DemoQueue { public readonly List<(InstallJobDto Job, Func<Task> Finish)> Entries = []; public bool Running; }
    private readonly ConcurrentDictionary<Guid, DemoQueue> _queues = new();

    public List<InstallJobDto> Installs(Guid agent)
    {
        var queue = _queues.GetOrAdd(agent, _ => new());
        lock (queue) return Places(queue);
    }

    private static List<InstallJobDto> Places(DemoQueue queue)
    {
        var place = 0;
        return [.. queue.Entries.Select(e => e.Job.Status == "queued" ? e.Job with { Place = ++place } : e.Job).Reverse()];
    }

    private void Publish(Guid agent, DemoQueue queue)
    {
        List<InstallJobDto> list;
        lock (queue) list = Places(queue);
        installs.Set(agent, [.. list.Select(j => j with { Output = "" })]);
    }

    /// <param name="finish">Bekommt die Nummer des Auftrags.</param>
    public (string Job, string Text) Enqueue(Guid agent, InstallJobDto job, Func<string, Task> finish) => Enqueue(agent, job, () => finish(job.Id));

    /// <returns>Nummer des Auftrags und die Antwort darauf.</returns>
    public (string Job, string Text) Enqueue(Guid agent, InstallJobDto job, Func<Task> finish)
    {
        var queue = _queues.GetOrAdd(agent, _ => new());
        int open, place;
        lock (queue)
        {
            if (queue.Entries.FirstOrDefault(e => e.Job.Status is "queued" or "running" && (e.Job.Op is "uninstall" or "appuninstall") == (job.Op is "uninstall" or "appuninstall") && job.Items is { Count: > 0 } items && items.All(i => e.Job.Items?.Contains(i, StringComparer.OrdinalIgnoreCase) == true)).Job is { } same)
                return (same.Id, "Das steht auf diesem Gerät schon in der Warteschlange.");
            open = queue.Entries.Count(e => e.Job.Status is "queued" or "running");
            queue.Entries.Add((job, finish));
            place = queue.Entries.Count(e => e.Job.Status == "queued");
            foreach (var old in queue.Entries.Where(e => e.Job.Status is "ok" or "failed").SkipLast(10).ToList()) queue.Entries.Remove(old);
            if (!queue.Running) { queue.Running = true; Later(TimeSpan.Zero, () => RunQueueAsync(agent, queue)); }
        }
        Publish(agent, queue);
        return (job.Id, open == 0 ? job.Op switch { "appupgrade" => "Aktualisierung gestartet.", Reinstall.Op => "Neuinstallation gestartet.", "appuninstall" or "uninstall" => "Deinstallation gestartet.", _ => "Installation gestartet." } : $"In die Warteschlange eingereiht, Platz {place}.");
    }

    public bool RemoveInstall(Guid agent, string id)
    {
        var queue = _queues.GetOrAdd(agent, _ => new());
        lock (queue) if (queue.Entries.RemoveAll(e => e.Job.Id == id && e.Job.Status != "running") == 0) return false;
        Publish(agent, queue);
        return true;
    }

    private async Task RunQueueAsync(Guid agent, DemoQueue queue)
    {
        bool Change(string id, Func<InstallJobDto, InstallJobDto> change)
        {
            lock (queue)
            {
                var at = queue.Entries.FindIndex(e => e.Job.Id == id);
                if (at < 0) return false;
                queue.Entries[at] = (change(queue.Entries[at].Job), queue.Entries[at].Finish);
            }
            Publish(agent, queue);
            return true;
        }
        for (var first = true; ; first = false)
        {
            (InstallJobDto Job, Func<Task> Finish) next;
            lock (queue)
            {
                next = queue.Entries.FirstOrDefault(e => e.Job.Status == "queued");
                if (next.Job is null) { queue.Running = false; return; }
            }
            var (id, name) = (next.Job.Id, next.Job.Name);
            // Auf manchen Geräten installiert gerade jemand anderes, so ist auch das Warten zu sehen.
            if (first && agent.ToByteArray()[0] % 2 == 0)
            {
                Change(id, j => j with { Wait = "Auf dem Gerät läuft eine andere Installation: " + (DemoMachine.All().First(m => m.Id == agent).Windows ? "LibreOffice 26.2" : "apt-get") });
                await Task.Delay(TimeSpan.FromSeconds(12), time);
            }
            if (!Change(id, j => j with { Status = "running", Wait = null, StartedUtc = time.GetUtcNow(), Output = $"{name} wird heruntergeladen …\n" })) continue;
            await Task.Delay(TimeSpan.FromSeconds(5), time);
            Change(id, j => j with { Output = j.Output + "Prüfsumme stimmt\nInstallationsprogramm läuft …\n" });
            await Task.Delay(TimeSpan.FromSeconds(4), time);
            await next.Finish();
            Change(id, j => j with { Status = "ok", FinishedUtc = time.GetUtcNow(), ExitCode = 0, Output = j.Output + "Erfolgreich beendet\n" });
            await ReportAsync(agent, next.Job);
            await JobDoneAsync(agent, id, "Erfolgreich");
        }
    }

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
