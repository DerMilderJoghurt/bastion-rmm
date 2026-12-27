using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Eine Stelle, die eine Zuweisung verwendet.</summary>
/// <param name="Target">Die verwendete Zuweisung.</param>
/// <param name="Note">Wie sie verwendet wird, zum Beispiel „ist nicht Mitglied von“.</param>
/// <param name="Href">Dorthin, wo sich das ändern lässt. null = dafür fehlt dem Benutzer das Recht.</param>
/// <param name="Type">Typ der verwendenden Zuweisung, null = eine Einstellung.</param>
/// <param name="Loose">Die Stelle meint keine bestimmte Zuweisung, hängt aber von allen ab. Das sperrt das Löschen nicht, wird dabei aber angezeigt.</param>
public sealed record AssignmentUse(Guid Target, string Name, string Note, string? Href, string? Type = null, bool Active = true, bool Loose = false, bool Global = false)
{
    /// <summary>Beim Löschen träfe diese Stelle sonst still andere Geräte.</summary>
    public bool Blocks => Global || Type is not null && !Loose;
}

/// <summary>
/// Wo Zuweisungen verwendet werden (ab 0.67.0): für die Seite der Zuweisung, die Liste und die Prüfung vor dem Löschen.
/// Was künftig Zuweisungen verwendet, etwa Jobs, kommt in <see cref="AssignmentActions"/> dazu.
/// </summary>
public sealed class AssignmentUsage(BastionDbContext db, AssignmentActions actions, UserAccess userAccess)
{
    public async Task<ILookup<Guid, AssignmentUse>> LoadAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var rules = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        List<AssignmentUse> uses = [.. References(rules)];
        foreach (var target in AssignmentTargets.Of(rules))
            foreach (var (kind, state) in actions.Kinds.SelectMany(k => k.All().Where(s => s.Target == target.Id).Select(s => (k, s))))
                uses.Add(new(target.Entity.PilotOf ?? target.Entity.Id, kind.Label, target.Label.Length == 0 ? state.Summary : $"{target.Label}: {state.Summary}", kind.Href.Length > 0 && access.HasGlobal(kind.Permission) ? kind.Href : null));
        foreach (var e in (await GlobalExceptions.LoadAsync(db, ct)).Where(e => e.Kind == "rule"))
            uses.Add(new(e.Id, "Globale Ausnahmen", (e.InRules, e.InPackages) switch
            {
                (true, true) => "nimmt deren Geräte aus allen Zuweisungen und Check-Paketen aus",
                (true, false) => "nimmt deren Geräte aus allen Zuweisungen aus",
                (false, true) => "nimmt deren Geräte aus allen Check-Paketen aus",
                _ => "gerade ausgeschaltet",
            }, "/settings/assignments", Global: true));
        foreach (var f in await db.CustomFields.AsNoTracking().Where(f => f.OnlyJson != null).OrderBy(f => f.Name).ToListAsync(ct))
            foreach (var e in CustomFields.FieldReach.Of(f).Where(e => e.Kind == "rule"))
                uses.Add(new(e.Id, $"Eigenes Feld „{f.Name}“", "gibt es nur bei deren Geräten", access.HasGlobal(Permissions.CustomFieldsManage) ? "/settings/fields" : null, Global: true));
        foreach (var package in await db.CheckPackages.AsNoTracking().Where(p => p.BranchesJson != null || p.ExceptionsJson != null).OrderBy(p => p.Name).ToListAsync(ct))
        {
            var conditions = package.Branches.Nodes.Where(n => n.Field is "rule" or "ruleName").ToList();
            var exceptions = AssignmentException.Parse(package.ExceptionsJson).Where(e => e.Kind == "rule").Select(e => e.Id).ToHashSet();
            foreach (var target in rules.Where(r => r.PilotOf is null))
            {
                var hits = conditions.Where(n => Refers(n, target)).ToList();
                var (exempt, loose) = (exceptions.Contains(target.Id), !exceptions.Contains(target.Id) && hits.All(IsLoose));
                if (hits.Count > 0 || exempt)
                    uses.Add(new(target.Id, $"Check-Paket „{package.Name}“", string.Join(", ", hits.Select(Describe).Distinct().Concat(exempt ? [ExceptionNote] : [])), access.HasGlobal(Permissions.ChecksView) ? $"/check-packages/{package.Id}" : null, Active: package.Enabled, Loose: loose, Global: !loose));
            }
        }
        return uses.ToLookup(u => u.Target);
    }

    /// <summary>Die andere Richtung: Zuweisungen, die diese in ihrem Filter verwendet. Hier stehen Name, Typ und Link der verwendeten.</summary>
    public async Task<IReadOnlyList<AssignmentUse>> UsedByAsync(Guid id, CancellationToken ct) => UsedBy(await db.AssignmentRules.AsNoTracking().ToListAsync(ct), id);

    internal static IReadOnlyList<AssignmentUse> UsedBy(IReadOnlyList<AssignmentRuleEntity> rules, Guid id)
        => References(rules).Where(u => u.Href == HrefOf(id))
            .Join(rules, u => u.Target, r => r.Id, (u, r) => u with { Name = r.Name, Href = HrefOf(r.Id), Type = r.Type, Active = r.Active })
            .OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private const string ExceptionNote = "nimmt deren Geräte aus";
    private static string HrefOf(Guid id) => $"/assignments/{id}";

    /// <summary>Zuweisungen, die andere über „Mitglied von Regel“ oder „Name der Zuweisung“ verwenden, nach Name sortiert.</summary>
    internal static IEnumerable<AssignmentUse> References(IReadOnlyList<AssignmentRuleEntity> rules)
    {
        foreach (var user in rules.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var conditions = AssignmentBranches.Of(user).Nodes.Where(n => n.Field is "rule" or "ruleName").ToList();
            var exceptions = AssignmentException.Parse(user.ExceptionsJson).Where(e => e.Kind == "rule").Select(e => e.Id).ToHashSet();
            if (conditions.Count + exceptions.Count == 0) continue;
            foreach (var target in rules.Where(r => r.PilotOf is null && r.Id != (user.PilotOf ?? user.Id)))
            {
                var hits = conditions.Where(n => Refers(n, target)).ToList();
                var exempt = exceptions.Contains(target.Id);
                if (hits.Count == 0 && !exempt) continue;
                yield return new(target.Id, user.Name, string.Join(", ", hits.Select(Describe).Distinct().Concat(exempt ? [ExceptionNote] : [])), HrefOf(user.PilotOf ?? user.Id), user.Type, user.Active, !exempt && hits.All(IsLoose));
            }
        }
    }

    private static bool Refers(FilterNode n, AssignmentRuleEntity target) => n.Field == "rule"
        ? Guid.TryParse(n.Value, out var id) && id == target.Id
        : IsLoose(n) || AssignmentEvaluator.Text(target.Name, AssignmentEvaluator.Positive(n.Cmp ?? "eq").Cmp, n.Value ?? "");

    /// <summary>„Name der Zuweisung ist (nicht) leer“ fragt nach irgendeiner anderen Zuweisung.</summary>
    private static bool IsLoose(FilterNode n) => n.Field == "ruleName" && n.Cmp is "empty" or "notempty";

    private static string Describe(FilterNode n)
    {
        var field = AssignmentFilter.Find(n.Field)!;
        var cmp = AssignmentFilter.FindOperator(field.Kind, n.Cmp ?? "eq")?.Label ?? n.Cmp;
        return n.Field == "rule" ? cmp! : IsLoose(n) ? $"{field.Label} {cmp}" : $"{field.Label} {cmp} „{n.Value}“";
    }
}
