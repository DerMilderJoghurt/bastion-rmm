using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.LocalGroups;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Queue;

/// <summary>
/// Aufträge für Geräte, die gerade offline sind (ab 0.70.4). Meldet sich das Gerät, führt Bastion sie in der Reihenfolge aus, in der sie
/// erteilt wurden, einen Neustart zuletzt. Vorher prüft es, ob das Recht dafür noch besteht und ob der Eintrag am Gerät noch der ist, den der
/// Techniker gesehen hat. Der Eintrag im Activity Feed bekommt das Ergebnis nachgetragen.
/// </summary>
public sealed class ActionQueue(IServiceScopeFactory scopes, AgentConnectionTracker tracker, AgentActionService actions, Updates.InstallQueues installs, LocalGroupService groups, Notices.NoticeService notices, QueueSettings settings,
    IHubContext<AgentHub, IAgentHubClient> hub, IDataProtectionProvider dataProtection, IOptions<BastionOptions> options, TimeProvider time, ILogger<ActionQueue> logger) : BackgroundService
{
    /// <summary>Kennung im Activity Feed, solange der Auftrag wartet.</summary>
    public const string JobPrefix = "queue:";
    public const string Marker = "queued:";
    /// <summary>Zweck, unter dem die Einzelheiten eines Auftrags verschlüsselt sind.</summary>
    internal const string Purpose = "Bastion.Queue.Args.v1";
    public const int MaxPerDevice = 200;
    private const int AtOnce = 10;
    /// <summary>So lange lässt Bastion dem Agent nach dem Verbinden Zeit für die erste Meldung.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(20), Keep = TimeSpan.FromDays(30), JobLimit = TimeSpan.FromMinutes(90), Again = TimeSpan.FromMinutes(1);

    private readonly IDataProtector _protector = dataProtection.CreateProtector(Purpose);
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    private static readonly ConcurrentDictionary<string, (bool Ok, string Message, DateTimeOffset At)> Early = new();

    // ---------- Vormerken ----------

    /// <summary>Merkt den Auftrag vor. Der Aufrufer hat das Recht schon geprüft.</summary>
    /// <param name="details">Einzelheiten wie im Activity Feed, ohne Kennwörter.</param>
    public async Task<AgentActionResult> AddAsync(BastionDbContext db, AuditLog audit, AgentEntity agent, string permission, string kind, IReadOnlyDictionary<string, string> args, string action, string details,
        UserAccess access, CancellationToken ct)
    {
        if (agent.RemovalRequestedUtc is not null) return new(false, "Das Gerät wird gerade entfernt.");
        if (!SmallAgents.Can(agent, kind)) return new(false, SmallAgents.Refusal);
        if (AgentFeatures.MinVersionFor(kind, args) is { } min && !AgentFeatures.Supports(agent.AgentVersion, min) && !options.Value.AgentAutoUpdate)
            return new(false, $"Das Gerät ist offline, und dafür braucht es mindestens Agent {min}, installiert ist {agent.AgentVersion}.");
        var open = await db.QueuedActions.AsNoTracking().Where(q => q.AgentId == agent.Id && q.State == QueuedActionEntity.Waiting).ToListAsync(ct);
        if (open.Any(q => q.Kind == kind && Unprotect(q.ArgsProtected) is { } same && same.Count == args.Count && same.All(a => args.TryGetValue(a.Key, out var v) && v == a.Value)))
            return new(true, "Das ist für dieses Gerät schon vorgemerkt.", Marker);
        if (open.Count >= MaxPerDevice) return new(false, $"Für dieses Gerät sind schon {MaxPerDevice} Aufträge vorgemerkt.");

        var now = time.GetUtcNow();
        var source = QueueRules.SourceOf(kind);
        var row = new QueuedActionEntity
        {
            Id = Guid.CreateVersion7(), AgentId = agent.Id, Kind = kind, Action = action, Details = Clip(details, 2000), Permission = permission, UserId = access.UserId, ApiKeyId = access.ApiKeyId, UserName = Clip(access.UserName, 64),
            ArgsProtected = _protector.Protect(JsonSerializer.Serialize(args)), SeenJson = source is null ? null : QueueRules.Find(kind, args, (await SnapshotStore.LoadAsync(db, agent, source, ct)).Json),
            CreatedUtc = now, ExpiresUtc = now + settings.For(kind),
        };
        db.QueuedActions.Add(row);
        await db.SaveChangesAsync(ct);
        db.Entry(row).State = EntityState.Detached;
        await audit.WriteAsync(action, agent, details, ct, jobId: JobPrefix + row.Id.ToString("N"));
        return new(true, $"Das Gerät ist offline. Vorgemerkt: Bastion führt es aus, sobald es sich meldet, spätestens bis {row.ExpiresUtc.ToLocalTime():dd.MM.yyyy HH:mm}.", Marker + row.Id);
    }

    /// <returns>null = zurückgenommen, sonst warum nicht.</returns>
    public async Task<string?> CancelAsync(BastionDbContext db, AuditLog audit, QueuedActionEntity row, string user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var done = await db.QueuedActions.Where(q => q.Id == row.Id && q.State == QueuedActionEntity.Waiting).ExecuteUpdateAsync(s => s.SetProperty(q => q.State, QueuedActionEntity.Cancelled)
            .SetProperty(q => q.ArgsProtected, (string?)null).SetProperty(q => q.SeenJson, (string?)null).SetProperty(q => q.FinishedUtc, now).SetProperty(q => q.Message, $"Zurückgenommen von {user}"), ct);
        if (done == 0) return "Der Auftrag läuft schon oder ist erledigt.";
        await audit.CompleteJobAsync(row.AgentId, JobPrefix + row.Id.ToString("N"), false, $"Zurückgenommen von {user}");
        return null;
    }

    private Dictionary<string, string>? Unprotect(string? text)
    {
        if (text is null) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(_protector.Unprotect(text)); }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException) { return null; }
    }

    // ---------- Ausführen ----------

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), time);
        var first = true;
        var cleaned = DateTimeOffset.MinValue;
        do
        {
            try
            {
                if (first) { await RecoverAsync(ct); first = false; }
                var now = time.GetUtcNow();
                if (now - cleaned > TimeSpan.FromMinutes(5)) { await CleanAsync(now, ct); cleaned = now; }
                await RoundAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgemerkte Aufträge nicht abgearbeitet"); }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>Was beim letzten Beenden des Servers gerade unterwegs war, hat vielleicht gewirkt. Noch einmal führt Bastion es nicht aus.</summary>
    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        foreach (var row in await db.QueuedActions.Where(q => q.State == QueuedActionEntity.Running && q.JobId == null).ToListAsync(ct))
            await FinishAsync(db, audit, row, QueuedActionEntity.Failed, "Der Server wurde dabei neu gestartet. Ob es gewirkt hat, zeigt der Reiter.");
    }

    internal async Task CleanAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        foreach (var row in await db.QueuedActions.Where(q => q.State == QueuedActionEntity.Waiting && q.ExpiresUtc < now).ToListAsync(ct))
            await FinishAsync(db, audit, row, QueuedActionEntity.Expired, "Verfallen, das Gerät hat sich nicht rechtzeitig gemeldet.");
        var lost = now - JobLimit;
        foreach (var row in await db.QueuedActions.Where(q => q.State == QueuedActionEntity.Running && q.JobId != null && q.StartedUtc < lost).ToListAsync(ct))
            // Am Gerät wartet er vielleicht noch hinter anderen Installationen.
            if (!installs.Pending(row.AgentId, row.JobId))
            await FinishAsync(db, audit, row, QueuedActionEntity.Failed, "Keine Rückmeldung vom Gerät, vermutlich wurde es neu gestartet.");
        var old = now - Keep;
        await db.QueuedActions.Where(q => q.FinishedUtc != null && q.FinishedUtc < old).ExecuteDeleteAsync(ct);
    }

    internal async Task RoundAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        await notices.DeliverQueuedAsync(db, Settle, ct);
        var waiting = await db.QueuedActions.AsNoTracking().Where(q => q.State == QueuedActionEntity.Waiting).Select(q => q.AgentId).Distinct().ToListAsync(ct);
        var now = time.GetUtcNow();
        foreach (var id in waiting)
        {
            if (_busy.Count >= AtOnce) break;
            if (tracker.ConnectedSince(id) is not { } since || now - since < Settle || !_busy.TryAdd(id, 0)) continue;
            _ = Task.Run(async () =>
            {
                try { await RunDeviceAsync(id, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgemerkte Aufträge auf {AgentId} fehlgeschlagen", id); }
                finally { _busy.TryRemove(id, out _); }
            }, CancellationToken.None);
        }
    }

    private async Task RunDeviceAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        // Eine laufende Installation zuerst zu Ende bringen, der Agent nimmt nur eine auf einmal an.
        if (await db.QueuedActions.AnyAsync(q => q.AgentId == id && q.State == QueuedActionEntity.Running, ct)) return;
        var rows = await db.QueuedActions.Where(q => q.AgentId == id && q.State == QueuedActionEntity.Waiting).OrderBy(q => q.Kind == AgentActions.Restart).ThenBy(q => q.CreatedUtc).ThenBy(q => q.Id).ToListAsync(ct);
        var current = new Dictionary<string, string>();
        var changed = false;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var now = time.GetUtcNow();
            if (!tracker.IsConnected(id)) break;
            if (row.ExpiresUtc < now) { await FinishAsync(db, audit, row, QueuedActionEntity.Expired, "Verfallen, das Gerät hat sich nicht rechtzeitig gemeldet."); continue; }
            if (row.StartedUtc is { } tried && now - tried < Again) break;
            var agent = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == id, ct);
            if (agent is null || agent.RemovalRequestedUtc is not null) return;
            if (Unprotect(row.ArgsProtected) is not { } args) { await FinishAsync(db, audit, row, QueuedActionEntity.Failed, "Der Auftrag ließ sich nicht mehr entschlüsseln."); continue; }
            if (!await AllowedAsync(db, row, agent, ct)) { await FinishAsync(db, audit, row, QueuedActionEntity.Failed, $"{row.UserName} hat das Recht dafür nicht mehr."); continue; }
            // Nach einem Agent-Update geht es weiter.
            if (AgentFeatures.MinVersionFor(row.Kind, args) is { } min && !AgentFeatures.Supports(agent.AgentVersion, min) && options.Value.AgentAutoUpdate) { await LaterAsync(db, row, $"Wartet auf das Update des Agents auf {min}.", ct); break; }

            if (row.Kind == AgentActions.Restart)
            {
                // Erst das Inventar nach dem Verbinden sagt, wann das Gerät zuletzt gestartet ist.
                if (tracker.ConnectedSince(id) is { } since && (agent.LastInventoryUtc is null || agent.LastInventoryUtc < since) && now - since < TimeSpan.FromMinutes(5)) break;
                if (agent.BootTimeUtc is { } boot && boot > row.CreatedUtc) { await FinishAsync(db, audit, row, QueuedActionEntity.Done, "Nicht mehr nötig, das Gerät ist seitdem schon neu gestartet."); continue; }
            }
            if (QueueRules.SourceOf(row.Kind) is { } source)
            {
                if (!current.TryGetValue(source, out var json))
                {
                    var list = await actions.RunAsync(id, source, new Dictionary<string, string>(), AuditLog.SystemActor, ct);
                    if (!list.Ok || SnapshotStore.Normalize(source, list.Output) is not { } fresh)
                    {
                        if (!tracker.IsConnected(id)) break;
                        await FinishAsync(db, audit, row, QueuedActionEntity.Failed, $"Der aktuelle Stand am Gerät ließ sich nicht lesen: {(list.Ok ? "Antwort unlesbar" : list.Message)}");
                        continue;
                    }
                    current[source] = json = fresh;
                }
                var verdict = QueueRules.Check(row.Kind, args, row.SeenJson, QueueRules.Find(row.Kind, args, json));
                if (verdict.Text is not null) { await FinishAsync(db, audit, row, verdict.Ok ? QueuedActionEntity.Done : QueuedActionEntity.Failed, verdict.Text); continue; }
                current.Remove(source);
            }

            // In der Zwischenzeit kann ihn jemand zurückgenommen haben.
            if (await db.QueuedActions.Where(q => q.Id == row.Id && q.State == QueuedActionEntity.Waiting).ExecuteUpdateAsync(s => s.SetProperty(q => q.State, QueuedActionEntity.Running).SetProperty(q => q.StartedUtc, now), CancellationToken.None) == 0) continue;
            (row.State, row.StartedUtc) = (QueuedActionEntity.Running, now);
            var result = await RunAsync(db, agent, row, args);
            if (!result.Ok && PackageTakeovers.IsLater(result.Message) && (row.Kind == AgentActions.UpdateAction || !tracker.IsConnected(id)))
            {
                (row.State, row.Message) = (QueuedActionEntity.Waiting, Clip(result.Message, 1000));
                await db.SaveChangesAsync(CancellationToken.None);
                break;
            }
            if (result.JobId() is { } job)
            {
                (row.JobId, row.ArgsProtected, row.SeenJson, row.Message) = (job, null, null, null);
                await db.SaveChangesAsync(CancellationToken.None);
                await db.AuditLog.Where(a => a.AgentId == id && a.JobId == JobPrefix + row.Id.ToString("N")).ExecuteUpdateAsync(s => s.SetProperty(a => a.JobId, job), CancellationToken.None);
                // Kurze Aufträge sind fertig, bevor ihre Nummer gespeichert ist.
                if (Early.TryRemove(job, out var early)) { await CompleteAsync(db, id, job, early.Ok, early.Message); await audit.CompleteJobAsync(id, job, early.Ok, early.Message); }
                break;
            }
            await FinishAsync(db, audit, row, result.Ok ? QueuedActionEntity.Done : QueuedActionEntity.Failed, result.Message);
            changed |= result.Ok && row.Kind != AgentActions.Restart;
        }
        if (changed && tracker.IsConnected(id)) await hub.RequestInventoryAsync(tracker, id);
    }

    private async Task<AgentActionResult> RunAsync(BastionDbContext db, AgentEntity agent, QueuedActionEntity row, Dictionary<string, string> args)
    {
        // Wie beim direkten Klick: Der neue Stand der Gruppen kommt gleich mit.
        if (row.Kind == AgentActions.LocalGroups)
            return await groups.SendAsync(db, agent, args, row.UserName, CancellationToken.None) is { Ok: false } problem
                ? new(false, problem.Message!) : new(true, args.GetValueOrDefault("op") switch { "create" => "Gruppe angelegt.", "edit" => "Gruppe geändert.", "delete" => "Gruppe gelöscht.", _ => args.GetValueOrDefault("add") == "1" ? "In die Gruppe aufgenommen." : "Aus der Gruppe entfernt." });
        // Am Gerät kann inzwischen jemand arbeiten, deshalb nie ganz ohne Vorwarnung.
        if (row.Kind == AgentActions.Restart && (!int.TryParse(args.GetValueOrDefault("delay"), out var delay) || delay < ScheduledRestartService.WarningSeconds)) args["delay"] = ScheduledRestartService.WarningSeconds.ToString();
        var result = await actions.RunAsync(agent.Id, row.Kind, args, row.UserName, CancellationToken.None);
        if (result.Ok && row.Kind is AgentActions.FirewallAction or AgentActions.AutostartAction && QueueRules.SourceOf(row.Kind) is { } source && SnapshotStore.Normalize(source, result.Output) is { } json)
            await SnapshotStore.SaveAsync(db, agent.Id, source, json, time.GetUtcNow(), CancellationToken.None);
        if (result.Ok && row.Kind == AgentActions.SystemAction) await SystemOps.StoreAsync(db, agent.Id, args["area"], result.Output, time.GetUtcNow(), CancellationToken.None);
        return result;
    }

    /// <summary>Gilt das Recht noch? Zwischen Vormerken und Ausführen können Wochen liegen.</summary>
    internal static async Task<bool> AllowedAsync(BastionDbContext db, QueuedActionEntity row, AgentEntity agent, CancellationToken ct)
        => (row.UserId is { } user && await db.Users.AnyAsync(u => u.Id == user && !u.Disabled, ct) ? new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, user, ct))
            : row.ApiKeyId is { } key ? await Api.ApiKeys.AccessLaterAsync(db, key, ct)
            : EffectiveAccess.None).Has(row.Permission, agent.Site?.CustomerId);

    private static async Task LaterAsync(BastionDbContext db, QueuedActionEntity row, string message, CancellationToken ct)
    {
        if (row.Message == message) return;
        row.Message = message;
        await db.SaveChangesAsync(ct);
    }

    private async Task FinishAsync(BastionDbContext db, AuditLog audit, QueuedActionEntity row, string state, string message)
    {
        // Kennwörter bleiben keinen Augenblick länger liegen als nötig.
        var job = row.JobId ?? JobPrefix + row.Id.ToString("N");
        (row.State, row.Message, row.FinishedUtc, row.ArgsProtected, row.SeenJson) = (state, Clip(message, 1000), time.GetUtcNow(), null, null);
        await db.SaveChangesAsync(CancellationToken.None);
        await audit.CompleteJobAsync(row.AgentId, job, state == QueuedActionEntity.Done, message);
    }

    /// <summary>Der Agent meldet das Ende einer Installation.</summary>
    public static async Task CompleteAsync(BastionDbContext db, Guid agent, string job, bool ok, string message)
    {
        var (state, text, now) = (ok ? QueuedActionEntity.Done : QueuedActionEntity.Failed, Clip(message, 1000), DateTimeOffset.UtcNow);
        if (await db.QueuedActions.Where(q => q.AgentId == agent && q.JobId == job && q.State == QueuedActionEntity.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.State, state).SetProperty(q => q.Message, text).SetProperty(q => q.FinishedUtc, now)) > 0) return;
        if (!await db.QueuedActions.AnyAsync(q => q.AgentId == agent && q.State == QueuedActionEntity.Running && q.JobId == null)) return;
        foreach (var old in Early.Where(e => now - e.Value.At > TimeSpan.FromMinutes(10))) Early.TryRemove(old.Key, out _);
        Early[job] = (ok, message, now);
    }

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
}

public static class QueuedResults
{
    /// <summary>Wurde der Auftrag nur vorgemerkt?</summary>
    public static bool Queued(this AgentActionResult result) => result.Ok && result.Output?.StartsWith(ActionQueue.Marker, StringComparison.Ordinal) == true;
}
