using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Blocks;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Baselines;

/// <summary>Eine Vorgabe, die an einem Gerät ankommt.</summary>
/// <param name="By">Diese Vorgabe geht ihr vor, null = sie gilt.</param>
public sealed record BaselineHit(BaselineEntity Baseline, AssignmentTarget Target, BaselineEntity? By);

/// <summary>Alle Vorgaben und wo sie gelten.</summary>
public sealed class BaselineBook
{
    public IReadOnlyDictionary<Guid, BaselineEntity> All { get; init; } = new Dictionary<Guid, BaselineEntity>();
    /// <summary>Je Gerät, die stärkste zuerst. Ausgeschaltete fehlen.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<BaselineHit>> Hits { get; init; } = new Dictionary<Guid, IReadOnlyList<BaselineHit>>();

    public IEnumerable<Guid> Devices(Guid baseline) => Hits.Where(h => h.Value.Any(x => x.Baseline.Id == baseline)).Select(h => h.Key);

    public static async Task<BaselineBook> LoadAsync(BastionDbContext db, CancellationToken ct)
    {
        var all = await db.Baselines.AsNoTracking().ToDictionaryAsync(b => b.Id, ct);
        var active = all.Values.Where(b => b.Level != BaselineEntity.Off && b.Rules.Count > 0 && BlockCatalog.Find(b.Block) is not null).ToList();
        if (active.Count == 0) return new() { All = all };
        var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), ct);
        var platforms = await db.Agents.AsNoTracking().Select(a => new { a.Id, a.OsPlatform }).ToDictionaryAsync(a => a.Id, a => a.OsPlatform, ct);
        var rules = active.SelectMany(b => b.Rules.Select(r => (Rule: r, Baseline: b))).GroupBy(x => x.Rule).Select(g => (g.Key, g.Select(x => x.Baseline).OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList())).ToList();
        return new() { All = all, Hits = AssignmentPick.Hits(facts, entities, rules, _ => 0, evaluator).ToDictionary(h => h.Key, h => Rank(h.Value.SelectMany(x => x.Rule.Select(b => (b, x.Target))), platforms.GetValueOrDefault(h.Key))) };
    }

    /// <summary>Wer gilt: Was sich ergänzt, gilt nebeneinander. Sonst nur die stärkste je Art.</summary>
    internal static IReadOnlyList<BaselineHit> Rank(IEnumerable<(BaselineEntity Baseline, AssignmentTarget Target)> strongestFirst, string? platform)
    {
        List<BaselineHit> hits = [];
        foreach (var (b, target) in strongestFirst)
        {
            if (hits.Exists(h => h.Baseline.Id == b.Id) || BlockCatalog.Find(b.Block) is not { } block || !block.Platforms.Contains(platform ?? "")) continue;
            hits.Add(new(b, target, block.Adds ? null : hits.Find(h => h.Baseline.Block == b.Block && h.By is null)?.Baseline));
        }
        return hits;
    }
}

