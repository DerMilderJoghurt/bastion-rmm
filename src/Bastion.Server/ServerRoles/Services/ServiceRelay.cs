using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Ein Schritt eines Auftrags, der über mehr als einen Server geht.</summary>
/// <param name="Undo">Läuft nur, wenn der Schritt danach scheitert.</param>
public sealed record ChainStep(Guid AgentId, string Device, ServiceOp Op, IReadOnlyList<string> Ids, IReadOnlyDictionary<string, string> Values, ChainStep? Undo = null);

/// <param name="UserId">Wer es ausgelöst hat, für den Activity Feed.</param>
public sealed record ServiceChain(ServerService Service, ServiceOp Op, AgentEntity Origin, string Details, IReadOnlyList<ChainStep> Steps, Guid? UserId, string UserName, string Ip);

/// <summary>
/// Aufträge über zwei Server, zum Beispiel das geplante Umschalten einer replizierten VM (ab 0.105.0). Sie laufen auf dem Server weiter, auch wenn der Browser zugeht.
/// Startet Bastion dazwischen neu, geht kein Schritt verloren, den ein Gerät schon macht: Der Zwischenstand steht am Gerät und bietet von dort den nächsten Schritt an.
/// </summary>
public sealed class ServiceChains(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<ServiceChains> logger)
{
    private static readonly TimeSpan Answer = TimeSpan.FromSeconds(20);
    private readonly ConcurrentDictionary<Guid, Run> _runs = new();

