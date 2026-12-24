using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Sucht je Gerät die Zuweisung, deren Regel gilt: höhere Priorität zuerst, bei gleicher die strengere, dann nach Name.</summary>
internal static class AssignmentPick
{
    public static async Task<Dictionary<Guid, Guid>> EvaluateAsync<T>(BastionDbContext db, IQueryable<AgentEntity> agents, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, bool> loose, CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var entities = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        var definitions = entities.ToDictionary(r => r.Id, RuleDefinition.From);
        var facts = await AssignmentLoader.DevicesAsync(db, agents, AssignmentLoader.UsedFields(definitions.Values), ct);
        return Pick(facts, entities, rules, loose, new AssignmentEvaluator(definitions, await AssignmentLoader.CustomTypesAsync(db, ct)));
    }

    /// <summary>Alle Zuweisungen aus der Liste, die für dieses Gerät gelten.</summary>
    public static async Task<List<Guid>> MatchingAsync(BastionDbContext db, Guid agent, IReadOnlyCollection<Guid> rules, CancellationToken ct)
    {
        if (rules.Count == 0) return [];
        var entities = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        var definitions = entities.ToDictionary(r => r.Id, RuleDefinition.From);
        var facts = await AssignmentLoader.DevicesAsync(db, db.Agents.Where(a => a.Id == agent), AssignmentLoader.UsedFields(definitions.Values), ct);
        var evaluator = new AssignmentEvaluator(definitions, await AssignmentLoader.CustomTypesAsync(db, ct));
        return entities.Where(r => r.Active && rules.Contains(r.Id) && facts.Any(f => evaluator.Matches(definitions[r.Id], f))).OrderByDescending(r => r.Priority).Select(r => r.Id).ToList();
    }

    /// <param name="loose">Verliert bei gleicher Priorität.</param>
    public static Dictionary<Guid, Guid> Pick<T>(IEnumerable<DeviceFacts> devices, IEnumerable<AssignmentRuleEntity> entities, IReadOnlyList<(Guid RuleId, T Rule)> rules, Func<T, bool> loose, AssignmentEvaluator evaluator)
    {
        var ordered = entities.Where(r => r.Active).Join(rules, r => r.Id, a => a.RuleId, (r, a) => (Entity: r, a.Rule, Definition: RuleDefinition.From(r)))
            .OrderByDescending(x => x.Entity.Priority).ThenBy(x => loose(x.Rule)).ThenBy(x => x.Entity.Name, StringComparer.Ordinal).ToList();
        Dictionary<Guid, Guid> result = [];
        foreach (var device in devices)
            foreach (var (entity, _, definition) in ordered)
                if (evaluator.Matches(definition, device)) { result[device.Id] = entity.Id; break; }
        return result;
    }
}