/// <summary>
/// Sorgt dafür, dass Vorgaben auf den Geräten gelten (ab 0.113.0): sieht regelmäßig nach, stellt Abweichungen auf Wunsch richtig und macht alles rückgängig, sobald eine Vorgabe wegfällt.
/// Je Gerät läuft immer nur eine auf einmal. Den alten Wert merkt sich das Gerät selbst, siehe Blocks/Scripts.
/// </summary>
public sealed class BaselineService(IServiceScopeFactory scopes, AgentConnectionTracker tracker, TimeProvider time, ILogger<BaselineService> logger) : BackgroundService
{
    /// <summary>So oft sieht Bastion auf jedem Gerät nach.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(4), Retry = TimeSpan.FromHours(1);
    /// <summary>Höchstens so viele Geräte beginnen je Minute.</summary>
    private const int Most = 40;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _busy = new();
    private readonly SemaphoreSlim _turn = new(1, 1), _wake = new(0, 1);
    private readonly ConcurrentDictionary<(Guid Agent, Guid Baseline), bool> _now = new();
    private int _round;

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    /// <summary>Sofort nachsehen, ohne auf die nächste Runde zu warten.</summary>
    public void Check(IEnumerable<(Guid Agent, Guid Baseline)> what) { foreach (var x in what) _now[x] = true; Wake(); }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgaben: Runde nicht beendet"); }
            try { await _wake.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var now = time.GetUtcNow();
            if (_round++ % 720 == 0) await BlockFiles.CleanAsync(db, now, ct);
            var states = await db.BaselineStates.ToListAsync(ct);
            if (states.Count == 0 && !await db.Baselines.AnyAsync(b => b.Level != BaselineEntity.Off, ct)) return;
            var book = await BaselineBook.LoadAsync(db, ct);
            var agents = (await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
            var wanted = book.Hits.SelectMany(h => h.Value.Where(x => x.By is null).Select(x => (Agent: h.Key, x.Baseline))).ToDictionary(x => (x.Agent, x.Baseline.Id), x => x.Baseline);
            var known = states.Select(s => (s.AgentId, s.BaselineId)).ToHashSet();
            // Was nirgends etwas geändert hat, braucht auch nichts zurückzustellen.
            foreach (var s in states.Where(s => !agents.Contains(s.AgentId) || !s.Applied && !wanted.ContainsKey((s.AgentId, s.BaselineId))).ToList()) { db.BaselineStates.Remove(s); states.Remove(s); }
            foreach (var (key, b) in wanted)
                if (agents.Contains(key.Agent) && !known.Contains(key))
                {
                    var s = new BaselineStateEntity { AgentId = key.Agent, BaselineId = b.Id, Block = b.Block };
                    db.BaselineStates.Add(s); states.Add(s);
                }
            await db.SaveChangesAsync(ct);
            List<(BaselineStateEntity State, BaselineEntity? Baseline)> due = [];
            foreach (var device in states.GroupBy(s => s.AgentId))
            {
                if (!tracker.IsConnected(device.Key) || _busy.TryGetValue(device.Key, out var until) && until > now) continue;
                // Zurückstellen kommt zuerst: Sonst hielte die nächste Vorgabe den Wert der alten für den ursprünglichen.
                var pick = device.Where(s => !wanted.ContainsKey((s.AgentId, s.BaselineId)) && (s.State != BaselineStateEntity.Failed || s.TriedUtc is null || now > s.TriedUtc + Retry)).Select(s => (s, (BaselineEntity?)null)).FirstOrDefault();
                if (pick.s is null) pick = device.Where(s => wanted.ContainsKey((s.AgentId, s.BaselineId))).Select(s => (s, (BaselineEntity?)wanted[(s.AgentId, s.BaselineId)]))
                    .Where(x => Due(x.s, x.Item2!, now) || _now.ContainsKey((x.s.AgentId, x.s.BaselineId))).OrderBy(x => x.s.TriedUtc ?? DateTimeOffset.MinValue).FirstOrDefault();
                if (pick.s is not null) due.Add(pick);
            }
            foreach (var (state, baseline) in due.OrderBy(d => d.State.TriedUtc ?? DateTimeOffset.MinValue).Take(Most)) await StartAsync(scope.ServiceProvider, db, state, baseline, now, ct);
        }
        finally { _turn.Release(); }
    }

    internal static bool Due(BaselineStateEntity s, BaselineEntity b, DateTimeOffset now)
        => s.State == BaselineStateEntity.Failed && s.Revision == b.Revision && s.Level == b.Level ? s.TriedUtc is null || now >= s.TriedUtc + Retry : s.CheckedUtc is null || s.Revision != b.Revision || s.Level != b.Level || now >= s.CheckedUtc + Every;

    /// <param name="baseline">null = zurückstellen.</param>
    private async Task StartAsync(IServiceProvider services, BastionDbContext db, BaselineStateEntity state, BaselineEntity? baseline, DateTimeOffset now, CancellationToken ct)
    {
        if (BlockCatalog.Find(state.Block) is not { } block || await db.Agents.Include(a => a.Site!.Customer).AsNoTracking().FirstOrDefaultAsync(a => a.Id == state.AgentId, ct) is not { } agent) return;
        var mode = baseline is null ? BlockModes.Revert : baseline.Level == BaselineEntity.Enforce ? BlockModes.Apply : BlockModes.Check;
        var use = ScriptUse.Of(block.Script)! with { System = new Dictionary<string, string> { ["modus"] = mode, ["baustein"] = $"{block.Key}-{state.BaselineId:N}", ["aufraeumen"] = "true" } };
        _now.TryRemove((state.AgentId, state.BaselineId), out _);
        _busy[state.AgentId] = now.AddSeconds(block.Seconds).AddMinutes(10);
        state.TriedUtc = now;
        // Ab jetzt kann sich etwas geändert haben, auch wenn das Ergebnis nie ankommt.
        if (mode == BlockModes.Apply) state.Applied = true;
        await db.SaveChangesAsync(ct);
        var (id, revision, level) = (state.BaselineId, baseline?.Revision ?? 0, baseline?.Level ?? "");
        string? problem;
        try
        {
            (_, problem) = await services.GetRequiredService<ScriptLauncher>().StartAsync(use, agent, baseline is null ? null : Values(baseline), ScriptRunEntity.ByBaseline, ct, "Vorgabe" + (baseline is null ? "" : $" „{baseline.Name}“"),
                done: (inner, run, outcome) => DoneAsync(inner, run, outcome, id, mode, revision, level));
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgabe auf {AgentId} nicht gestartet", state.AgentId); problem = "In Bastion ist ein Fehler aufgetreten. Einzelheiten stehen im Log des Servers."; }
        if (problem is null) return;
        _busy.TryRemove(state.AgentId, out _);
        // Das Gerät ging gerade offline: Beim nächsten Mal gleich noch einmal.
        if (!tracker.IsConnected(state.AgentId)) return;
        await db.BaselineStates.Where(s => s.AgentId == state.AgentId && s.BaselineId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.State, BaselineStateEntity.Failed).SetProperty(x => x.Message, problem).SetProperty(x => x.RowsJson, (string?)null)
            .SetProperty(x => x.Revision, revision).SetProperty(x => x.Level, level).SetProperty(x => x.SinceUtc, x => x.State == BaselineStateEntity.Failed ? x.SinceUtc : now), ct);
    }