    private sealed class Run(ServiceChain chain, DateTimeOffset start)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public ServiceChain Chain => chain;
        public DateTimeOffset Start => start;
        public DateTimeOffset? End;
        public bool Ok;
        public string Message = "";
    }

    /// <summary>Läufe eines Geräts, wie sie auch ein Agent unter „Läufe“ meldet.</summary>
    public IEnumerable<Dictionary<string, object?>> Rows(Guid agentId, string service)
        => _runs.Values.Where(r => r.Chain.Service.Key == service && (r.Chain.Origin.Id == agentId || r.Chain.Steps.Any(s => s.AgentId == agentId))).OrderByDescending(r => r.Start).Take(20).Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.Id.ToString("N"), ["title"] = r.Chain.Op.Title.TrimEnd(' ', '…'), ["start"] = r.Start.ToUnixTimeMilliseconds(), ["end"] = r.End?.ToUnixTimeMilliseconds(), ["message"] = r.Message.Length > 0 ? r.Message : null,
            ["run"] = r.End is null ? 1L : 0L, ["state"] = r.End is null ? "Läuft" : r.Ok ? "Fertig" : "Fehlgeschlagen", ["tone"] = r.End is null ? "info" : r.Ok ? "ok" : "bad",
        });

    /// <summary>Beginnt und wartet kurz auf das Ergebnis.</summary>
    public async Task<AgentActionResult> StartAsync(ServiceChain chain)
    {
        var title = chain.Op.Title.TrimEnd(' ', '…');
        var devices = chain.Steps.Select(s => s.AgentId).ToHashSet();
        if (_runs.Values.Any(r => r.End is null && r.Chain.Service.Key == chain.Service.Key && r.Chain.Steps.Any(s => devices.Contains(s.AgentId)))) return new(false, "Hier läuft noch ein anderer langer Auftrag. Bitte warten, bis er fertig ist.");
        foreach (var old in _runs.Values.Where(r => r.End < time.GetUtcNow().AddDays(-1)).ToList()) _runs.TryRemove(old.Id, out _);
        var run = new Run(chain, time.GetUtcNow());
        _runs[run.Id] = run;
        logger.LogInformation("{Service}, {Title}: gestartet für {Device}, {Steps} Schritte", chain.Service.Title, title, chain.Origin.Hostname, chain.Steps.Count);
        var work = Task.Run(() => WorkAsync(run), CancellationToken.None);
        return await Task.WhenAny(work, Task.Delay(Answer)) == work ? new(run.Ok, run.Message) : new(true, $"„{title}“ läuft weiter. Unter „Läufe“ siehst du, wann es fertig ist.");
    }

    private async Task WorkAsync(Run run)
    {
        var chain = run.Chain;
        var said = new List<string>();
        var ok = true;
        try
        {
            ChainStep? before = null;
            foreach (var step in chain.Steps)
            {
                if (chain.Steps.Count > 1) run.Message = $"{step.Device}: {step.Op.Title.TrimEnd(' ', '…')}";
                var result = await StepAsync(chain, step);
                logger.Log(result.Ok ? LogLevel.Information : LogLevel.Warning, "{Service}, {Op} auf {Device}: {Message}", chain.Service.Title, step.Op.Key, step.Device, result.Message);
                said.Add(chain.Steps.Count > 1 || !result.Ok ? $"{step.Device}: {result.Message}" : result.Message);
                if (!result.Ok)
                {
                    ok = false;
                    if (before?.Undo is { } undo)
                    {
                        var back = await StepAsync(chain, undo);
                        logger.LogWarning("{Service}, {Op} auf {Device} zurückgenommen: {Ok} {Message}", chain.Service.Title, before.Op.Key, undo.Device, back.Ok, back.Message);
                        said.Add($"{undo.Device}: {back.Message}");
                    }
                    break;
                }
                before = step;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "{Service}, {Op}: abgebrochen", chain.Service.Title, chain.Op.Key);
            (ok, said) = (false, [.. said, "Bastion konnte den Auftrag nicht zu Ende bringen. Schau an beiden Servern nach, wie weit er kam."]);
        }
        (run.Ok, run.Message) = (ok, string.Join(" ", said.Where(s => s.Length > 0)));
        try { await FinishAsync(run); } catch (Exception ex) when (ex is not OutOfMemoryException) { logger.LogWarning(ex, "{Service}: Stand nach dem Auftrag nicht gelesen", chain.Service.Title); }
        run.End = time.GetUtcNow();
    }

    /// <summary>Ein Schritt samt Warten, wenn das Gerät länger braucht.</summary>
    private async Task<AgentActionResult> StepAsync(ServiceChain chain, ChainStep step)
    {
        var args = ServiceOrders.Args(chain.Service, step.Op, step.Ids, step.Values);
        var first = await SendAsync(step.AgentId, AgentActions.RoleAction, args, chain.UserName);
        var reply = ServiceStore.Reply(chain.Service, step.Op, first.Output);
        await using (var scope = scopes.CreateAsyncScope()) await ServiceOrders.StoreAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), step.AgentId, chain.Service, reply, time.GetUtcNow(), CancellationToken.None);
        if (!first.Ok || reply?.Facts?.GetValueOrDefault("run") is not string { Length: > 0 } id) return first;
        var (until, lost) = (time.GetUtcNow().AddSeconds(step.Op.Seconds + 60), 0);
        while (time.GetUtcNow() < until)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), time, lifetime.ApplicationStopping);
            var asked = await SendAsync(step.AgentId, AgentActions.RoleList, new Dictionary<string, string> { ["service"] = chain.Service.Key, ["run"] = id }, chain.UserName);
            // Eine kurze Unterbrechung der Verbindung ist noch kein Fehler, der Auftrag läuft am Gerät weiter.
            if (!asked.Ok) { if (asked.Message is not (AgentActionService.Offline or AgentActionService.Lost) || ++lost > 120) return asked; continue; }
            lost = 0;
            using var doc = JsonDocument.Parse(asked.Output ?? "{}");
            if (doc.RootElement.TryGetProperty("run", out var busy) && busy.GetInt32() == 1) continue;
            return new(doc.RootElement.TryGetProperty("tone", out var tone) && tone.GetString() == "ok", doc.RootElement.TryGetProperty("message", out var said) ? said.GetString() ?? "" : "");
        }
        return new(false, "Das hat zu lange gedauert. Am Gerät kann es trotzdem noch weiterlaufen.");
    }

    private async Task<AgentActionResult> SendAsync(Guid agentId, string kind, IReadOnlyDictionary<string, string> args, string user)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AgentActionService>().RunAsync(agentId, kind, args, user, CancellationToken.None);
    }

    /// <summary>Activity Feed und der neue Stand aller beteiligten Geräte.</summary>
    private async Task FinishAsync(Run run)
    {
        var chain = run.Chain;
        await using var scope = scopes.CreateAsyncScope();
        var (db, audit) = (scope.ServiceProvider.GetRequiredService<BastionDbContext>(), scope.ServiceProvider.GetRequiredService<AuditLog>());
        var ids = chain.Steps.Select(s => s.AgentId).Append(chain.Origin.Id).Distinct().ToList();
        foreach (var agent in await db.Agents.AsNoTracking().Include(a => a.Site!.Customer).Where(a => ids.Contains(a.Id)).ToListAsync())
        {
            await audit.WriteAsAsync(chain.UserId, chain.UserName, ServiceOrders.Audit(chain.Service, chain.Op), agent, agent.Id == chain.Origin.Id ? chain.Details : $"{chain.Details}, ausgelöst an {chain.Origin.Hostname}", error: run.Ok ? null : run.Message, ip: chain.Ip);
            var fresh = await SendAsync(agent.Id, AgentActions.RoleList, new Dictionary<string, string> { ["service"] = chain.Service.Key }, chain.UserName);
            if (fresh.Ok && SnapshotStore.Normalize(chain.Service.Kind, fresh.Output) is { } json) await SnapshotStore.SaveAsync(db, agent.Id, chain.Service.Kind, json, time.GetUtcNow(), CancellationToken.None);
        }
    }
}

