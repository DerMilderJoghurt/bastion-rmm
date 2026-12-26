using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>
/// Sucht je Gerät die Zuweisung, deren Einstellung gilt: höhere Priorität zuerst, bei gleicher die strengere, dann nach Name. Innerhalb einer
/// Zuweisung geht die obere Regel vor (ab 0.70.2). Die Kennungen sind die von Regeln, siehe <see cref="AssignmentTarget"/>.
/// </summary>
internal static class AssignmentPick
{
    public static async Task<Dictionary<Guid, Guid>> EvaluateAsync<T>(BastionDbContext db, IQueryable<AgentEntity> agents, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, bool> loose, CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var (entities, evaluator, facts) = await LoadAsync(db, agents, ct);
        return Pick(facts, entities, rules, loose, evaluator);
    }

    /// <param name="globals">Zum Ausprobieren andere globale Ausnahmen als die gespeicherten.</param>
    public static async Task<(List<AssignmentRuleEntity> Entities, AssignmentEvaluator Evaluator, List<DeviceFacts> Devices)> LoadAsync(BastionDbContext db, IQueryable<AgentEntity> agents, CancellationToken ct, IEnumerable<string>? fields = null, IReadOnlyList<AssignmentException>? globals = null)
    {
        var (entities, evaluator) = await LoadAsync(db, ct, globals);
        return (entities, evaluator, await AssignmentLoader.DevicesAsync(db, agents, AssignmentLoader.UsedFields(entities).Union(fields ?? []).ToHashSet(), ct));
    }

    /// <summary>Nur die Zuweisungen, ohne Geräte.</summary>
    public static async Task<(List<AssignmentRuleEntity> Entities, AssignmentEvaluator Evaluator)> LoadAsync(BastionDbContext db, CancellationToken ct, IReadOnlyList<AssignmentException>? globals = null)
    {
        var entities = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        return (entities, new(entities.ToDictionary(r => r.Id, RuleDefinition.From), await AssignmentLoader.CustomTypesAsync(db, ct), globals: globals ?? await GlobalExceptions.LoadAsync(db, ct), limits: await AssignmentLoader.LimitsAsync(db, ct)));
    }

    /// <summary>Alle Regeln aus der Liste, die für dieses Gerät gelten.</summary>
    public static async Task<List<Guid>> MatchingAsync(BastionDbContext db, Guid agent, IReadOnlyCollection<Guid> rules, CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var (entities, evaluator, facts) = await LoadAsync(db, db.Agents.Where(a => a.Id == agent), ct);
        return AssignmentTargets.Of(entities).Where(t => t.Active && rules.Contains(t.Id) && facts.Any(f => evaluator.Matches(t, f))).OrderByDescending(t => t.Priority).Select(t => t.Id).ToList();
    }

    /// <param name="loose">Verliert bei gleicher Priorität.</param>
    public static Dictionary<Guid, Guid> Pick<T>(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> entities, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, bool> loose, AssignmentEvaluator evaluator)
        => Choose(devices, entities, rules, r => loose(r) ? 1 : 0, evaluator).ToDictionary(x => x.Key, x => x.Value.Target.Id);

    /// <param name="rank">Entscheidet zwischen Zuweisungen gleicher Priorität, das Kleinere gewinnt.</param>
    public static Dictionary<Guid, (AssignmentTarget Target, T Rule)> Choose<T>(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> entities, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, int> rank, AssignmentEvaluator evaluator)
        => Hits(devices, entities, rules, rank, evaluator).ToDictionary(x => x.Key, x => x.Value[0]);

    /// <summary>Wie <see cref="Choose"/>, aber mit allen zutreffenden Zuweisungen, die stärkste zuerst. Geräte ohne Treffer fehlen.</summary>
    public static Dictionary<Guid, List<(AssignmentTarget Target, T Rule)>> Hits<T>(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> entities, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, int> rank, AssignmentEvaluator evaluator)
    {
        var assignments = AssignmentTargets.Of(entities.Where(r => r.Active)).Join(rules, t => t.Id, r => r.RuleId, (t, r) => (Target: t, r.Rule))
            .GroupBy(x => x.Target.Entity.Id).Select(g => g.OrderBy(x => x.Target.Position).ToList()).ToList();
        Dictionary<Guid, List<(AssignmentTarget, T)>> result = [];
        foreach (var device in devices)
        {
            var hits = assignments.Select(a => a.FirstOrDefault(x => evaluator.Matches(x.Target, device))).Where(x => x.Target is not null)
                .OrderByDescending(x => x.Target.Priority).ThenBy(x => rank(x.Rule)).ThenBy(x => x.Target.Entity.Name, StringComparer.Ordinal).ToList();
            if (hits.Count > 0) result[device.Id] = hits;
        }
        return result;
    }
}
