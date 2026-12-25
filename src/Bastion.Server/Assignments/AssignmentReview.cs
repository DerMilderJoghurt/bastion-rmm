using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Was eine Zuweisung bewirkt, auch bevor sie gespeichert ist (ab 0.70.2): Treffer, Änderungen, Widersprüche, wirkungslose Regeln und das Warum.</summary>
public sealed class AssignmentReview(BastionDbContext db, AssignmentActions actions, Checks.CheckService checks, UserAccess userAccess)
{
    /// <param name="Rules">Kennungen der zutreffenden Regeln, die oberste zuerst.</param>
    /// <param name="Change">new, gone, moved (andere Regeln) oder value (andere Einstellungen). null = bleibt gleich.</param>
    public sealed record Device(Guid Id, string Name, string? Customer, string? Site, string? Class, string Href, IReadOnlyList<Guid> Rules, bool Open, string? Change, Guid? CustomerId = null, Guid? SiteId = null);
    /// <param name="Dead">none = trifft kein Gerät, hidden = weiter oben ist überall schon alles festgelegt.</param>
    public sealed record RuleResult(Guid Id, int Count, string? Dead);
    /// <param name="Wins">Diese Zuweisung setzt sich durch.</param>
    public sealed record Conflict(string Kind, string Rule, string Other, string Href, bool Wins, string Reason, int Count, IReadOnlyList<string> Devices);
    public sealed record Result(int Matched, int Total, IReadOnlyList<Device> Devices, IReadOnlyList<RuleResult> Rules, IReadOnlyList<Conflict> Conflicts);

    public sealed record WhyRule(Guid Id, string Label, bool Applies, string Note, IReadOnlyList<FilterStep> Steps);
    /// <param name="Wins">Gilt am Ende wirklich.</param>
    public sealed record WhyAction(string Kind, string Summary, string Rule, bool Wins, string Note, string? Href);
    /// <param name="Exempt">Worunter das Gerät ausgenommen ist.</param>
    public sealed record Why(Guid Id, string Name, string Href, bool Active, int Priority, string Type, bool Applies, string Verdict, WhyExempt? Exempt, IReadOnlyList<WhyRule> Rules, IReadOnlyList<WhyAction> Actions);
    /// <param name="Global">Kommt aus den Einstellungen und gilt für alle Zuweisungen.</param>
    public sealed record WhyExempt(string Kind, Guid Id, string? Tag, string Name, string? Note, bool Global);
    /// <summary>Eine Zuweisung aus Sicht eines Kunden.</summary>
    /// <param name="Sites">Betroffene Geräte je Standort.</param>
    /// <param name="Exempt">Ausnahmen für diesen Kunden oder einen seiner Standorte.</param>
    public sealed record Place(Guid Id, string Name, string Type, bool Active, int Priority, int Count, IReadOnlyDictionary<Guid, int> Sites, IReadOnlyList<WhyExempt> Exempt);
    public sealed record GlobalChange(string Name, string Href, int Gone, int New);

    private sealed record Setup(List<AssignmentRuleEntity> Entities, ILookup<Guid, AssignmentActionState> Actions, IReadOnlyDictionary<Guid, string> Types, IReadOnlyList<AssignmentException> Globals, IReadOnlyDictionary<Guid, FieldLimit> Limits)
    {
        public AssignmentEvaluator Evaluator { get; } = new(Entities.ToDictionary(e => e.Id, RuleDefinition.From), Types, globals: Globals, limits: Limits);
        /// <summary>Je Gerät und Art, was gilt: höhere Priorität, dann Rang, dann Name, wie in <see cref="AssignmentPick"/>.</summary>
        public List<(AssignmentTarget Target, AssignmentActionState Action)> Order(AssignmentAction kind, DeviceFacts d, IEnumerable<AssignmentTarget> hits)
            => hits.Where(t => t.Active).SelectMany(t => Actions[t.Id].Where(a => a.Kind == kind.Key).Select(a => (Target: t, Action: a))).GroupBy(x => x.Target.Entity.Id).Select(g => g.MinBy(x => x.Target.Position))
                .OrderByDescending(x => x.Target.Priority).ThenBy(x => kind.Rank(x.Action.Json)).ThenBy(x => x.Target.Entity.Name, StringComparer.Ordinal).ToList();
    }