/// <summary>Findet zu einer Zeile das andere Gerät und verteilt Aufträge, die dort oder an beiden laufen, siehe <see cref="ServiceOp.Side"/>.</summary>
public sealed class ServiceRelay(BastionDbContext db, KnownDevices known, AgentConnectionTracker tracker, AgentActionService actions, ServiceChains chains)
{
    /// <summary>Das andere Gerät. Mit <paramref name="Id"/> = leer kennt Bastion es nicht.</summary>
    public sealed record Peer(string Name, Guid Id, bool Online)
    {
        public string? Problem => Id == Guid.Empty ? $"Dafür muss auch auf {Name} der Agent von Bastion laufen. Dort fehlt er." : Online ? null : $"{Name} ist offline. Dafür müssen beide Server online sein.";
    }

    public static Dictionary<string, object?>? RowOf(ServiceOp op, IReadOnlyList<string> ids, ServiceStateDto? state) => ids.Count == 1 ? state?.Tables.GetValueOrDefault(op.Table)?.FirstOrDefault(r => r.GetValueOrDefault("id") as string == ids[0]) : null;

    /// <summary>Muss der Auftrag über das andere Gerät?</summary>
    public static bool Needs(ServiceOp op, Dictionary<string, object?>? row) => op.Side.Length > 0 && row is not null && op.Side != InsightBuilder.Text(row, "side");

    public async Task<Peer> FindAsync(AgentEntity agent, string partner, CancellationToken ct)
    {
        var name = partner.Split('.')[0].ToUpperInvariant();
        if ((await known.ForAsync(db, agent.Site?.CustomerId, ct)).ByName(partner, agent.SiteId) is not { Id: { } id } || id == agent.Id || !await db.Agents.AnyAsync(a => a.Id == id, ct)) return new(name, Guid.Empty, false);
        return new(name, id, tracker.IsConnected(id));
    }

