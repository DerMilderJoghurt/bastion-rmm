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
/// Fragt die Geräte nach ihren lokalen Gruppen (ab 0.70.2 alle, auch Linux und Mac) und lässt sie unter Windows angleichen (ab 0.70.1). Wer wirklich geht, entscheidet der Agent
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

    /// <summary>Die Mindestversion, ab der der Agent die Gruppen dieses Systems lesen kann, null = dort gibt es sie nicht.</summary>
    public static string? MinVersion(string? platform) => platform switch { "windows" => AgentFeatures.LocalGroupsMinVersion, "linux" or "macos" => AgentFeatures.AllGroupsMinVersion, _ => null };
    public static bool CanRead(string? platform, string? version) => MinVersion(platform) is { } min && AgentFeatures.Supports(version, min);

    /// <summary>Festlegen lassen sich nur die Windows-Gruppen. Für andere Systeme gilt nie eine Regel, auch wenn die Ebene darüber eine hat.</summary>
    public static GroupRule For(string? platform, GroupRule rule) => platform == "windows" ? rule : rule with { Mode = GroupRule.Off };

    /// <param name="all">Der Agent kann alle Gruppen melden. Hat er bisher nur die beiden mit Regel gemeldet, war er da noch älter.</param>
    internal static bool IsDue(LocalGroupStateEntity? state, GroupRule rule, DateTimeOffset now, bool all = false)
        => state?.AttemptUtc is not { } last || state.RuleKey != rule.Key || now - last >= (rule.Enabled || all && state.State == GroupStates.Ok && Groups(state).Count <= 2 ? CheckEvery : ReadEvery);

    internal async Task TickAsync(CancellationToken ct)
    {
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var devices = await db.Agents.AsNoTracking().Where(a => a.RemovalRequestedUtc == null && a.SmallJson == null).Select(a => new { a.Id, a.AgentVersion, a.OsPlatform }).ToListAsync(ct);
            var online = devices.Where(d => tracker.IsConnected(d.Id) && CanRead(d.OsPlatform, d.AgentVersion)).Select(d => d.Id).ToList();
            if (online.Count == 0) return;
            var byId = devices.ToDictionary(d => d.Id);
            var effective = await rules.ResolveAsync(db, db.Agents.Where(a => online.Contains(a.Id)), ct);
            var states = await db.LocalGroupStates.AsNoTracking().Where(s => online.Contains(s.AgentId)).ToDictionaryAsync(s => s.AgentId, ct);
            due = effective.Where(e => IsDue(states.GetValueOrDefault(e.Key), For(byId[e.Key].OsPlatform, e.Value.Rule), time.GetUtcNow(), AgentFeatures.Supports(byId[e.Key].AgentVersion, AgentFeatures.AllGroupsMinVersion))).Select(e => e.Key).ToList();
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
            if (agent is null || MinVersion(agent.OsPlatform) is not { } min) return "Dieses Gerät hat keine lokalen Gruppen.";
            if (!CanRead(agent.OsPlatform, agent.AgentVersion)) return $"Braucht Agent {min} oder neuer.";
            var rule = For(agent.OsPlatform, (await rules.ForAsync(db, id, ct)).Rule);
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

    /// <summary>Nimmt ein Konto in eine Gruppe auf oder entfernt es (ab 0.70.3). Der Stand danach kommt gleich mit.</summary>
    /// <returns>null = erledigt, sonst warum nicht.</returns>
    public async Task<string?> ChangeAsync(BastionDbContext db, AgentEntity agent, string group, GroupEntry member, bool add, string user, CancellationToken ct)
        => await SendAsync(db, agent, new Dictionary<string, string> { ["op"] = "member", ["group"] = group, ["sid"] = member.Sid ?? "", ["name"] = member.Name, ["add"] = add ? "1" : "0" }, user, ct) is { Ok: false } failed ? failed.Message : null;

    /// <summary>Mitglied ändern oder eine Gruppe anlegen, ändern oder löschen (ab 0.71.0).</summary>
    /// <returns>Message bei Erfolg: was dabei nicht ging, z. B. ein unbekanntes Konto beim Anlegen.</returns>
    public async Task<(bool Ok, string? Message)> SendAsync(BastionDbContext db, AgentEntity agent, IReadOnlyDictionary<string, string> args, string user, CancellationToken ct)
    {
        if (!_busy.TryAdd(agent.Id, 0)) return (false, "Gerade läuft dort eine Prüfung der Gruppen. Bitte gleich noch einmal versuchen.");
        try
        {
            var answer = await actions.RunAsync(agent.Id, AgentActions.LocalGroups, args, user, ct);
            if (!answer.Ok) return (false, answer.Message);
            if (Parse(answer.Output) is not { State: GroupStates.Ok, Groups: { } groups } reply) return (false, "Die Antwort des Geräts ist unlesbar.");
            var state = await db.LocalGroupStates.FirstOrDefaultAsync(s => s.AgentId == agent.Id, CancellationToken.None);
            if (state is null) db.LocalGroupStates.Add(state = new LocalGroupStateEntity { AgentId = agent.Id });
            (state.State, state.Message, state.CheckedUtc) = (GroupStates.Ok, null, time.GetUtcNow());
            state.GroupsJson = JsonSerializer.Serialize(groups, JsonSerializerOptions.Web);
            // Gilt eine Regel, prüft sie gleich neu, ob das Ergebnis passt.
            if (args.GetValueOrDefault("group") is GroupPolicy.Admins or GroupPolicy.Users) state.AttemptUtc = null;
            await db.SaveChangesAsync(CancellationToken.None);
            return (true, reply.Message);
        }
        finally { _busy.TryRemove(agent.Id, out _); }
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

    /// <summary>Name der beiden Gruppen, für die es Regeln gibt.</summary>
    public static string GroupName(string sid) => sid == GroupPolicy.Admins ? "Administratoren" : "Benutzer";
    /// <summary>Alle anderen heißen so, wie das Gerät sie meldet.</summary>
    public static string Title(LocalGroupDto g) => g.Sid is GroupPolicy.Admins or GroupPolicy.Users ? GroupName(g.Sid) : g.Name;
    /// <summary>Fasst dieselbe Gruppe über alle Geräte zusammen: eingebaute über ihre Kennung, denn sie heißen je nach Sprache anders, eigene über den Namen.</summary>
    public static string Key(string? platform, LocalGroupDto g) => g.Sid.StartsWith("S-1-5-32-", StringComparison.Ordinal) ? g.Sid : $"{platform}:{g.Name.ToLowerInvariant()}";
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
