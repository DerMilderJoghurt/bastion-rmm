using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Defender;

/// <param name="Problem">Warum gar nichts geschah, null = ausgeführt.</param>
/// <param name="Results">Was aus den einzelnen Werten wurde, vom Gerät zurückgelesen.</param>
public sealed record DefenderOutcome(string? Problem, IReadOnlyList<DefenderResultDto> Results);

/// <summary>
/// Setzt die Vorgaben für Microsoft Defender auf den Geräten durch (ab 0.100.0): gleich nach dem Speichern, sobald ein Gerät wieder da ist und wenn sein gemeldeter Stand abweicht.
/// Geschickt wird nur, was abweicht. Was Richtlinie, Intune oder Manipulationsschutz festhalten, fasst Bastion nicht an, ebenso wenig Geräte, auf denen ein anderer Virenscanner schützt.
/// </summary>
public sealed class DefenderEnforcer(IServiceScopeFactory scopes, DefenderRules rules, AgentActionService actions, AgentConnectionTracker tracker, TimeProvider time, ILogger<DefenderEnforcer> logger) : BackgroundService
{
    private const int Parallel = 8;
    /// <summary>So lange lässt Bastion ein Gerät in Ruhe, das etwas nicht angenommen hat.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromHours(6);
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    /// <summary>Zuletzt verglichener Stand je Gerät. Hat sich nichts geändert, muss niemand das Inventar noch einmal lesen.</summary>
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset? At, string Rule, bool Open)> _seen = new();
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _wake.WaitAsync(TimeSpan.FromMinutes(1), ct);
            try { await TickAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgaben für Windows Defender nicht geprüft"); }
        }
    }

    internal static IQueryable<AgentEntity> Devices(BastionDbContext db) => db.Agents.Where(a => a.OsPlatform == "windows" && a.SmallJson == null && a.RemovalRequestedUtc == null);

    internal async Task TickAsync(CancellationToken ct)
    {
        List<Guid> due = [];
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            // Ohne jede Vorgabe gibt es nichts zu vergleichen.
            if (rules.Global.SaysNothing && !await db.DefenderStates.AnyAsync(s => s.PlacedJson != null, ct) && !await db.Customers.AnyAsync(c => c.DefenderRuleJson != null, ct) && !await db.Sites.AnyAsync(s => s.DefenderRuleJson != null, ct) && !await db.Agents.AnyAsync(a => a.DefenderRuleJson != null, ct)) return;
            var online = (await Devices(db).Select(a => new { a.Id, a.AgentVersion }).ToListAsync(ct)).Where(a => tracker.IsConnected(a.Id) && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.AntivirusMinVersion)).Select(a => a.Id).ToList();
            if (online.Count == 0) return;
            var plans = await rules.ResolveAsync(db, db.Agents.Where(a => online.Contains(a.Id)), ct);
            var states = await db.DefenderStates.AsNoTracking().Where(s => online.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
            var saved = await db.AgentSnapshots.AsNoTracking().Where(s => online.Contains(s.AgentId) && s.Kind == AvArea.Area).Select(s => new { s.AgentId, s.AtUtc }).ToDictionaryAsync(s => s.AgentId, s => (DateTimeOffset?)s.AtUtc, ct);
            foreach (var (id, plan) in plans)
            {
                var last = states.GetValueOrDefault(id);
                if (plan.SaysNothing && last?.PlacedJson is null) continue;
                var (at, retry) = (saved.GetValueOrDefault(id), last?.AttemptUtc is not { } tried || last.RuleKey != plan.Key || time.GetUtcNow() - tried >= RetryAfter);
                if (_seen.TryGetValue(id, out var seen) && seen.At == at && seen.Rule == plan.Key && !(seen.Open && retry)) continue;
                due.Add(id);
            }
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) =>
        {
            try { await RunAsync(id, null, [], token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Vorgaben für Windows Defender auf {AgentId} nicht gesetzt", id); }
        });
    }

    /// <summary>Bringt ein Gerät auf den Stand seiner Vorgaben.</summary>
    /// <param name="user">Wer es angestoßen hat, null = Bastion selbst.</param>
    /// <param name="drop">Ausnahmen, die am Gerät weg sollen, auch wenn sie nicht von Bastion sind.</param>
    public async Task<DefenderOutcome> RunAsync(Guid id, string? user, IReadOnlyList<DefenderOrder> drop, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(id, _ => new(1, 1));
        if (!await gate.WaitAsync(user is null ? TimeSpan.Zero : TimeSpan.FromSeconds(60), ct)) return new("Bastion stellt Defender auf diesem Gerät gerade schon ein. Bitte gleich noch einmal versuchen.", []);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            if (await Devices(db).AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is not { } agent) return new("Vorgaben für Defender gibt es nur für Windows-Geräte.", []);
            var plan = (await rules.ResolveAsync(db, db.Agents.Where(a => a.Id == id), ct))[id];
            if (!AgentFeatures.Supports(agent.AgentVersion, AgentFeatures.AntivirusMinVersion)) return new($"Das Gerät braucht Agent {AgentFeatures.AntivirusMinVersion} oder neuer, installiert ist {agent.AgentVersion}.", []);
            if (!tracker.IsConnected(id)) return new("Das Gerät ist offline. Bastion setzt die Werte, sobald es wieder da ist.", []);
            var row = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == AvArea.Area).Select(s => new { s.DataJson, s.AtUtc }).FirstOrDefaultAsync(ct);
            var state = DefenderCheck.Read(row?.DataJson);
            var actor = user ?? AuditLog.SystemActor;
            if (state is null)
            {
                var read = await actions.RunAsync(id, AgentActions.SystemList, new Dictionary<string, string> { ["kind"] = AvArea.Area }, actor, ct);
                if (!read.Ok || await SystemOps.StoreAsync(db, id, AvArea.Area, read.Output, time.GetUtcNow(), ct) is not { } json) return Seen(new(read.Ok ? "Die Antwort des Geräts ist unlesbar." : read.Message, []), row?.AtUtc, true);
                state = DefenderCheck.Read(json)!;
            }
            var last = await db.DefenderStates.FirstOrDefaultAsync(s => s.AgentId == id, ct);
            var (now, placed) = (time.GetUtcNow(), DefenderCheck.Placed(last).ToHashSet(StringComparer.OrdinalIgnoreCase));
            if (DefenderCheck.Skipped(state) is { } skipped) return Seen(new($"{skipped}. Hier stellt Bastion nichts ein.", []), row?.AtUtc, false);

            var retry = user is not null || last?.AttemptUtc is not { } tried || last.RuleKey != plan.Key || now - tried >= RetryAfter;
            var verdict = DefenderCheck.Judge(plan, state, last, agent.AgentVersion, retry);
            var open = verdict.Gaps.Where(g => g.Why == DefenderGap.Wait).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = plan.Exclusions.Select(x => x.Entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var gone = placed.Where(p => !wanted.Contains(p)).Select(Split).OfType<DefenderOrder>().Concat(drop.Where(d => !wanted.Contains($"{d.Kind}|{d.Value}"))).DistinctBy(d => $"{d.Kind}|{d.Value}".ToLowerInvariant()).ToList();
            var order = new DefenderApplyOrder(plan.Values.Where(v => open.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value.Value), plan.Exclusions.Where(x => open.Contains(x.Entry.Key)).Select(x => new DefenderOrder(x.Entry.Kind, x.Entry.Value)).ToList(), gone);
            // Was festgehalten wird, gehört auch ohne Auftrag zur Antwort.
            var held = verdict.Gaps.Where(g => g.Why != DefenderGap.Wait).Select(g => new DefenderResultDto(g.Key, false, g.Why)).ToList();
            if (order.Values!.Count + order.Add!.Count + gone.Count == 0) return Seen(new(null, held), row?.AtUtc, held.Count > 0);

            if (last is null) db.DefenderStates.Add(last = new() { AgentId = id });
            (last.RuleKey, last.AttemptUtc) = (plan.Key, now);
            await db.SaveChangesAsync(ct);
            var answer = await actions.RunAsync(id, AgentActions.SystemAction, new Dictionary<string, string> { ["area"] = AvArea.Area, ["op"] = AvArea.Apply, ["data"] = JsonSerializer.Serialize(order, JsonSerializerOptions.Web) }, actor, CancellationToken.None);
            var results = Results(answer.Output);
            foreach (var area in new[] { AvArea.Area, DefenderExclusions.Area }) await SystemOps.StoreAsync(db, id, area, answer.Output, time.GetUtcNow(), CancellationToken.None);
            var known = DefenderCheck.Failed(last).Select(f => (f.Key, f.Why)).ToHashSet();
            if (results.Count > 0)
            {
                last.Message = null;
                last.FailedJson = results.Any(r => !r.Ok) ? JsonSerializer.Serialize(results.Where(r => !r.Ok), JsonSerializerOptions.Web) : null;
                // Was schon vorher da war, stammt nicht von Bastion und bleibt später auch stehen.
                foreach (var add in order.Add) if (results.Any(r => r is { Ok: true, Had: false } && Is(r, add))) placed.Add($"{add.Kind}|{add.Value}");
                foreach (var d in gone) if (results.Any(r => r.Ok && Is(r, d))) placed.Remove($"{d.Kind}|{d.Value}");
                last.PlacedJson = placed.Count == 0 ? null : JsonSerializer.Serialize(placed.Order(StringComparer.OrdinalIgnoreCase), JsonSerializerOptions.Web);
            }
            else last.Message = answer.Message.Length > 500 ? answer.Message[..500] : answer.Message;
            await db.SaveChangesAsync(CancellationToken.None);

            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            string Said(DefenderResultDto r) => gone.Any(d => Is(r, d)) ? $"Ausnahme entfernt: {r.Key[(r.Key.IndexOf('|') + 1)..]}" : order.Values.TryGetValue(r.Key, out var v) && DefenderSettings.Find(r.Key) is { } s ? $"{s.Title}: {s.Say(v)}" : $"Ausnahme: {r.Key[(r.Key.IndexOf('|') + 1)..]}";
            var done = results.Where(r => r is { Ok: true, Had: false }).Select(Said).ToList();
            // Einen Fehler, der beim letzten Mal schon da war, meldet Bastion nicht alle sechs Stunden neu.
            var broken = results.Where(r => !r.Ok && (user is not null || !known.Contains((r.Key, r.Why)))).ToList();
            async Task WriteAsync(string details, string? error) { if (user is null) await audit.WriteAsAsync(null, actor, "defender.apply", agent, details, CancellationToken.None, error); else await audit.WriteAsync("defender.apply", agent, details, CancellationToken.None, error); }
            if (done.Count > 0) await WriteAsync(string.Join(", ", done), null);
            if (broken.Count > 0) await WriteAsync(string.Join(", ", broken.Select(Said)), string.Join(", ", broken.Select(b => new DefenderGap(b.Key, b.Why ?? "ignored").Say()).Distinct()));
            if (results.Count == 0) await WriteAsync("Vorgaben setzen", answer.Message);
            logger.LogInformation("Windows Defender auf {Hostname} eingestellt: {Done} übernommen, {Failed} nicht übernommen, {Held} festgehalten{Problem}", agent.Hostname, done.Count, results.Count(r => !r.Ok), held.Count, results.Count == 0 ? $" ({answer.Message})" : "");
            var at = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == id && s.Kind == AvArea.Area).Select(s => (DateTimeOffset?)s.AtUtc).FirstOrDefaultAsync(CancellationToken.None);
            return Seen(new(results.Count == 0 ? answer.Message : null, [.. results, .. held]), at, results.Count == 0 || held.Count > 0 || results.Any(r => !r.Ok));

            DefenderOutcome Seen(DefenderOutcome outcome, DateTimeOffset? at, bool open) { _seen[id] = (at, plan.Key, open); return outcome; }
        }
        finally { gate.Release(); }
    }

    private static bool Is(DefenderResultDto r, DefenderOrder o) => string.Equals(r.Key, $"{o.Kind}|{o.Value}", StringComparison.OrdinalIgnoreCase);
    private static DefenderOrder? Split(string key) => key.IndexOf('|') is > 0 and var i ? new(key[..i], key[(i + 1)..]) : null;

    internal static IReadOnlyList<DefenderResultDto> Results(string? output)
    {
        try { return (JsonNode.Parse(output ?? "null") as JsonObject)?[AvArea.Results]?.Deserialize<List<DefenderResultDto>>(JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }
}
