using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Eine Stelle, die eine Zuweisung verwendet.</summary>
/// <param name="Target">Die verwendete Zuweisung.</param>
/// <param name="Note">Wie sie verwendet wird, zum Beispiel „ist nicht Mitglied von“.</param>
/// <param name="Href">Dorthin, wo sich das ändern lässt. null = dafür fehlt dem Benutzer das Recht.</param>
/// <param name="Type">Typ der verwendenden Zuweisung, null = eine Einstellung.</param>
/// <param name="Loose">Die Stelle meint keine bestimmte Zuweisung, hängt aber von allen ab. Das sperrt das Löschen nicht, wird dabei aber angezeigt.</param>
public sealed record AssignmentUse(Guid Target, string Name, string Note, string? Href, string? Type = null, bool Active = true, bool Loose = false);

/// <summary>
/// Wo Zuweisungen verwendet werden (ab 0.67.0): für die Seite der Zuweisung, die Liste und die Prüfung vor dem Löschen.
/// Was künftig Zuweisungen verwendet, etwa Check-Pakete, kommt in <see cref="LoadAsync"/> dazu.
/// </summary>
public sealed class AssignmentUsage(BastionDbContext db, AgentRollout rollout, InterfaceSettings interfaces, RemoteRules remoteRules, AdminPasswords.PasswordRules passwords, PackageRepositories packages, UserAccess userAccess)
{
    public async Task<ILookup<Guid, AssignmentUse>> LoadAsync(CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var settings = access.HasGlobal(Permissions.SettingsManage);
        List<AssignmentUse> uses = [.. References(await db.AssignmentRules.AsNoTracking().ToListAsync(ct))];
        uses.AddRange((rollout.Settings.Stages ?? []).Where(s => s.RuleId is not null)
            .Select(s => new AssignmentUse(s.RuleId!.Value, "Agent-Updates", s.Label, access.HasGlobal(Permissions.AgentsRelease) ? "/settings/agent-version" : null)));
        uses.AddRange(interfaces.Assignments
            .Select(a => new AssignmentUse(a.RuleId, "Agent-Oberfläche", a.Rule.Enabled ? "Agent-Fenster an" : "Agent-Fenster aus", settings ? "/settings/agent-interface" : null)));
        uses.AddRange(remoteRules.Assignments
            .Select(a => new AssignmentUse(a.RuleId, "Fernwartung", a.Rule.Summary, settings ? "/settings/remote" : null)));
        uses.AddRange(passwords.Assignments
            .Select(a => new AssignmentUse(a.RuleId, "Admin-Kennwörter", a.Rule.Summary, settings ? "/settings/admin-passwords" : null)));
        uses.AddRange(packages.All.SelectMany(r => r.Rules ?? [], (r, rule) => new AssignmentUse(rule, "Paketquelle", r.Name, access.HasGlobal(Permissions.AgentsRelease) ? "/settings/package-sources" : null)));
        return uses.ToLookup(u => u.Target);
    }

    /// <summary>Die andere Richtung: Zuweisungen, die diese in ihrem Filter verwendet. Hier stehen Name, Typ und Link der verwendeten.</summary>
    public async Task<IReadOnlyList<AssignmentUse>> UsedByAsync(Guid id, CancellationToken ct) => UsedBy(await db.AssignmentRules.AsNoTracking().ToListAsync(ct), id);

    internal static IReadOnlyList<AssignmentUse> UsedBy(IReadOnlyList<AssignmentRuleEntity> rules, Guid id)
        => References(rules).Where(u => u.Href == HrefOf(id))
            .Join(rules, u => u.Target, r => r.Id, (u, r) => u with { Name = r.Name, Href = HrefOf(r.Id), Type = r.Type, Active = r.Active })
            .OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static string HrefOf(Guid id) => $"/assignments/{id}";

    /// <summary>Zuweisungen, die andere über „Mitglied von Regel“ oder „Name der Zuweisung“ verwenden, nach Name sortiert.</summary>
    internal static IEnumerable<AssignmentUse> References(IReadOnlyList<AssignmentRuleEntity> rules)
    {
        foreach (var user in rules.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var conditions = AssignmentFilter.Parse(user.FilterJson).Descendants().Where(n => n.Field is "rule" or "ruleName").ToList();
            if (conditions.Count == 0) continue;
            foreach (var target in rules.Where(r => r.Id != user.Id))
            {
                var hits = conditions.Where(n => Refers(n, target)).ToList();
                if (hits.Count == 0) continue;
                yield return new(target.Id, user.Name, string.Join(", ", hits.Select(Describe).Distinct()), HrefOf(user.Id), user.Type, user.Active, hits.All(IsLoose));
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