    public static Dictionary<string, ScriptValue> Values(BaselineEntity b)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, ScriptValue>>(b.ValuesJson, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    private async Task DoneAsync(IServiceProvider services, ScriptRunEntity run, ScriptOutcome outcome, Guid baseline, string mode, int revision, string level)
    {
        var (db, now) = (services.GetRequiredService<BastionDbContext>(), time.GetUtcNow());
        _busy.TryRemove(run.AgentId, out _);
        if (await db.BaselineStates.FirstOrDefaultAsync(s => s.AgentId == run.AgentId && s.BaselineId == baseline) is not { } state) return;
        var rows = Rows(outcome.Data);
        var good = outcome.State != ScriptOutcome.Bad && run.Problem is null;
        var changed = rows.Where(r => r.State == "changed").Select(r => r.Name).ToList();
        var next = !good ? BaselineStateEntity.Failed : outcome.State == ScriptOutcome.Ok ? BaselineStateEntity.Ok : BaselineStateEntity.Differs;
        var news = state.State != next || changed.Count > 0;
        if (mode == BlockModes.Revert && good) db.BaselineStates.Remove(state);
        else
        {
            if (state.State != next || state.SinceUtc is null) state.SinceUtc = now;
            var message = run.Problem ?? outcome.Message;
            (state.State, state.Message, state.CheckedUtc, state.Revision, state.Level) = (next, message.Length > 500 ? message[..500] : message, now, revision, level);
            state.RowsJson = rows.Count == 0 ? null : JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        }
        await db.SaveChangesAsync();
        // Ein Lauf ohne Neuigkeiten füllt nur die Datenbank.
        if (!news) await db.ScriptRuns.Where(r => r.Id == run.Id).ExecuteDeleteAsync();
        if ((changed.Count > 0 || mode == BlockModes.Revert && good) && await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == run.AgentId) is { } agent)
        {
            var name = await db.Baselines.AsNoTracking().Where(b => b.Id == baseline).Select(b => b.Name).FirstOrDefaultAsync() ?? BlockCatalog.Find(state.Block)?.Label ?? "";
            await services.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, mode == BlockModes.Revert ? "baseline.revert" : "baseline.fix", agent, $"„{name}“" + (changed.Count > 0 ? $": {string.Join(", ", changed.Distinct().Take(8))}" : ""), CancellationToken.None);
        }
        // Gleich weiter mit der nächsten Vorgabe dieses Geräts.
        Wake();
    }

    /// <param name="State">ok, changed, diff oder failed.</param>
    public sealed record Row(string Name, string State, string Text);

    internal static List<Row> Rows(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return [];
        static string Of(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() is { Length: > 400 } s ? s[..400] : v.GetString()! : "";
        return [.. rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).Take(200).Select(r => new Row(Of(r, "name"), Of(r, "state") is "ok" or "changed" or "diff" or "failed" ? Of(r, "state") : "ok", Of(r, "text")))];
    }

    public static List<Row> Rows(BaselineStateEntity s)
    {
        try { return s.RowsJson is null ? [] : JsonSerializer.Deserialize<List<Row>>(s.RowsJson, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Trägt ein, welche Vorgaben zu einer Regel gehören. Gespeichert wird erst danach.</summary>
    public static async Task AssignAsync(BastionDbContext db, Guid rule, IReadOnlyCollection<Guid> baselines, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var b in await db.Baselines.ToListAsync(ct))
            if (b.Rules.Contains(rule) != baselines.Contains(b.Id)) (b.Rules, b.UpdatedUtc) = (baselines.Contains(b.Id) ? [.. b.Rules, rule] : [.. b.Rules.Where(r => r != rule)], now);
    }

    public static string LevelText(string level) => level switch { BaselineEntity.Off => "Aus", BaselineEntity.Enforce => "Durchsetzen", _ => "Nur melden" };
    public static string StateText(string state) => state switch { BaselineStateEntity.Ok => "Stimmt", BaselineStateEntity.Differs => "Weicht ab", BaselineStateEntity.Failed => "Fehler", _ => "Noch nicht geprüft" };
}
