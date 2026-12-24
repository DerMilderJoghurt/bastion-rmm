using Bastion.Server.Data;
using Bastion.Server.RustDesk;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Bis 0.70.4 konnte die Fernwartung ihren Zugriff von RustDesk übernehmen, seit 0.71.0 ist es umgekehrt. War das eingeschaltet, wandern die Angaben von
/// RustDesk einmalig in die Regeln der Fernwartung, damit für jedes Gerät dasselbe gilt wie vorher.
/// </summary>
public static class RemoteAccessUpgrade
{
    internal const string OldKey = "remote.access.rustdesk";

    public static async Task RunAsync(BastionDbContext db, RemoteRules remote, RustDeskService rustDesk, CancellationToken ct)
    {
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == OldKey, ct) is not { } old) return;
        await using var change = await db.Database.BeginTransactionAsync(ct);
        if (old.Value == "1") await MoveAsync(db, remote, rustDesk, ct);
        db.Settings.Remove(old);
        await db.SaveChangesAsync(ct);
        await change.CommitAsync(ct);
    }

    private static async Task MoveAsync(BastionDbContext db, RemoteRules remote, RustDeskService rustDesk, CancellationToken ct)
    {
        var global = rustDesk.Global;
        await remote.SaveAsync(db, With(remote.Global, global), ct);
        foreach (var a in remote.Assignments.Where(a => !a.Rule.InheritAccess).ToList()) await remote.SaveAssignmentAsync(db, a.RuleId, With(a.Rule, global), ct);
        foreach (var c in await db.Customers.Where(c => c.RustDeskJson != null || c.RemoteRuleJson != null).ToListAsync(ct))
            c.RemoteRuleJson = ForCustomer(RemoteRule.Parse(c.RemoteRuleJson), RustDeskRule.Parse(c.RustDeskJson), global, remote.Global)?.ToJson();
        foreach (var s in await db.Sites.Include(s => s.Customer).Where(s => s.RemoteRuleJson != null).ToListAsync(ct))
            if (RemoteRule.Parse(s.RemoteRuleJson) is { InheritAccess: false } rule) s.RemoteRuleJson = With(rule, RustDeskRule.Parse(s.Customer?.RustDeskJson) ?? global).ToJson();
        await db.SaveChangesAsync(ct);

        // Was am Gerät selbst festgelegt war und was eine Zuweisung jetzt anders sagen würde, wird zur eigenen Regel des Geräts.
        var agents = await db.Agents.Include(a => a.Site!.Customer).ToListAsync(ct);
        var own = await db.RustDeskDevices.AsNoTracking().ToDictionaryAsync(r => r.AgentId, r => r.Access, ct);
        var now = await remote.ResolveAsync(db, agents, ct);
        foreach (var a in agents)
            if (ForDevice(a, now[a.Id].Rule, Before(rustDesk.RuleFor(a), a, own.GetValueOrDefault(a.Id))) is { } rule) a.RemoteRuleJson = rule.ToJson();
        await db.SaveChangesAsync(ct);
        await rustDesk.SaveAsync(db, global, sameAsRemote: true, ct);
    }

    private static RemoteRule With(RemoteRule rule, RustDeskRule from) => rule with { Access = from.Access, ServerAccess = from.ServerAccess };

    /// <summary>So galt es bis 0.70.4, auch wenn RustDesk selbst aus war.</summary>
    internal static string Before(RustDeskRule rule, AgentEntity agent, string? own) => (rule with { Enabled = true }).AccessFor(agent, own == RustDeskRule.Off ? null : own);

    /// <param name="standard">Der globale Standard der Fernwartung, von dort erbt der Kunde Wartezeit und Meldung.</param>
    internal static RemoteRule? ForCustomer(RemoteRule? rule, RustDeskRule? rustDesk, RustDeskRule global, RemoteRule standard)
    {
        if (rule is { InheritAccess: false }) return With(rule, rustDesk ?? global);
        if (rustDesk is null || (rustDesk.Access, rustDesk.ServerAccess) == (global.Access, global.ServerAccess)) return rule;
        return With(Take(rule, standard), rustDesk);
    }

    /// <returns>Die eigene Regel, die das Gerät dafür braucht, null = es gilt schon das Richtige.</returns>
    internal static RemoteRule? ForDevice(AgentEntity agent, RemoteRule now, string before)
        => now.AccessFor(agent) == before ? null : Take(RemoteRule.Parse(agent.RemoteRuleJson), now) with { Access = before, ServerAccess = before };

    private static RemoteRule Take(RemoteRule? rule, RemoteRule from)
        => (rule ?? from.AsNew()) with { InheritAccess = false, Access = from.Access, ServerAccess = from.ServerAccess, Seconds = from.Seconds, Timeout = from.Timeout, Nobody = from.Nobody, Notice = from.Notice };
}
