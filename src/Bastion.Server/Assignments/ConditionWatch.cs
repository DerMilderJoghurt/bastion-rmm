using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>
/// Kümmert sich um Bedingungen, die mehr brauchen als das Inventar (ab 0.111.0): Ergebnisse mit Wartezeit bestätigen, Geräte nach Dateien und der Registrierung fragen und Skripte für Bedingungen starten.
/// </summary>
public sealed class ConditionWatch(IServiceScopeFactory scopes, AgentConnectionTracker tracker, AgentActionService actions, ScriptIndex scripts, TimeProvider time, ILogger<ConditionWatch> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1), PathsEvery = TimeSpan.FromMinutes(30), Retry = TimeSpan.FromMinutes(30);
    private const int MaxScripts = 40, MaxAsked = 100, Longest = 500;
    /// <summary>So oft darf ein Ergebnis am Tag wechseln, bevor es stehen bleibt.</summary>
    public const int MaxFlips = 6;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(40), time, ct);
            while (true)
            {
                var started = time.GetTimestamp();
                try { await PassAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Bedingungen nicht geprüft"); }
                // Bei sehr vielen Geräten seltener, damit die Prüfung nie mehr als einen kleinen Teil der Zeit braucht.
                await Task.Delay(Every + time.GetElapsedTime(started) * 10, time, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <param name="Customers">null = alle Kunden.</param>
    private sealed record Asked(FilterNode Node, string By, IReadOnlySet<Guid>? Customers);

    public async Task PassAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        List<Asked> asked = [];
        foreach (var r in await db.AssignmentRules.AsNoTracking().Where(r => r.Active).ToListAsync(ct))
            asked.AddRange(AssignmentBranches.Of(r).Nodes.Where(n => MoreConditions.Has(n.Field)).Select(n => new Asked(n, $"Zuweisung: {r.Name}", r.AllCustomers ? null : r.CustomerIds.ToHashSet())));
        foreach (var p in await db.CheckPackages.AsNoTracking().Where(p => p.Enabled && p.BranchesJson != null).ToListAsync(ct))
            asked.AddRange(p.Branches.Nodes.Where(n => MoreConditions.Has(n.Field)).Select(n => new Asked(n, $"Check-Paket: {p.Name}", null)));
        foreach (var w in await db.Workflows.AsNoTracking().Where(w => w.Enabled || w.Kind == WorkflowEntity.Block).ToListAsync(ct))
            asked.AddRange(WorkflowRules.Conditions(WorkflowDefinition.Parse(w.DefinitionJson)).Where(n => MoreConditions.Has(n.Field)).Select(n => new Asked(n, $"Workflow: {w.Name}", null)));
        await HoldAsync(db, asked, ct);
        await ForgetAsync(db, asked, ct);
        await AskAsync(db, asked, ct);
        await RunAsync(scope.ServiceProvider, db, asked, ct);
    }

    // ---- Wartezeit ----

    /// <summary>Verrechnet ein neues Ergebnis mit dem, das gerade zählt.</summary>
    /// <returns>true, wenn der Wert ab jetzt für einen Tag stehen bleibt.</returns>
    internal static bool Next(ConditionHoldEntity hold, bool? now, int wait, DateTimeOffset at)
    {
        if (hold.FrozenUtc > at) return false;
        hold.FrozenUtc = null;
        if (now == hold.Value) { hold.PendingUtc = null; return false; }
        if (hold.PendingUtc is null || hold.Pending != now) (hold.PendingUtc, hold.Pending) = (at, now);
        if (at - hold.PendingUtc < TimeSpan.FromMinutes(wait)) return false;
        (hold.Value, hold.PendingUtc) = (now, null);
        if (hold.CountedUtc < at.AddDays(-1)) (hold.CountedUtc, hold.Flips) = (at, 0);
        if (++hold.Flips < MaxFlips) return false;
        (hold.FrozenUtc, hold.Flips) = (at.AddDays(1), 0);
        return true;
    }

    private async Task HoldAsync(BastionDbContext db, List<Asked> asked, CancellationToken ct)
    {
        var nodes = asked.Where(a => a.Node.Wait is not null && MoreConditions.Settles(a.Node.Field)).DistinctBy(a => MoreConditions.HoldOf(a.Node)).ToDictionary(a => MoreConditions.HoldOf(a.Node));
        if (nodes.Count == 0) { if (await db.ConditionHolds.AnyAsync(ct)) await db.ConditionHolds.ExecuteDeleteAsync(ct); return; }
        // Dieselbe Bedingung kann an mehreren Stellen mit verschiedener Wartezeit stehen, es gilt die längste.
        var waits = asked.Where(a => a.Node.Wait is not null).GroupBy(a => MoreConditions.HoldOf(a.Node)).ToDictionary(g => g.Key, g => g.Max(a => a.Node.Wait!.Value));
        var devices = await AssignmentLoader.DevicesAsync(db, db.Agents, nodes.Values.Select(n => n.Node.Field!).ToHashSet(), ct);
        var known = (await db.ConditionHolds.ToListAsync(ct)).ToDictionary(h => (h.AgentId, h.Key));
        var now = time.GetUtcNow();
        Dictionary<string, int> frozen = [];
        foreach (var d in devices)
            foreach (var (key, a) in nodes)
            {
                var value = d.AskNow(a.Node, AssignmentFilter.Find(a.Node.Field)!);
                if (!known.TryGetValue((d.Id, key), out var hold)) { db.ConditionHolds.Add(new() { AgentId = d.Id, Key = key, Value = value, CountedUtc = now }); continue; }
                if (Next(hold, value, waits[key], now)) frozen[key] = frozen.GetValueOrDefault(key) + 1;
            }
        db.ConditionHolds.RemoveRange(known.Values.Where(h => !nodes.ContainsKey(h.Key)));
        // Ein Gerät, das in diesem Augenblick gelöscht wurde, darf den Rest nicht aufhalten: Beim nächsten Mal fehlt es.
        await db.SaveChangesAsync(ct);
        if (frozen.Count == 0) return;
        var words = await AssignmentWords.LoadAsync(db, ct);
        await using var scope = scopes.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        foreach (var (key, count) in frozen)
            await audit.WriteAsAsync(null, "Bastion", "condition.frozen", null, $"{nodes[key].By}: „{words.Describe(nodes[key].Node)}“ hat bei {count} Geräten heute zu oft gewechselt und bleibt dort einen Tag lang, wie es ist. Meist ändert die Zuweisung selbst, wonach sie fragt.", ct);
    }

    /// <summary>Was keine Bedingung mehr braucht, hebt Bastion nicht auf.</summary>
    private static async Task ForgetAsync(BastionDbContext db, List<Asked> asked, CancellationToken ct)
    {
        var keys = asked.Where(a => a.Node.Field is MoreConditions.File or MoreConditions.Registry or MoreConditions.Script).Select(a => MoreConditions.KeyOf(a.Node)).Distinct().ToList();
        await db.ConditionValues.Where(v => !keys.Contains(v.Key)).ExecuteDeleteAsync(ct);
    }

    // ---- Dateien und Registrierung ----

    private async Task AskAsync(BastionDbContext db, List<Asked> asked, CancellationToken ct)
    {
        var paths = asked.Where(a => a.Node.Field is MoreConditions.File or MoreConditions.Registry && !string.IsNullOrWhiteSpace(a.Node.Value)).GroupBy(a => MoreConditions.KeyOf(a.Node)).ToDictionary(g => g.Key, g => g.Any(a => a.Customers is null) ? null : g.SelectMany(a => a.Customers!).ToHashSet());
        if (paths.Count == 0) return;
        var now = time.GetUtcNow();
        var known = (await db.ConditionValues.AsNoTracking().Where(v => !v.Key.StartsWith("script|")).Select(v => new { v.AgentId, v.Key, v.AtUtc }).ToListAsync(ct)).ToDictionary(v => (v.AgentId, v.Key), v => v.AtUtc);
        var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.OsPlatform, a.AgentVersion, a.SmallJson, Customer = a.Site == null ? (Guid?)null : a.Site.CustomerId }).ToListAsync(ct);
        List<(Guid Agent, string[] Items)> open = [];
        foreach (var d in devices)
        {
            var mine = paths.Where(p => (p.Value is null || d.Customer is { } c && p.Value.Contains(c)) && !(known.TryGetValue((d.Id, p.Key), out var at) && now - at < PathsEvery)).Select(p => p.Key).ToList();
            if (mine.Count == 0) continue;
            // Laufwerke und Registrierung gibt es nur unter Windows, Pfade ab „/“ nur bei den anderen. Dafür muss niemand das Gerät fragen.
            var foreign = mine.Where(k => (d.OsPlatform == "windows") == k.StartsWith("file|/", StringComparison.Ordinal)).ToList();
            if (foreign.Count > 0) await StoreAsync(db, d.Id, foreign.ToDictionary(k => k, _ => new PathFactDto(false)), now, ct);
            mine = [.. mine.Except(foreign).Take(PathFactDto.Max)];
            if (mine.Count > 0 && open.Count < MaxAsked && tracker.IsConnected(d.Id) && SmallAgents.Can(d.SmallJson, AgentActions.ConditionPaths) && AgentFeatures.Supports(d.AgentVersion, AgentFeatures.ConditionPathsMinVersion)) open.Add((d.Id, [.. mine]));
        }
        foreach (var part in open.Chunk(20))
            foreach (var (agent, items, answer) in await Task.WhenAll(part.Select(async p => (p.Agent, p.Items, await actions.RunAsync(p.Agent, AgentActions.ConditionPaths, new Dictionary<string, string> { ["items"] = JsonSerializer.Serialize(p.Items) }, "Bastion", ct)))))
            {
                Dictionary<string, PathFactDto>? facts = null;
                try { if (answer is { Ok: true, Output: { } json }) facts = JsonSerializer.Deserialize<Dictionary<string, PathFactDto>>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
                await StoreAsync(db, agent, items.ToDictionary(i => i, i => facts?.GetValueOrDefault(i) ?? new PathFactDto(null, Problem: answer.Ok ? "Das Gerät hat dazu nichts gemeldet." : answer.Message)), now, ct);
            }
    }

    private static async Task StoreAsync(BastionDbContext db, Guid agent, Dictionary<string, PathFactDto> facts, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var (key, fact) in facts) await PutAsync(db, agent, key, fact.Yes, fact.Value, fact.Problem, now, ct);
    }

    private static async Task PutAsync(BastionDbContext db, Guid agent, string key, bool? yes, string? value, string? problem, DateTimeOffset now, CancellationToken ct)
    {
        static string? Cut(string? text, int most)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var clean = CleanText.Of(text)!;
            return clean.Length > most ? clean[..most] : clean;
        }
        var (text, why) = (Cut(value, Longest), Cut(problem, Longest));
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO condition_values (agent_id, key, yes, value, problem, at_utc) SELECT {agent}, {key}, {yes}, {text}, {why}, {now} WHERE EXISTS (SELECT 1 FROM agents WHERE id = {agent})
            ON CONFLICT (agent_id, key) DO UPDATE SET yes = excluded.yes, value = excluded.value, problem = excluded.problem, at_utc = excluded.at_utc
            """, ct);
    }

    // ---- Skripte ----

    /// <summary>„In Ordnung“ heißt ja. Bricht das Skript ab, ohne einen Status zu melden, ist das ein Fehler und kein Nein.</summary>
    internal static bool? Result(string? problem, ScriptOutcome outcome) => problem is not null || outcome.State == ScriptOutcome.Bad && outcome.Data is null ? null : outcome.State == ScriptOutcome.Ok;

    private async Task RunAsync(IServiceProvider services, BastionDbContext db, List<Asked> asked, CancellationToken ct)
    {
        var wanted = asked.Where(a => a.Node.Field == MoreConditions.Script).GroupBy(a => MoreConditions.KeyOf(a.Node)).ToList();
        if (wanted.Count == 0) return;
        var now = time.GetUtcNow();
        var launcher = services.GetRequiredService<ScriptLauncher>();
        var agents = await db.Agents.AsNoTracking().Include(a => a.Site).Where(a => a.RemovalRequestedUtc == null && a.LastInventoryUtc != null).ToListAsync(ct);
        var known = (await db.ConditionValues.AsNoTracking().Where(v => v.Key.StartsWith("script|")).Select(v => new { v.AgentId, v.Key, v.AtUtc, v.Problem }).ToListAsync(ct)).ToDictionary(v => (v.AgentId, v.Key));
        var left = MaxScripts;
        foreach (var group in wanted)
        {
            // Nur freigegebene Skripte. Wird eines gesperrt, bleibt das letzte Ergebnis nicht stehen.
            var script = scripts.Find(group.First().Node.Value);
            if (ConditionGuard.Unusable(script) is not null || ScriptUse.Of(script) is not { } use) { await db.ConditionValues.Where(v => v.Key == group.Key).ExecuteDeleteAsync(ct); continue; }
            var hours = group.Min(a => int.TryParse(a.Node.Version, out var h) ? h : MoreConditions.DefaultHours);
            var customers = group.Any(a => a.Customers is null) ? null : group.SelectMany(a => a.Customers!).ToHashSet();
            foreach (var agent in agents.Where(a => tracker.IsConnected(a.Id) && (customers is null || a.Site is { } s && customers.Contains(s.CustomerId))))
            {
                if (left == 0) return;
                if (known.TryGetValue((agent.Id, group.Key), out var last) && now - last.AtUtc < (last.Problem is null ? TimeSpan.FromHours(hours) : TimeSpan.FromHours(hours) < Retry ? TimeSpan.FromHours(hours) : Retry)) continue;
                if (ScriptLauncher.Unable(use.Definition, use.Name, agent) is { } unable) { await PutAsync(db, agent.Id, group.Key, null, null, unable, now, ct); continue; }
                left--;
                // Bis das Ergebnis da ist, gilt das alte weiter.
                await db.ConditionValues.Where(v => v.AgentId == agent.Id && v.Key == group.Key).ExecuteUpdateAsync(s => s.SetProperty(v => v.AtUtc, now), ct);
                var (id, key) = (agent.Id, group.Key);
                var (_, problem) = await launcher.StartAsync(use, agent, null, ScriptRunEntity.ByCondition, ct, group.First().By, done: async (inner, run, outcome) =>
                    await PutAsync(inner.GetRequiredService<BastionDbContext>(), id, key, Result(run.Problem, outcome), outcome.Message, run.Problem, time.GetUtcNow(), CancellationToken.None));
                if (problem is not null) await PutAsync(db, agent.Id, group.Key, null, null, problem, now, ct);
            }
        }
    }
}
