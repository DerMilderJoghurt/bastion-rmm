using System.Globalization;
using System.Text.Json.Serialization;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Wann eine Gruppe von Geräten eine freigegebene Version des Agents oder eines Sensors bekommt.</summary>
/// <param name="RuleId">Zuweisung, die die Geräte auswählt. null = alle übrigen.</param>
/// <param name="Days">Tage nach der Freigabe, <see cref="Manual"/> = nur von Hand.</param>
/// <param name="From">Beginn der Uhrzeit (HH:mm), null = jederzeit. Liegt das Ende davor, geht es über Mitternacht.</param>
public sealed record AgentStage(Guid? RuleId = null, int Days = 0, string? From = null, string? To = null)
{
    public const int Manual = -1;
    public static readonly IReadOnlyList<(int Days, string Label)> Choices =
        [(0, "Sofort"), (1, "Nach 1 Tag"), (2, "Nach 2 Tagen"), (3, "Nach 3 Tagen"), (7, "Nach 7 Tagen"), (14, "Nach 14 Tagen"), (30, "Nach 30 Tagen"), (Manual, "Nur von Hand")];

    /// <summary>Längste Wartezeit, die man selbst eintragen kann (ab 0.78.0).</summary>
    public const int MaxDays = 365;

    [JsonIgnore] public bool IsManual => Days < 0;
    [JsonIgnore] public bool HasWindow => !IsManual && TryTime(From, out _) && TryTime(To, out _) && From != To;
    [JsonIgnore] public string Label => (Choices.FirstOrDefault(c => c.Days == Days).Label ?? $"Nach {Days} Tagen") + (HasWindow ? $", {From} bis {To} Uhr" : "");

    public static bool TryTime(string? value, out TimeOnly time) => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    /// <summary>Frühester Zeitpunkt ab <paramref name="now"/>, zu dem das Gerät dran ist. null = nur von Hand.</summary>
    public DateTimeOffset? Next(DateTimeOffset released, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (IsManual) return null;
        var start = released.AddDays(Days);
        if (start < now) start = now;
        if (!HasWindow || !TryTime(From, out var from) || !TryTime(To, out var to)) return start;
        var local = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        var time = TimeOnly.FromDateTime(local);
        if (time.IsBetween(from, to)) return start; // rechnet auch über Mitternacht richtig
        var open = local.Date + from.ToTimeSpan();
        if (open < local) open = open.AddDays(1);
        return ScheduleZones.ToUtc(open, zone);
    }
}

/// <summary>Warum ein Gerät eine freigegebene Version noch nicht bekommt.</summary>
/// <param name="From">Dann ist es dran, wenn das schon feststeht.</param>
public sealed record AgentWait(AgentWaitReason Reason, DateTimeOffset? From = null, string? Rule = null);
public enum AgentWaitReason { Time, Manual, Failed, Pending }

/// <summary>Reihenfolge, in der freigegebene Agent-Versionen an die Geräte gehen (ab 0.63.0). Ohne Stufen bekommen sie alle sofort. Für Sensoren gibt es eine eigene.</summary>
public class AgentSchedule(TimeProvider time, ScheduleZones? zones = null)
{
    private sealed record Plan(IReadOnlyDictionary<Guid, (AgentStage Stage, string Rule)> Devices, AgentStage Others, bool Staged, bool HoldOnFailure);
    /// <summary>Alle Geräte, die beim Aufbau des Plans da waren. Neue warten kurz, bis feststeht, welche Regel sie trifft.</summary>
    private volatile IReadOnlySet<Guid> _known = new HashSet<Guid>();
    private volatile Plan _plan = new(new Dictionary<Guid, (AgentStage, string)>(), new(), false, true);
    private volatile IReadOnlyDictionary<string, IReadOnlySet<Guid>> _failed = new Dictionary<string, IReadOnlySet<Guid>>();

    public bool IsActive => _plan.Staged || _plan.Others != new AgentStage();
    public bool HasFailed(string version) => _failed.ContainsKey(version);
    public Guid? RuleOf(Guid agent) => _plan.Devices.TryGetValue(agent, out var hit) ? hit.Stage.RuleId : null;

    /// <summary>null = das Gerät darf die Version jetzt bekommen.</summary>
    public AgentWait? WaitFor(Guid agent, string version, DateTimeOffset? released)
    {
        var plan = _plan;
        if (!IsActive || released is not { } since) return null;
        var hit = plan.Devices.GetValueOrDefault(agent);
        if (hit.Stage is null && plan.Staged && !_known.Contains(agent)) return new(AgentWaitReason.Pending);
        var stage = hit.Stage ?? plan.Others;
        if (stage.IsManual) return new(AgentWaitReason.Manual, Rule: hit.Rule);
        // Wer selbst gescheitert ist, darf es weiter versuchen. Aufgehalten werden nur die, die noch vor sich haben, was dort schiefging.
        if (plan.HoldOnFailure && stage.Days > 0 && _failed.TryGetValue(version, out var broken) && !broken.Contains(agent)) return new(AgentWaitReason.Failed, Rule: hit.Rule);
        var now = time.GetUtcNow();
        return stage.Next(since, now, zones?.Of(agent) ?? time.LocalTimeZone) is { } next && next > now ? new(AgentWaitReason.Time, next, hit.Rule) : null;
    }