    private async Task<Setup> LoadAsync(CancellationToken ct) => new(await db.AssignmentRules.AsNoTracking().ToListAsync(ct), actions.All(), await AssignmentLoader.CustomTypesAsync(db, ct), await GlobalExceptions.LoadAsync(db, ct), await AssignmentLoader.LimitsAsync(db, ct));

    /// <summary>Der Zustand, als wäre <paramref name="state"/> schon gespeichert und keine Testphase mehr offen.</summary>
    private static Setup With(Setup now, Guid id, AssignmentState state)
    {
        var own = AssignmentStore.Apply(new() { Id = id }, state);
        var dropped = now.Entities.Where(e => e.Id == id || e.PilotOf == id).SelectMany(AssignmentTargets.Of).Select(t => t.Id).ToHashSet();
        var kept = now.Actions.SelectMany(g => g).Where(a => !dropped.Contains(a.Target));
        var added = state.Targets().SelectMany(t => t.Actions.Select(a => new AssignmentActionState(t.Id, a.Key, a.Value.Json, a.Value.Summary ?? "")));
        return new([.. now.Entities.Where(e => e.Id != id && e.PilotOf != id), own], kept.Concat(added).ToLookup(a => a.Target), now.Types, now.Globals, now.Limits);
    }

    private async Task<List<DeviceFacts>> DevicesAsync(IEnumerable<AssignmentRuleEntity> entities, CancellationToken ct, Guid? only = null)
    {
        var access = await userAccess.GetAsync(ct);
        if (!access.HasAny(Permissions.DevicesView)) return [];
        var fields = AssignmentLoader.UsedFields(entities);
        var devices = await AssignmentLoader.DevicesAsync(db, UserAccess.FilterDevices(db.Agents, access, Permissions.DevicesView).Where(a => only == null || a.Id == only), fields, ct);
        devices.AddRange(await AssignmentLoader.NetworkAsync(db, NetworkDeviceService.Filter(db.NetworkDevices, access).Where(d => only == null || d.Id == only), fields, ct));
        return devices;
    }

    /// <summary>Betroffene Geräte: Eine Regel trifft zu, oder „Sonst“ gilt und löst dort etwas aus. In der Testphase zählt je Gerät die Fassung, die dort gilt.</summary>
    private static IEnumerable<(Guid Rule, DeviceFacts Device)> Affected(Setup setup, IReadOnlyList<DeviceFacts> devices, Guid? only = null)
        => from rule in setup.Entities.Where(e => only is null || e.Id == only || e.PilotOf == only)
           let targets = AssignmentTargets.Of(rule).Where(t => !t.IsElse || setup.Actions[t.Id].Any()).ToList()
           from d in devices where targets.Any(t => setup.Evaluator.Matches(t, d)) select (rule.PilotOf ?? rule.Id, d);

    /// <summary>Anzahl betroffener Geräte je Zuweisung, alle in einem Durchgang.</summary>
    public async Task<IReadOnlyDictionary<Guid, int>> CountsAsync(CancellationToken ct)
    {
        var setup = await LoadAsync(ct);
        return Affected(setup, await DevicesAsync(setup.Entities, ct)).GroupBy(x => x.Rule).ToDictionary(g => g.Key, g => g.Count());
    }

