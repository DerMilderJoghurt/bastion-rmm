using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Ein Gerät, auf dem ein Skript laufen soll.</summary>
/// <param name="Problem">Warum es hier nicht laufen kann, null = es kann.</param>
public sealed record ScriptTarget(AgentEntity Agent, string? Problem);

/// <summary>Skripte auf mehreren Geräten zugleich und selbst eingegebene Skripte (ab 0.117.0). Gestartet wird im Hintergrund, jedes Gerät hat seinen eigenen Lauf.</summary>
public sealed class ScriptBatches(BastionDbContext db, UserAccess userAccess, RemoteRules rules, AgentConnectionTracker tracker, AuditLog audit, IHttpContextAccessor http, IServiceScopeFactory scopes, IHostApplicationLifetime life, TimeProvider time,
    ILogger<ScriptBatches> logger)
{
    public const int MaxDevices = 1000;
    /// <summary>So viele Geräte bekommen ihren Auftrag gleichzeitig.</summary>
    private const int AtOnce = 16;
    /// <summary>Danach kommt ein Start nicht mehr, der Server wurde dazwischen neu gestartet.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);
    public const string NotStarted = "Nicht gestartet, weil der Server dazwischen neu gestartet wurde.";

    private static string Missing(string right) => $"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.";

    /// <summary>Macht aus dem, was jemand eingetippt hat, eine Fassung. Sie läuft überall, wo es die Sprache gibt.</summary>
    public static (ScriptDefinition? Definition, string? Problem) Own(string? shell, string? edition, int? bits, bool user, int? seconds, string? text)
    {
        var d = new ScriptDefinition
        {
            Shell = string.IsNullOrEmpty(shell) ? ScriptShells.PowerShell : shell, Edition = string.IsNullOrEmpty(edition) ? ScriptSetupDto.Five : edition, Bits = bits ?? 64, User = user, Seconds = seconds ?? new ScriptDefinition().Seconds, Script = text ?? "",
        };
        return ScriptRules.Check(d with { Platforms = [.. ScriptRules.AllPlatforms.Where(p => ScriptRules.Fits(d, p))] });
    }

    /// <summary>Die Geräte, die der Benutzer sehen darf, und was gegen einen Lauf spricht. Andere kommen gar nicht vor.</summary>
    /// <param name="script">Was laufen soll, null = nur prüfen, ob überhaupt etwas geht.</param>
    /// <param name="own">Selbst eingegeben: braucht zusätzlich das Recht für die Shell.</param>
    public async Task<List<ScriptTarget>> TargetsAsync(IReadOnlyCollection<Guid> ids, ScriptUse? script, bool own, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking().Include(a => a.Site!.Customer), access, Permissions.DevicesView).Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        var locks = await rules.ResolveAsync(db, agents, ct);
        return [.. agents.OrderBy(a => a.Hostname, StringComparer.CurrentCultureIgnoreCase).Select(a => new ScriptTarget(a, Problem(a)))];

        string? Problem(AgentEntity a)
        {
            var customer = a.Site?.CustomerId;
            if (!access.Has(Permissions.LibraryRun, customer)) return Missing(Permissions.LibraryRun);
            if (own && !access.Has(Permissions.RemoteShell, customer)) return Missing(Permissions.RemoteShell);
            if (a.RemovalRequestedUtc is not null) return "Das Gerät wird gerade entfernt.";
            if (!SmallAgents.Can(a, AgentActions.ScriptRun)) return "Auf diesem Gerät kann der Agent keine Skripte ausführen.";
            // Wer an einem Gerät das Terminal sperrt, will dort auch keine Skripte.
            if (locks[a.Id].Lock(RemoteFunctions.GroupOf(a), RemoteFunctions.Shell) is not null) return $"„{RemoteFunctions.Find(RemoteFunctions.Shell).Label}“ ist für dieses Gerät gesperrt.";
            if (script is not null && ScriptLauncher.Unable(script.Definition, script.Name, a) is { } unable) return unable;
            return tracker.IsConnected(a.Id) ? null : AgentActionService.Offline;
        }
    }

    /// <summary>Hält den Start fest und schickt die Aufträge los. Kommt zurück, bevor alle Geräte ihn haben.</summary>
    public async Task<ScriptBatchEntity> StartAsync(ScriptUse use, bool own, IReadOnlyList<ScriptTarget> targets, IReadOnlyDictionary<string, ScriptValue>? values, CancellationToken ct)
    {
        var batch = await AddAsync(use, own, targets, ct);
        var by = new ScriptStarter(UserAccess.GetUserId(http.HttpContext?.User), audit.Actor, http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "", own);
        var devices = targets.Where(t => t.Problem is null).Select(t => t.Agent.Id).ToList();
        // Ohne den Kontext der Anfrage, sie ist gleich vorbei.
        if (devices.Count > 0)
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(() => SendAsync(batch.Id, use, devices, values, by), CancellationToken.None);
        return batch;
    }

    /// <summary>Selbst eingegebenes Skript auf einem Gerät, mit seinem Text für später.</summary>
    public async Task<(ScriptRunEntity? Run, string? Problem)> RunOneAsync(ScriptLauncher launcher, ScriptUse use, ScriptTarget target, CancellationToken ct)
    {
        if (target.Problem is not null) return (null, target.Problem);
        var batch = await AddAsync(use, true, [target], ct);
        var by = new ScriptStarter(UserAccess.GetUserId(http.HttpContext?.User), audit.Actor, http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "", true);
        var (run, problem) = await launcher.StartAsync(use, target.Agent, null, ScriptRunEntity.ByHand, ct, batch: batch.Id, by: by);
        // Ohne Lauf gibt es auch nichts anzusehen.
        if (run is null) await db.ScriptBatches.Where(b => b.Id == batch.Id && !b.Devices.Any(d => d.RunId != null)).ExecuteDeleteAsync(CancellationToken.None);
        return (run, problem);
    }

    private async Task<ScriptBatchEntity> AddAsync(ScriptUse use, bool own, IEnumerable<ScriptTarget> targets, CancellationToken ct)
    {
        var actor = audit.Actor;
        var batch = new ScriptBatchEntity
        {
            Id = Guid.CreateVersion7(), Name = use.Name, ScriptId = use.Script, Number = use.Number, DefinitionJson = own ? use.Definition.ToJson() : null, Actor = actor.Length > 64 ? actor[..64] : actor, CreatedUtc = time.GetUtcNow(),
            Devices = [.. targets.Select(t => new ScriptBatchDeviceEntity { AgentId = t.Agent.Id, Problem = t.Problem })],
        };
        db.ScriptBatches.Add(batch);
        await db.SaveChangesAsync(ct);
        return batch;
    }

    private async Task SendAsync(Guid batch, ScriptUse use, List<Guid> devices, IReadOnlyDictionary<string, ScriptValue>? values, ScriptStarter by)
    {
        try
        {
            await Parallel.ForEachAsync(devices, new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = life.ApplicationStopping }, async (id, ct) =>
            {
                await using var scope = scopes.CreateAsyncScope();
                var inner = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
                string? problem;
                try
                {
                    problem = await inner.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.RemovalRequestedUtc == null, ct) is { } agent
                        ? (await scope.ServiceProvider.GetRequiredService<ScriptLauncher>().StartAsync(use, agent, values, ScriptRunEntity.ByHand, ct, by.Name, batch: batch, by: by)).Problem : "Dieses Gerät gibt es nicht mehr.";
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Skript „{Script}“ auf {AgentId} nicht gestartet", use.Name, id);
                    problem = "Das Skript ließ sich nicht starten. Näheres steht im Protokoll des Servers.";
                    inner.ChangeTracker.Clear();
                }
                // Ging es erst am Gerät schief, steht der Grund schon beim Lauf.
                if (problem is { Length: > 0 }) await inner.ScriptBatchDevices.Where(d => d.BatchId == batch && d.AgentId == id && d.RunId == null).ExecuteUpdateAsync(s => s.SetProperty(d => d.Problem, problem.Length > 1000 ? problem[..1000] : problem), CancellationToken.None);
            });
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Starts auf mehreren Geräten, von denen der Benutzer mindestens eines sehen darf, die neuesten zuerst.</summary>
    public async Task<IQueryable<ScriptBatchEntity>> VisibleAsync(CancellationToken ct)
    {
        var devices = UserAccess.FilterDevices(db.Agents.AsNoTracking(), await userAccess.GetAsync(ct), Permissions.LibraryView).Select(a => a.Id);
        return db.ScriptBatches.AsNoTracking().Where(b => b.Devices.Any(d => devices.Contains(d.AgentId)));
    }

    /// <summary>Stand an einem Gerät. „skipped“ = lief hier nicht, „waiting“ = ist gleich dran.</summary>
    /// <param name="run">null = noch keiner, oder er wurde gelöscht.</param>
    public static string StateOf(ScriptBatchEntity batch, ScriptBatchDeviceEntity device, ScriptRunEntity? run, DateTimeOffset now)
        => run is not null ? ScriptLauncher.Lost(run, now) ? "lost" : run.State : device.Problem is not null ? "skipped" : device.RunId is not null ? "unknown" : now > batch.CreatedUtc + Patience ? "skipped" : "waiting";
}