    /// <summary>Kennung derselben VM auf dem anderen Server. Hyper-V übernimmt sie beim Replizieren, der Name hilft, falls nicht.</summary>
    private async Task<string> IdThereAsync(ServerService service, ServiceOp op, Peer peer, string id, string title, CancellationToken ct)
    {
        var rows = ServiceStore.Read(await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == peer.Id && s.Kind == service.Kind).Select(s => s.DataJson).FirstOrDefaultAsync(ct))?.Tables.GetValueOrDefault(op.Table) ?? [];
        return rows.Any(r => r.GetValueOrDefault("id") as string == id) ? id : rows.Where(r => string.Equals(InsightBuilder.Text(r, "title"), title, StringComparison.OrdinalIgnoreCase)).Select(r => r.GetValueOrDefault("id") as string).FirstOrDefault(i => i is not null) ?? id;
    }

    /// <summary>Fragt beide Server und legt die Antworten untereinander.</summary>
    public async Task<(AgentActionResult Result, ServiceReplyDto? Reply)> AskBothAsync(AgentEntity agent, Peer peer, ServerService service, ServiceOp op, string id, string title, IReadOnlyDictionary<string, string> values, string user, CancellationToken ct)
    {
        var here = actions.RunAsync(agent.Id, AgentActions.RoleAction, ServiceOrders.Args(service, op, [id], values), user, ct);
        var there = peer.Problem is null ? actions.RunAsync(peer.Id, AgentActions.RoleAction, ServiceOrders.Args(service, op, [await IdThereAsync(service, op, peer, id, title, ct)], values), user, ct) : null;
        var own = await here;
        if (!own.Ok) return (own, null);
        var rows = new List<Dictionary<string, object?>>(ServiceStore.Reply(service, op, own.Output)?.Rows ?? []);
        if (there is null) rows.Add(new() { ["title"] = $"Server {peer.Name}", ["value"] = peer.Id == Guid.Empty ? "Nicht in Bastion" : "Offline", ["state"] = "Geht so nicht", ["tone"] = "bad" });
        else if (await there is { Ok: true } far) rows.AddRange(ServiceStore.Reply(service, op, far.Output)?.Rows ?? []);
        else rows.Add(new() { ["title"] = $"Server {peer.Name}", ["value"] = (await there).Message, ["state"] = "Nicht geprüft", ["tone"] = "warn" });
        return (new(true, ""), new(Rows: rows));
    }

    /// <summary>Im Notfall umschalten, während die echte VM noch läuft, ergäbe sie zweimal. Antwortet der andere Server nicht, ist das der Notfall.</summary>
    /// <returns>Warum es nicht geht, null = in Ordnung.</returns>
    public async Task<string?> StillRunningAsync(Peer peer, ServerService service, string id, string title, string user, CancellationToken ct)
    {
        if (peer.Problem is not null || service.Op("replica.check") is not { } check) return null;
        var asked = await actions.RunAsync(peer.Id, AgentActions.RoleAction, ServiceOrders.Args(service, check, [await IdThereAsync(service, check, peer, id, title, ct)], new Dictionary<string, string>()), user, ct);
        return asked.Ok && ServiceStore.Reply(service, check, asked.Output)?.Rows?.Any(r => InsightBuilder.Text(r, "key") == "running") == true ? $"„{title}“ läuft noch auf {peer.Name}. Nimm „Geplant umschalten“, dann geht nichts verloren." : null;
    }

    /// <summary>Führt den Auftrag am anderen Gerät oder Schritt für Schritt an beiden aus.</summary>
    public async Task<AgentActionResult> RunAsync(AgentEntity agent, Peer peer, ServerService service, ServiceOp op, Dictionary<string, object?> row, IReadOnlyDictionary<string, string> values, string details, Guid? userId, string user, string ip, CancellationToken ct)
    {
        if (peer.Problem is { } problem) return new(false, problem);
        var (id, title) = (InsightBuilder.Text(row, "id"), InsightBuilder.Text(row, "title"));
        var far = await IdThereAsync(service, op, peer, id, title, ct);
        IReadOnlyList<ChainStep> steps;
        if (op.Key == "failover.planned")
        {
            var mine = InsightBuilder.Text(row, "side") == "primary";
            ChainStep At(bool primary, string key, ChainStep? undo = null) => primary == mine ? new(agent.Id, agent.Hostname, service.Op(key)!, [id], values, undo) : new(peer.Id, peer.Name, service.Op(key)!, [far], values, undo);
            steps = [At(true, "failover.prepare", At(true, "failover.cancel")), At(false, "failover.finish") with { Values = new Dictionary<string, string> { ["reverse"] = "1" } }];
        }
        else steps = [new(peer.Id, peer.Name, op, [far], values)];
        return await chains.StartAsync(new(service, op, agent, details, steps, userId, user, ip));
    }

    /// <summary>Wie viele Dateien auf die Replikation warten, je Partner und Richtung. Dafür braucht DFS den Stand des Empfängers und dann die Zählung beim Sender.</summary>
    public async Task<(AgentActionResult Result, ServiceReplyDto? Reply, long Total)> BacklogAsync(AgentEntity agent, ServerService service, Dictionary<string, object?> row, Func<Guid, Task<bool>> may, string user, CancellationToken ct)
    {
        var (id, rows, total) = (InsightBuilder.Text(row, "id"), new List<Dictionary<string, object?>>(), 0L);
        foreach (var partner in InsightBuilder.Text(row, "partners").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(20))
        {
            var peer = await FindAsync(agent, partner, ct);
            if (peer.Problem is not null || !await may(peer.Id)) { rows.Add(new() { ["title"] = $"{peer.Name} und {agent.Hostname}", ["state"] = peer.Id == Guid.Empty ? "Nicht in Bastion" : peer.Online ? "Kein Recht" : "Offline", ["tone"] = "warn" }); continue; }
            foreach (var (from, fromName, to, toName) in new[] { (agent.Id, agent.Hostname, peer.Id, peer.Name), (peer.Id, peer.Name, agent.Id, agent.Hostname) })
            {
                var (count, why) = await CountAsync(service, id, from, to, user, ct);
                if (count is > 0 and var n) total += n;
                rows.Add(new() { ["title"] = $"{fromName} nach {toName}", ["count"] = count, ["state"] = count is null ? why : count == 0 ? "Alles übertragen" : count < 100 ? "Fast fertig" : "Hängt zurück", ["tone"] = count is null ? "bad" : count < 100 ? "ok" : "warn" });
            }
        }
        return (new(true, rows.Count == 0 ? "Für diesen Ordner nennt der Server keinen Partner." : ""), new(Rows: rows), total);
    }

    private async Task<(long? Count, string Why)> CountAsync(ServerService service, string id, Guid from, Guid to, string user, CancellationToken ct)
    {
        var (vector, backlog) = (service.Op("dfsr.vector")!, service.Op("dfsr.backlog")!);
        var first = await actions.RunAsync(to, AgentActions.RoleAction, ServiceOrders.Args(service, vector, [id], new Dictionary<string, string>()), user, ct);
        if (!first.Ok || ServiceStore.Reply(service, vector, first.Output)?.Facts?.GetValueOrDefault("vector") is not string { Length: > 0 } seen) return (null, first.Ok ? "Keine Antwort" : first.Message);
        var second = await actions.RunAsync(from, AgentActions.RoleAction, ServiceOrders.Args(service, backlog, [id], new Dictionary<string, string> { ["vector"] = seen }), user, ct);
        return !second.Ok ? (null, second.Message) : ServiceStore.Reply(service, backlog, second.Output)?.Facts?.GetValueOrDefault("backlog") is long n ? (n, "") : (null, "Keine Antwort");
    }
}