    public async Task<IReadOnlyList<Device>> DevicesOfAsync(Guid id, CancellationToken ct)
    {
        var setup = await LoadAsync(ct);
        return [.. Affected(setup, await DevicesAsync(setup.Entities, ct), id).Select(x => x.Device).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => new Device(d.Id, d.Name, d.Customer, d.Site, string.Join(", ", d.Classes), HrefOf(d), [], false, null, d.CustomerId, d.SiteId))];
    }

    /// <summary>Alle Zuweisungen, die Geräte des Kunden treffen oder ihn ausnehmen.</summary>
    public async Task<IReadOnlyList<Place>> ForCustomerAsync(Guid customer, IReadOnlyCollection<Guid> sites, Guid? site, CancellationToken ct)
    {
        var setup = await LoadAsync(ct);
        var hits = Affected(setup, [.. (await DevicesAsync(setup.Entities, ct)).Where(d => d.CustomerId == customer && (site is null || d.SiteId == site))]).ToLookup(x => x.Rule, x => x.Device);
        var words = await AssignmentWords.LoadAsync(db, ct);
        return [.. setup.Entities.Where(e => e.PilotOf is null).Select(e => new Place(e.Id, e.Name, e.Type, e.Active, e.Priority, hits[e.Id].Count(), hits[e.Id].Where(d => d.SiteId is not null).GroupBy(d => d.SiteId!.Value).ToDictionary(g => g.Key, g => g.Count()),
                [.. AssignmentException.Parse(e.ExceptionsJson).Concat(e.SkipGlobals ? [] : setup.Globals.Where(g => g.InRules)).Where(x => x.Kind == "customer" && x.Id == customer || x.Kind == "site" && (site is null ? sites.Contains(x.Id) : x.Id == site)).Select(x => ExemptOf(x, words))]))
            .Where(p => p.Count > 0 || p.Exempt.Count > 0).OrderByDescending(p => p.Active).ThenByDescending(p => p.Priority).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static WhyExempt ExemptOf(AssignmentException e, AssignmentWords words) => new(e.Kind, e.Id, e.Tag, words.NameOf(e), string.IsNullOrEmpty(e.Note) ? null : e.Note, e.Global);

    /// <summary>Was andere globale Ausnahmen änderten: wie viele Geräte und welche Zuweisungen und Check-Pakete.</summary>
    public async Task<(int Devices, IReadOnlyList<GlobalChange> Rules)> PreviewGlobalsAsync(IReadOnlyList<AssignmentException> next, CancellationToken ct)
    {
        var now = await LoadAsync(ct);
        var devices = await DevicesAsync(now.Entities, ct);
        HashSet<(Guid Rule, Guid Device)> Hits(Setup s) => [.. Affected(s, devices).Select(x => (x.Rule, x.Device.Id))];
        var (before, after) = (Hits(now), Hits(new(now.Entities, now.Actions, now.Types, next, now.Limits)));
        var packages = checks.Packages.Where(p => p.Enabled).ToList();
        async Task PlacesAsync(HashSet<(Guid Rule, Guid Device)> into, IReadOnlyList<AssignmentException>? globals)
            => into.UnionWith((await checks.PlaceAsync(db, db.Agents.Where(a => a.RemovalRequestedUtc == null), packages, ct, globals)).SelectMany(d => d.Value.Select(p => (p.Package.Id, d.Key))));
        await PlacesAsync(before, null);
        await PlacesAsync(after, next);
        var gone = before.Except(after).ToLookup(x => x.Rule);
        var added = after.Except(before).ToLookup(x => x.Rule);
        return (gone.Concat(added).SelectMany(g => g).Select(x => x.Device).Distinct().Count(), [.. now.Entities.Where(e => e.PilotOf is null && gone[e.Id].Any() | added[e.Id].Any()).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => new GlobalChange(e.Name, $"/assignments/{e.Id}", gone[e.Id].Count(), added[e.Id].Count())),
            .. packages.Where(p => gone[p.Id].Any() | added[p.Id].Any()).Select(p => new GlobalChange($"Check-Paket „{p.Name}“", $"/check-packages/{p.Id}", gone[p.Id].Count(), added[p.Id].Count()))]);
    }

    private static string HrefOf(DeviceFacts d) => d.Category is null ? $"/devices/{d.Id}" : NetworkDeviceLink.HrefOf(d.Id);

    public async Task<Result> PreviewAsync(Guid id, AssignmentState state, CancellationToken ct)
    {
        var now = await LoadAsync(ct);
        var next = With(now, id, state);
        var devices = await DevicesAsync(now.Entities.Concat(next.Entities), ct);
        var entity = next.Entities[^1];
        var definition = RuleDefinition.From(entity);
        var targets = AssignmentTargets.Of(entity).ToList();
        var others = AssignmentTargets.Of(next.Entities.Where(e => e.Id != id && e.Active)).Where(t => next.Actions[t.Id].Any()).ToList();
        // In einer Testphase tragen die Regeln der neuen Fassung andere Kennungen.
        var pilot = now.Entities.FirstOrDefault(e => e.PilotOf == id) is { } p ? AssignmentPilot.Of(p)?.Ids : null;
        var before = AssignmentTargets.Of(now.Entities.Where(e => e.Id == id || e.PilotOf == id)).ToList();
        Guid Real(Guid x) => pilot?.GetValueOrDefault(x, x) ?? x;
        // Eine ausgeschaltete Zuweisung wirkt nicht, beim Einschalten kommen alle Geräte dazu.
        var wasActive = now.Entities.First(e => e.Id == id).Active;

        List<Device> list = [];
        var counts = targets.ToDictionary(t => t.Id, _ => 0);
        var useful = targets.ToDictionary(t => t.Id, t => !next.Actions[t.Id].Any(a => actions.Find(a.Kind)?.Adds == false));
        Dictionary<(string Kind, Guid Rule, Guid Other), (AssignmentTarget Mine, AssignmentTarget Theirs, bool Wins, List<string> Devices)> conflicts = [];
        foreach (var d in devices)
        {
            var hits = targets.Where(t => next.Evaluator.Matches(t, d)).ToList();
            var open = next.Evaluator.Undecided(definition, d);
            var old = before.Where(t => now.Evaluator.Matches(t, d)).ToList();
            foreach (var hit in hits) counts[hit.Id]++;
            // „Sonst“ ohne „Dann“ löst nichts aus.
            hits.RemoveAll(h => h.IsElse && !next.Actions[h.Id].Any());
            old.RemoveAll(h => h.IsElse && !now.Actions[h.Id].Any());
            var change = (wasActive ? old.Count > 0 : false, state.Active && hits.Count > 0) switch
            {
                (false, true) => "new", (true, false) => "gone", (false, false) => null,
                _ => !old.Select(o => Real(o.Id)).SequenceEqual(hits.Select(h => h.Id)) ? "moved" : Values(now, old) != Values(next, hits) ? "value" : null,
            };
            if (hits.Count > 0 || open || change is not null)
                list.Add(new(d.Id, d.Name, d.Customer, d.Site, string.Join(", ", d.Classes), HrefOf(d), [.. hits.Select(h => h.Id)], open, change));
            // Netzwerkgeräte bekommen keine Einstellungen für den Agent.
            if (hits.Count == 0 || d.Category is not null) continue;
            var rest = others.Where(t => next.Evaluator.Matches(t, d)).ToList();
            foreach (var kind in actions.Kinds.Where(k => !k.Adds))
            {
                if (hits.FirstOrDefault(h => next.Actions[h.Id].Any(a => a.Kind == kind.Key)) is not { } mine) continue;
                useful[mine.Id] = true;
                if (!state.Active) continue;
                var order = next.Order(kind, d, [mine, .. rest]);
                var own = order.First(o => o.Target.Id == mine.Id);
                foreach (var other in order.Where(o => o.Target.Id != mine.Id && o.Action.Json != own.Action.Json))
                {
                    // Zwei andere, die sich untereinander widersprechen, gehen diese Zuweisung nichts an.
                    var wins = order.IndexOf(own) < order.IndexOf(other);
                    if (!conflicts.TryGetValue((kind.Key, mine.Id, other.Target.Id), out var conflict)) conflicts[(kind.Key, mine.Id, other.Target.Id)] = conflict = (mine, other.Target, wins, []);
                    conflict.Devices.Add(d.Name);
                }
            }
        }
        string Values(Setup setup, List<AssignmentTarget> hits) => string.Join('\n', actions.Kinds.Select(k => string.Join('|', (k.Adds ? hits : hits.Where(h => setup.Actions[h.Id].Any(a => a.Kind == k.Key)).Take(1)).SelectMany(h => setup.Actions[h.Id]).Where(a => a.Kind == k.Key).Select(a => a.Json))));
        return new(list.Count(d => d.Rules.Count > 0), devices.Count, [.. list.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)],
            [.. targets.Select(t => new RuleResult(t.Id, counts[t.Id], !Counts(state, t.Id) ? null : counts[t.Id] == 0 ? "none" : !useful[t.Id] ? "hidden" : null))],
            [.. conflicts.Select(c => new Conflict(actions.Find(c.Key.Kind)!.Label, c.Value.Mine.Label, c.Value.Theirs.Name, c.Value.Theirs.Href, c.Value.Wins, Reason(c.Value.Mine, c.Value.Theirs, c.Value.Wins), c.Value.Devices.Count, [.. c.Value.Devices.Order(StringComparer.OrdinalIgnoreCase).Take(5)]))]);
    }

    private static bool Counts(AssignmentState state, Guid id) => state.Rules!.FirstOrDefault(r => r.Id == id) is not { } rule || !rule.Off && !(rule.Until < AssignmentBranches.Today);

    private static string Reason(AssignmentTarget mine, AssignmentTarget other, bool wins)
    {
        var (first, second) = wins ? (mine, other) : (other, mine);
        return first.Priority != second.Priority ? $"höhere Priorität, {first.Priority} statt {second.Priority}" : "gleiche Priorität, da gilt die strengere Einstellung und sonst der Name im Alphabet";
    }

    /// <summary>Warum gilt eine Zuweisung an diesem Gerät, oder warum nicht? Mit <paramref name="state"/> für den Stand im Editor.</summary>
    public async Task<Why?> WhyAsync(Guid id, AssignmentState state, Guid device, CancellationToken ct)
    {
        var setup = With(await LoadAsync(ct), id, state);
        if ((await DevicesAsync(setup.Entities, ct, device)).FirstOrDefault() is not { } d) return null;
        return Explain(setup, setup.Entities[^1], d, await AssignmentWords.LoadAsync(db, ct), await actions.OnDeviceAsync(db, d.Id, ct));
    }

    /// <summary>Alle Zuweisungen für ein Gerät, die zutreffenden zuerst.</summary>
    public async Task<(DeviceFacts Device, IReadOnlyList<Why> List, IReadOnlyDictionary<Guid, (int Site, int Customer)> Counts)?> ForDeviceAsync(Guid device, CancellationToken ct)
    {
        var setup = await LoadAsync(ct);
        var devices = await DevicesAsync(setup.Entities, ct);
        if (devices.FirstOrDefault(x => x.Id == device) is not { } d) return null;
        // „Ausnehmen“ zeigt, wie viele Geräte es beim Standort oder Kunden wären.
        var counts = d.CustomerId is null ? [] : Affected(setup, [.. devices.Where(x => x.CustomerId == d.CustomerId)]).GroupBy(x => x.Rule).ToDictionary(g => g.Key, g => (g.Count(x => x.Device.SiteId == d.SiteId), g.Count()));
        var words = await AssignmentWords.LoadAsync(db, ct);
        var own = await actions.OnDeviceAsync(db, d.Id, ct);
        // Von einer Zuweisung in der Testphase nur die Fassung, die für dieses Gerät zählt.
        return (d, [.. setup.Entities.Where(e => e.PilotDevices.Contains(d.Id) == e.PilotOf is not null).Select(e => Explain(setup, e, d, words, own))
            .OrderByDescending(w => w.Applies && w.Active).ThenByDescending(w => w.Active).ThenByDescending(w => w.Priority).ThenBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase)], counts);
    }

    /// <summary>Wie viele aktive Zuweisungen betreffen das Gerät? Für die Zahl im Reiter.</summary>
    public async Task<int> CountForDeviceAsync(Guid device, CancellationToken ct)
    {
        var setup = await LoadAsync(ct);
        return Affected(setup, await DevicesAsync(setup.Entities, ct, device)).Select(x => x.Rule).Distinct().Count(id => setup.Entities.First(e => e.Id == id).Active);
    }

    private Why Explain(Setup setup, AssignmentRuleEntity rule, DeviceFacts d, AssignmentWords words, IReadOnlySet<string> onDevice)
    {
        var root = rule.PilotOf ?? rule.Id;
        var definition = RuleDefinition.From(rule);
        var branches = AssignmentBranches.Of(rule);
        var today = AssignmentBranches.Today;
        var exception = setup.Evaluator.Exempt(definition, d);
        var inside = setup.Evaluator.InScope(definition, d);
        var targets = AssignmentTargets.Of(rule).ToList();
        var hits = targets.Where(t => setup.Evaluator.Matches(t, d)).ToList();
        // Der Editor zeigt die Testfassung mit den Kennungen der Zuweisung.
        var pilot = AssignmentPilot.Of(rule)?.Ids;
        Guid Real(Guid id) => pilot?.GetValueOrDefault(id, id) ?? id;
        List<WhyRule> rules = [];
        foreach (var (branch, i) in branches.Rules.Select((b, i) => (b, i)))
        {
            var steps = setup.Evaluator.Explain(branch.Filter, d, words, root);
            var applies = hits.Any(h => h.Id == branch.Id);
            rules.Add(new(Real(branch.Id), branches.LabelOf(i), applies, branch.Off ? "ausgeschaltet" : branch.Expired(today) ? $"abgelaufen am {branch.Until:dd.MM.yyyy}" : applies ? "trifft zu" : !inside ? "zählt hier nicht" : steps.Open ? "noch keine Daten" : "trifft nicht zu",
                steps.Items is { Count: > 0 } items ? items : [new(true, "Keine Bedingungen, gilt für alle Geräte", null, null)]));
        }
        if (branches.Else is { } other) rules.Add(new(Real(other), "Sonst", hits.Any(h => h.IsElse), hits.Any(h => h.IsElse) ? "gilt, weil keine Regel zutrifft" : !inside ? "zählt hier nicht" : hits.Count > 0 ? "nicht nötig" : "wartet auf Daten vom Gerät", []));

        var verdict = exception is not null ? $"{(exception.Global ? "Global ausgenommen" : "Ausgenommen")}{(exception.Kind == "device" ? "" : $" über {words.NameOf(exception)}")}{(string.IsNullOrEmpty(exception.Note) ? "" : $": {exception.Note}")}"
            : !AssignmentEvaluator.InPlace(definition, d) ? $"Gilt nicht für {(d.Customer is null ? "Geräte ohne Kunden" : d.SiteId is not null && rule.CustomerIds.Contains(d.CustomerId ?? Guid.Empty) ? $"den Standort „{d.Site}“" : $"den Kunden „{d.Customer}“")}"
            : hits.Count > 0 ? $"{string.Join(", ", hits.Select(h => h.IsElse ? "Sonst" : h.Label.Length > 0 ? h.Label : "Die Bedingungen"))} {(hits.Count == 1 && !(hits[0].Label.Length == 0) ? "trifft zu" : "treffen zu")}"
            : setup.Evaluator.Undecided(definition, d) ? "Noch keine Daten, das Gerät wurde noch nicht inventarisiert" : "Keine Regel trifft zu";

        List<WhyAction> results = [];
        if (d.Category is null)
        {
            var all = AssignmentTargets.Of(setup.Entities.Where(e => e.Active || e.Id == rule.Id)).Where(t => setup.Actions[t.Id].Any() && setup.Evaluator.Matches(t, d)).ToList();
            foreach (var kind in actions.Kinds)
            {
                var mine = hits.SelectMany(h => setup.Actions[h.Id].Where(a => a.Kind == kind.Key).Select(a => (Target: h, Action: a))).ToList();
                for (var i = 0; i < mine.Count; i++)
                {
                    var label = mine[i].Target.Label;
                    if (kind.Adds) { results.Add(new(kind.Label, mine[i].Action.Summary, label, rule.Active, rule.Active ? "" : "Die Zuweisung ist inaktiv", null)); continue; }
                    if (i > 0) { results.Add(new(kind.Label, mine[i].Action.Summary, label, false, $"{mine[0].Target.Label} steht weiter oben und geht vor", null)); continue; }
                    var top = setup.Order(kind, d, all).FirstOrDefault().Target;
                    results.Add(!rule.Active ? new(kind.Label, mine[i].Action.Summary, label, false, "Die Zuweisung ist inaktiv", null)
                        : onDevice.Contains(kind.Key) ? new(kind.Label, mine[i].Action.Summary, label, false, "Am Gerät selbst ist etwas Eigenes festgelegt, das geht vor", null)
                        : top is null || top.Entity.Id == rule.Id ? new(kind.Label, mine[i].Action.Summary, label, true, "", null)
                        : new(kind.Label, mine[i].Action.Summary, label, false, $"„{top.Name}“ geht vor ({Reason(targets.First(t => t.Id == mine[0].Target.Id), top, false)})", top.Href));
                }
            }
        }
        return new(root, rule.Name + (rule.PilotOf is null ? "" : " (Testphase)"), $"/assignments/{root}", rule.Active, rule.Priority, rule.Type, hits.Count > 0, verdict, exception is null ? null : ExemptOf(exception, words), rules, results);
    }
}