    /// <summary>Wertet die Zuweisungen neu aus.</summary>
    public async Task ReloadAsync(BastionDbContext db, AgentRolloutSettings settings, CancellationToken ct)
    {
        await ReloadFailedAsync(db, ct);
        Dictionary<Guid, (AgentStage, string)> devices = [];
        if (settings.Stages is { Count: > 0 })
        {
            var (entities, evaluator, facts) = await AssignmentPick.LoadAsync(db, db.Agents, ct);
            devices = Assign(facts, entities, settings.Stages!, evaluator);
            _known = facts.Select(f => f.Id).ToHashSet();
        }
        Use(settings, devices);
    }

    internal void Use(AgentRolloutSettings settings, IReadOnlyDictionary<Guid, (AgentStage, string)> devices, IReadOnlySet<Guid>? known = null, IReadOnlyDictionary<string, IReadOnlySet<Guid>>? failed = null)
    {
        (_known, _failed) = (known ?? _known, failed ?? _failed);
        _plan = new(devices, settings.Others ?? new(), settings.Stages is { Count: > 0 }, settings.HoldOnFailure);
    }

    public async Task ReloadFailedAsync(BastionDbContext db, CancellationToken ct) => _failed = await FailedAsync(db, ct);

    /// <summary>Geräte je Version, auf denen sie gescheitert ist.</summary>
    protected virtual async Task<IReadOnlyDictionary<string, IReadOnlySet<Guid>>> FailedAsync(BastionDbContext db, CancellationToken ct)
        => (await db.Agents.AsNoTracking().Where(a => a.AgentUpdateJson != null).Select(a => new { a.Id, a.AgentVersion, a.AgentUpdateJson }).ToListAsync(ct))
            .Select(a => (a.Id, a.AgentVersion, Last: AgentUpdateStatus.Parse(a.AgentUpdateJson)))
            .Where(a => a.Last is { Failed: true } last && last.Version != a.AgentVersion)
            .GroupBy(a => a.Last!.Version).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(a => a.Id).ToHashSet());

    /// <summary>Die vorsichtigere Stufe zuerst.</summary>
    internal static int Rank(AgentStage stage) => stage.IsManual ? int.MinValue : -stage.Days;

    /// <summary>
    /// Stufe je Gerät. Treffen mehrere Zuweisungen zu, gilt wie überall die mit der höheren Priorität, bei gleicher die vorsichtigere.
    /// Inaktive Zuweisungen zählen nicht.
    /// </summary>
    internal static Dictionary<Guid, (AgentStage Stage, string Rule)> Assign(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> rules,
        IReadOnlyList<AgentStage> stages, AssignmentEvaluator evaluator)
        => AssignmentPick.Choose(devices, rules, stages.Where(s => s.RuleId is not null).Select(s => (s.RuleId!.Value, s)).ToList(), Rank, evaluator)
            .ToDictionary(x => x.Key, x => (x.Value.Rule, x.Value.Target.Name));
}

/// <summary>Bietet wartenden Geräten ihre Version an, sobald sie dran sind, auch ohne dass sie sich neu verbinden.</summary>
public sealed class AgentScheduleService(IServiceScopeFactory scopes, AgentSchedule schedule, AgentRollout rollout, AgentReleases releases, AgentUpdateOffers offers,
    ScheduleZones zones, TimeProvider time, ILogger<AgentScheduleService> logger) : BackgroundService
{
    /// <summary>So oft werden die Zuweisungen neu ausgewertet, zum Beispiel weil ein Gerät den Kunden gewechselt hat.</summary>
    private const int RulesEvery = 10;
    private HashSet<Guid> _waiting = [];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        for (var tick = 0; await timer.WaitForNextTickAsync(ct); tick++)
        {
            try { await RunAsync(tick % RulesEvery == 0, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Reihenfolge der Agent-Updates nicht ausgewertet"); }
        }
    }

    internal async Task RunAsync(bool rules, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        // Ein Gerät kann inzwischen den Standort oder seine eigene Zeitzone gewechselt haben.
        await zones.RefreshAsync(db, ct);
        if (!schedule.IsActive && _waiting.Count == 0) return;
        if (rules) await schedule.ReloadAsync(db, rollout.Settings, ct);
        else await schedule.ReloadFailedAsync(db, ct);

        var agents = await db.Agents.AsNoTracking().Select(a => new { a.Id, a.AgentVersion, a.OsPlatform, a.Architecture, a.AgentRid }).ToListAsync(ct);
        var waiting = agents.Where(a => releases.PlannedFor(a.Id, a.AgentVersion, AgentPackageCatalog.RidOf(a.OsPlatform, a.Architecture, a.AgentRid)) is not null).Select(a => a.Id).ToHashSet();
        var due = _waiting.Except(waiting).ToList();
        _waiting = waiting;
        if (due.Count > 0) offers.PushInBackground(await db.Agents.AsNoTracking().Where(a => due.Contains(a.Id)).WithoutInventory().ToListAsync(ct), logger);
    }
}
