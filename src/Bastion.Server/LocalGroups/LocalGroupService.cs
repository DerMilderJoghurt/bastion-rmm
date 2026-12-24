using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.LocalGroups;

/// <summary>
/// Fragt die Windows-Geräte nach ihren lokalen Gruppen und lässt sie angleichen (ab 0.70.1). Wer wirklich geht, entscheidet der Agent
/// unmittelbar vor der Änderung mit denselben Regeln (<see cref="GroupPolicy"/>).
/// </summary>
public sealed class LocalGroupService(IServiceScopeFactory scopes, GroupRules rules, AgentActionService actions, AgentConnectionTracker tracker, TimeProvider time, ILogger<LocalGroupService> logger) : BackgroundService
{
    private const int Parallel = 8;
    // Ohne Regel liest Bastion trotzdem einmal am Tag, damit Auswahl und Vorschau etwas zu zeigen haben.
    internal static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1), ReadEvery = TimeSpan.FromHours(24);
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    private readonly SemaphoreSlim _wake = new(0, 1);

    public void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _wake.WaitAsync(TimeSpan.FromMinutes(1), ct);
            try { await TickAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Lokale Gruppen nicht geprüft"); }
        }
    }

    internal static bool IsDue(LocalGroupStateEntity? state, GroupRule rule, DateTimeOffset now)
        => state?.AttemptUtc is not { } last || state.RuleKey != rule.Key || now - last >= (rule.Enabled ? CheckEvery : ReadEvery);

    internal async Task TickAsync(CancellationToken ct)
    {
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var devices = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.AgentVersion }).ToListAsync(ct);
            var online = devices.Where(d => tracker.IsConnected(d.Id) && AgentFeatures.Supports(d.AgentVersion, AgentFeatures.LocalGroupsMinVersion)).Select(d => d.Id).ToList();
            if (online.Count == 0) return;
            var effective = await rules.ResolveAsync(db, db.Agents.Where(a => online.Contains(a.Id)), ct);
            var states = await db.LocalGroupStates.AsNoTracking().Where(s => online.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
            due = effective.Where(e => IsDue(states.GetValueOrDefault(e.Key), e.Value.Rule, time.GetUtcNow())).Select(e => e.Key).ToList();
        }
        await System.Threading.Tasks.Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (id, token) =>
        {
            try { await RunAsync(id, token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Lokale Gruppen von {AgentId} nicht geprüft", id); }
        });
    }

    /// <summary>Prüft ein Gerät mit der Regel, die jetzt gilt, und gleicht es an, wenn sie das vorsieht.</summary>
    /// <returns>null = erledigt, sonst warum nicht.</returns>
    public async Task<string?> RunAsync(Guid id, CancellationToken ct)
    {
        if (!_busy.TryAdd(id, 0)) return "Die Prüfung läuft gerade schon.";
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.RemovalRequestedUtc == null, ct);
            if (agent is null || agent.OsPlatform != "windows") return "Lokale Gruppen gibt es nur unter Windows.";
            var rule = (await rules.ForAsync(db, id, ct)).Rule;
            var state = await db.LocalGroupStates.FirstOrDefaultAsync(s => s.AgentId == id, ct);
            if (state is null) db.LocalGroupStates.Add(state = new LocalGroupStateEntity { AgentId = id });
            (state.AttemptUtc, state.RuleKey) = (time.GetUtcNow(), rule.Key);
            await db.SaveChangesAsync(ct);

            var args = new Dictionary<string, string> { ["op"] = !rule.Enabled ? "read" : rule.Aligns ? "apply" : "check" };
            if (rule.Enabled) args["order"] = JsonSerializer.Serialize(new GroupOrder(rule.Wishes(), await ManagedAsync(db, id, ct)), JsonSerializerOptions.Web);
            var answer = await actions.RunAsync(id, AgentActions.LocalGroups, args, AuditLog.SystemActor, CancellationToken.None);
            if (!answer.Ok || Parse(answer.Output) is not { } reply) return answer.Ok ? "Die Antwort des Geräts ist unlesbar." : answer.Message;

            var before = Steps(state);
            (state.State, state.Message, state.CheckedUtc) = (reply.State, reply.Message, time.GetUtcNow());
            if (reply.Groups is not null) state.GroupsJson = JsonSerializer.Serialize(reply.Groups, JsonSerializerOptions.Web);
            var steps = reply.Steps ?? [];
            // Was der Agent gerade geändert hat, steht im Activity Feed. Am Gerät zählt nur, wie es jetzt ist.
            state.StepsJson = JsonSerializer.Serialize(steps.Where(s => !s.Done), JsonSerializerOptions.Web);
            await db.SaveChangesAsync(CancellationToken.None);
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            foreach (var (action, detail, error) in News(before, steps)) await audit.WriteAsAsync(null, AuditLog.SystemActor, action, agent, detail, CancellationToken.None, error);
            return reply.State == GroupStates.Failed ? reply.Message ?? "Das Gerät hat einen Fehler gemeldet." : null;
        }
        finally { _busy.TryRemove(id, out _); }
    }

    /// <summary>Jede Änderung, dazu Abweichungen und Fehler, die beim letzten Mal noch nicht da waren.</summary>
    internal static IEnumerable<(string Action, string Detail, string? Error)> News(IReadOnlyList<GroupStep> before, IReadOnlyList<GroupStep> steps)
    {
        var known = before.Select(s => (s.Group, s.Sid, s.Name, s.Verdict, s.Error)).ToHashSet();
        foreach (var s in steps)
        {
            var add = s.Verdict == GroupVerdicts.Missing;
            var where = $"{GroupName(s.Group)}: {s.Name}";
            if (s.Done) yield return (add ? "localgroup.add" : "localgroup.remove", where, null);
            else if (known.Contains((s.Group, s.Sid, s.Name, s.Verdict, s.Error))) { }
            else if (s.Error is not null) yield return (add ? "localgroup.add" : "localgroup.remove", where, s.Error);
            else if (GroupVerdicts.IsDrift(s.Verdict)) yield return ("localgroup.drift", $"{where} ({VerdictText(s.Verdict)})", null);
        }
    }

    public static string GroupName(string sid) => sid == GroupPolicy.Admins ? "Administratoren" : "Benutzer";
    public static string VerdictText(string verdict) => verdict switch
    {
        GroupVerdicts.Allowed => "erlaubt", GroupVerdicts.Protected => "bleibt immer", GroupVerdicts.Unknown => "unbekanntes Konto", GroupVerdicts.Last => "letzter Administrator, bleibt",
        GroupVerdicts.Extra => "nicht erlaubt", GroupVerdicts.Missing => "fehlt", GroupVerdicts.Absent => "gibt es am Gerät nicht", _ => verdict,
    };

    /// <summary>Name des Kontos, dessen Kennwort Bastion auf dem Gerät verwaltet. Es bleibt immer Administrator.</summary>
    public static async Task<string?> ManagedAsync(BastionDbContext db, Guid agent, CancellationToken ct) => await db.AdminAccounts.Where(a => a.AgentId == agent && a.State != AccountStates.Off).Select(a => a.Account).FirstOrDefaultAsync(ct);

    private static GroupReply? Parse(string? json)
    {
        try { return json is null ? null : JsonSerializer.Deserialize<GroupReply>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private static List<T> List<T>(string? json)
    {
        try { return json is null ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }
    public static IReadOnlyList<LocalGroupDto> Groups(LocalGroupStateEntity? state) => List<LocalGroupDto>(state?.GroupsJson);
    public static IReadOnlyList<GroupStep> Steps(LocalGroupStateEntity? state) => List<GroupStep>(state?.StepsJson);
}
