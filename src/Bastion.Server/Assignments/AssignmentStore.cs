using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Assignments;

/// <summary>Stand des Editors (ab 0.70.2): die Zuweisung mit allem, was ihre Regeln auslösen. So gehen auch Verlauf und Testphase damit um.</summary>
public sealed record AssignmentState(string? Name, int Priority, string? Type, bool Active, bool AllCustomers, List<Guid>? CustomerIds, List<Guid>? SiteIds,
    List<AssignmentState.Rule>? Rules, AssignmentState.Other? Else = null, List<AssignmentException>? Exceptions = null, List<string>? Tags = null, bool SkipGlobals = false, List<string>? InheritedTags = null, DateTimeOffset? Ends = null)
{
    /// <param name="Summary">Nur zum Anzeigen, zählt beim Speichern nicht.</param>
    public sealed record Action(string Json, string? Summary = null);
    public sealed record Rule(Guid Id, string? Name, FilterNode? Filter, bool Off = false, DateOnly? Until = null, Dictionary<string, Action>? Actions = null);
    public sealed record Other(Guid Id, Dictionary<string, Action>? Actions = null);

    public static readonly JsonSerializerOptions Options = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static AssignmentState? Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<AssignmentState>(json, Options); }
        catch (JsonException) { return null; }
    }
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>Alle Regeln und „Sonst“ mit ihren Aktionen.</summary>
    public IEnumerable<(Guid Id, Dictionary<string, Action> Actions)> Targets()
        => (Rules ?? []).Select(r => (r.Id, r.Actions ?? [])).Concat(Else is null ? [] : [(Else.Id, Else.Actions ?? [])]);

    /// <summary>Dieselbe Zuweisung mit anderen Kennungen für Regeln und „Sonst“.</summary>
    public AssignmentState WithIds(Func<Guid, Guid> id) => this with { Rules = Rules?.Select(r => r with { Id = id(r.Id) }).ToList(), Else = Else is null ? null : Else with { Id = id(Else.Id) } };
}

/// <summary>Testphase einer Änderung: Die neue Fassung gilt erst auf den Testgeräten und nach <paramref name="Days"/> Tagen überall.</summary>
/// <param name="Ids">Kennung der Regel in der neuen Fassung → Kennung, die sie danach in der Zuweisung bekommt.</param>
public sealed record AssignmentPilot(DateTimeOffset StartUtc, int Days, string By, Dictionary<Guid, Guid> Ids)
{
    public const int MaxDays = 90;
    [JsonIgnore] public DateTimeOffset EndUtc => StartUtc.AddDays(Days);
    public static AssignmentPilot? Of(AssignmentRuleEntity rule) => rule.PilotJson is null ? null : JsonSerializer.Deserialize<AssignmentPilot>(rule.PilotJson, JsonSerializerOptions.Web);
}

/// <summary>Liest, prüft und speichert Zuweisungen samt „Dann“, Verlauf und Testphase (ab 0.70.2).</summary>
public sealed class AssignmentStore(BastionDbContext db, AssignmentActions actions, AuditLog audit, TimeProvider time, ConditionGuard guard)
{
    public const int KeepVersions = 50;

    // ---- Lesen ----
    public AssignmentState Read(AssignmentRuleEntity rule) => Read(rule, actions.All());

    private static AssignmentState Read(AssignmentRuleEntity rule, ILookup<Guid, AssignmentActionState> all)
    {
        Dictionary<string, AssignmentState.Action>? Of(Guid id) => all[id].Any() ? all[id].ToDictionary(a => a.Kind, a => new AssignmentState.Action(a.Json, a.Summary)) : null;
        var branches = AssignmentBranches.Of(rule);
        return new(rule.Name, rule.Priority, rule.Type, rule.Active, rule.AllCustomers, rule.CustomerIds, rule.SiteIds,
            [.. branches.Rules.Select(r => new AssignmentState.Rule(r.Id, r.Name, r.Filter, r.Off, r.Until, Of(r.Id)))], branches.Else is { } other ? new(other, Of(other)) : null,
            AssignmentException.Parse(rule.ExceptionsJson), rule.Tags, rule.SkipGlobals, rule.InheritedTags, rule.EndsUtc);
    }

    /// <summary>Läuft gerade eine Testphase, zeigt der Editor die neue Fassung.</summary>
    public async Task<(AssignmentState State, AssignmentRuleEntity? Pilot)> CurrentAsync(AssignmentRuleEntity rule, CancellationToken ct)
        => await PilotAsync(rule.Id, ct) is { } pilot ? (ReadPilot(pilot), pilot) : (Read(rule), null);

    private AssignmentState ReadPilot(AssignmentRuleEntity pilot) => AssignmentPilot.Of(pilot) is { } info ? Read(pilot).WithIds(id => info.Ids.GetValueOrDefault(id, id)) : Read(pilot);
    public Task<AssignmentRuleEntity?> PilotAsync(Guid rule, CancellationToken ct) => db.AssignmentRules.FirstOrDefaultAsync(r => r.PilotOf == rule, ct);

    // ---- Prüfen ----
    /// <summary>Bereinigt den Stand aus dem Browser oder nennt das Problem in Worten.</summary>
    public async Task<(AssignmentState? State, string? Problem)> CheckAsync(Guid id, AssignmentState? input, string by, CancellationToken ct, IReadOnlyCollection<Guid>? coming = null)
    {
        if (input is null) return (null, "Die Angaben sind unvollständig. Bitte die Seite neu laden.");
        var name = Validation.Clean(input.Name, 200);
        if (name.Length == 0) return (null, "Bitte einen Namen angeben.");
        if (input.Priority is < 0 or > 1000) return (null, "Die Priorität muss zwischen 0 und 1000 liegen.");
        var customers = (input.CustomerIds ?? []).Distinct().Take(500).ToList();
        customers = input.AllCustomers ? [] : await db.Customers.Where(c => customers.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        if (!input.AllCustomers && customers.Count == 0) return (null, "Bitte mindestens einen Kunden wählen oder „Für alle Kunden“ einschalten.");
        var sites = customers.Count != 1 ? [] : (input.SiteIds ?? []).Distinct().Take(500).ToList();
        if (sites.Count > 0) { var only = customers[0]; sites = await db.Sites.Where(s => s.CustomerId == only && sites.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct); }
        if (input.Rules is not { Count: > 0 }) return (null, "Eine Zuweisung braucht mindestens eine Regel.");
        if (input.Rules.Count > AssignmentBranches.Max) return (null, $"Höchstens {AssignmentBranches.Max} Regeln je Zuweisung.");

        // Kennungen sind eindeutig, auch über alle Zuweisungen hinweg.
        var taken = (await AssignmentTargets.LoadAsync(db, ct)).Where(t => (t.Entity.PilotOf ?? t.Entity.Id) != id).Select(t => t.Id).ToHashSet();
        Guid Own(Guid wanted)
        {
            var result = wanted == Guid.Empty || taken.Contains(wanted) ? Guid.CreateVersion7() : wanted;
            taken.Add(result);
            return result;
        }
        string? problem = null;
        Dictionary<string, AssignmentState.Action>? Actions(Dictionary<string, AssignmentState.Action>? list, string label)
        {
            if (list is not { Count: > 0 }) return null;
            Dictionary<string, AssignmentState.Action> clean = [];
            foreach (var (key, action) in list)
            {
                if (actions.Find(key) is not { } kind) continue;
                if (kind.Summary(action.Json) is { } summary) clean[key] = new(action.Json, summary);
                else problem ??= $"{label}: Die Angaben zu „{kind.Label}“ sind unvollständig.";
            }
            return clean;
        }
        var types = await AssignmentLoader.CustomTypesAsync(db, ct);
        List<AssignmentState.Rule> rules = [];
        foreach (var (rule, i) in input.Rules.Select((r, i) => (r, i)))
        {
            var label = Validation.Clean(rule.Name, 100) is { Length: > 0 } own ? own : $"Regel {i + 1}";
            FilterNode filter;
            try { filter = AssignmentFilter.Sanitize(rule.Filter, types); }
            catch (ArgumentException e) { return (null, input.Rules.Count == 1 ? e.Message : $"{label}: {e.Message}"); }
            if (filter.Descendants().Any(n => n.Field == "rule" && n.Value == id.ToString())) return (null, "Eine Zuweisung kann nicht Mitglied von sich selbst sein.");
            rules.Add(new(Own(rule.Id), Validation.Clean(rule.Name, 100) is { Length: > 0 } n ? n : null, filter, rule.Off, rule.Until, Actions(rule.Actions, label)));
        }
        if (input is { Active: true, Ends: { } end } && end <= time.GetUtcNow()) return (null, "Das Ende der Zuweisung liegt schon in der Vergangenheit.");
        if (await guard.ProblemAsync(rules.SelectMany(r => r.Filter!.Descendants()), await guard.OfAssignmentAsync(id, ct), ct) is { } denied) return (null, denied);
        var other = input.Else is null ? null : new AssignmentState.Other(Own(input.Else.Id), Actions(input.Else.Actions, "Sonst"));
        if (problem is not null) return (null, problem);
        var exceptions = await CleanAsync(input.Exceptions, by, ct, coming);
        if (exceptions.Any(e => e.Kind == "rule" && e.Id == id)) return (null, "Eine Zuweisung kann nicht ihre eigene Ausnahme sein.");
        if (await RingAsync(id, rules, exceptions, ct) is { } ring) return (null, ring);
        List<string> CleanTags(IEnumerable<string>? list) => (list ?? []).Select(x => Validation.Clean(x, 40)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();
        var tags = CleanTags(input.Tags);
        List<string> passing = [.. TagBox.Match(tags, CleanTags(input.InheritedTags))];
        return (new(name, input.Priority, input.Type is { } t && AssignmentFilter.Types.ContainsKey(t) ? t : "all", input.Active, input.AllCustomers, customers, sites, rules, other, exceptions, tags, input.SkipGlobals, passing, input.Ends?.ToUniversalTime()), null);
    }

    /// <summary>Bereinigt Ausnahmen aus dem Browser. Wer und wann bleiben stehen, neue bekommen beides.</summary>
    /// <param name="coming">Zuweisungen, die gleich erst angelegt werden, zum Beispiel aus derselben Datei.</param>
    public async Task<List<AssignmentException>> CleanAsync(IEnumerable<AssignmentException>? input, string by, CancellationToken ct, IReadOnlyCollection<Guid>? coming = null, bool global = false)
    {
        List<AssignmentException> list = [.. (input ?? []).Where(e => AssignmentException.Kinds.Contains(e.Kind)).DistinctBy(e => e.Key).Take(AssignmentException.Max).Select(e =>
            e with { Id = e.Kind == "tag" ? Guid.Empty : e.Id, Tag = e.Kind == "tag" ? Validation.Clean(e.Tag, 40) : null, ForRules = global && !e.InRules ? false : null, ForPackages = global && !e.InPackages ? false : null, Note = Validation.Clean(e.Note, AssignmentException.MaxNote), By = e.By is { Length: > 0 } ? Validation.Clean(e.By, 64) : by, At = e.At ?? time.GetUtcNow() })];
        var there = (await AssignmentException.ExistingAsync(db, list, ct)).Select(e => e.Key).ToHashSet();
        return [.. list.Where(e => there.Contains(e.Key) || e.Kind == "rule" && coming?.Contains(e.Id) == true)];
    }

    /// <summary>Nimmt A die Geräte von B aus und hängt B selbst wieder von A ab, lässt sich beides nicht ausrechnen.</summary>
    private async Task<string?> RingAsync(Guid id, List<AssignmentState.Rule> rules, List<AssignmentException> exceptions, CancellationToken ct)
    {
        static IEnumerable<(Guid Id, bool Exception)> Links(IEnumerable<FilterNode> nodes, IEnumerable<AssignmentException> list)
            => nodes.Where(n => n.Field == "rule").Select(n => (Guid.TryParse(n.Value, out var g) ? g : Guid.Empty, false)).Concat(list.Where(e => e.Kind == "rule").Select(e => (e.Id, true)));
        var all = await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).ToListAsync(ct);
        var links = all.ToDictionary(r => r.Id, r => Links(AssignmentBranches.Of(r).Nodes, AssignmentException.Parse(r.ExceptionsJson)).ToList());
        links[id] = Links(rules.SelectMany(r => r.Filter!.Descendants()), exceptions).ToList();
        HashSet<(Guid, bool)> seen = [];
        string? Walk(Guid at, bool exception, List<string> path)
        {
            foreach (var (next, own) in links.GetValueOrDefault(at) ?? [])
            {
                if (next == id) { if (exception || own) return string.Join(" → ", path); continue; }
                if (!seen.Add((next, exception || own)) || all.FirstOrDefault(r => r.Id == next) is not { } rule) continue;
                if (Walk(next, exception || own, [.. path, $"„{rule.Name}“"]) is { } found) return found;
            }
            return null;
        }
        return Walk(id, false, ["diese Zuweisung"]) is { } ring ? $"Die Ausnahme geht im Kreis: {ring} → diese Zuweisung. Bitte an einer Stelle auflösen." : null;
    }

    /// <summary>Schreibt den Stand in die Zuweisung, ohne ihn zu speichern. Die Aktionen gehören nicht dazu.</summary>
    public static AssignmentRuleEntity Apply(AssignmentRuleEntity rule, AssignmentState state)
    {
        (rule.Name, rule.Priority, rule.Type, rule.Active, rule.AllCustomers) = (state.Name ?? "", state.Priority, state.Type ?? "all", state.Active, state.AllCustomers);
        rule.EndsUtc = state.Ends;
        rule.CustomerIds = [.. state.CustomerIds ?? []];
        rule.SiteIds = [.. state.SiteIds ?? []];
        new AssignmentBranches([.. (state.Rules ?? []).Select(r => new AssignmentBranch(r.Id, r.Name, r.Filter ?? FilterNode.EmptyGroup(), r.Off, r.Until))], state.Else?.Id).Store(rule);
        rule.ExceptionsJson = AssignmentException.Serialize(state.Exceptions ?? []);
        rule.Tags = [.. state.Tags ?? []];
        rule.InheritedTags = [.. state.InheritedTags ?? []];
        rule.SkipGlobals = state.SkipGlobals;
        return rule;
    }

    // ---- Speichern ----
    /// <summary>Was sich an den Aktionen ändert: je Art die Ziele mit ihrem neuen Inhalt, null = entfernen.</summary>
    private Dictionary<AssignmentAction, Dictionary<Guid, string?>> Changes(IEnumerable<Guid> old, IEnumerable<(Guid Id, Dictionary<string, AssignmentState.Action> Actions)> next)
    {
        var now = actions.All();
        var wanted = next.ToDictionary(t => t.Id, t => t.Actions);
        Dictionary<AssignmentAction, Dictionary<Guid, string?>> result = [];
        foreach (var kind in actions.Kinds)
        {
            Dictionary<Guid, string?> changes = [];
            foreach (var id in old.Union(wanted.Keys))
            {
                var before = now[id].FirstOrDefault(a => a.Kind == kind.Key)?.Json;
                var after = wanted.GetValueOrDefault(id)?.GetValueOrDefault(kind.Key)?.Json;
                if (before != after) changes[id] = after;
            }
            if (changes.Count > 0) result[kind] = changes;
        }
        return result;
    }

    private static string? Missing(Dictionary<AssignmentAction, Dictionary<Guid, string?>> changes, EffectiveAccess? access)
        => access is null ? null : changes.Keys.FirstOrDefault(k => !access.HasGlobal(k.Permission)) is { } kind ? $"Für „{kind.Label}“ fehlt dir das Recht. Lass diese Aktion, wie sie war." : null;

    /// <param name="access">null = Bastion selbst, zum Beispiel am Ende einer Testphase.</param>
    /// <returns>Problem in Worten oder null.</returns>
    public async Task<string?> SaveAsync(AssignmentRuleEntity rule, AssignmentState state, EffectiveAccess? access, string by, CancellationToken ct, string? note = null)
    {
        var before = Read(rule);
        var changes = Changes(before.Targets().Select(t => t.Id), state.Targets());
        if (Missing(changes, access) is { } problem) return problem;
        var words = await AssignmentWords.LoadAsync(db, ct);
        var summary = Describe(before, state, words);
        if (!await db.AssignmentVersions.AnyAsync(v => v.AssignmentId == rule.Id, ct))
            db.AssignmentVersions.Add(new() { AssignmentId = rule.Id, SavedUtc = rule.UpdatedUtc, SavedBy = rule.CreatedBy, Summary = "Stand vor der ersten Änderung", Json = before.ToJson() });
        Apply(rule, state);
        rule.UpdatedUtc = time.GetUtcNow();
        if (summary.Length > 0 || note is not null)
            db.AssignmentVersions.Add(new() { AssignmentId = rule.Id, SavedUtc = rule.UpdatedUtc, SavedBy = by, Summary = Clip(note is null ? summary : summary.Length == 0 ? note : $"{note}: {summary}", 1000), Json = state.ToJson() });
        await db.SaveChangesAsync(ct);
        await StoreAsync(changes, ct);
        var old = await db.AssignmentVersions.Where(v => v.AssignmentId == rule.Id).OrderByDescending(v => v.SavedUtc).ThenByDescending(v => v.Id).Skip(KeepVersions).Select(v => v.Id).ToListAsync(ct);
        if (old.Count > 0) await db.AssignmentVersions.Where(v => old.Contains(v.Id)).ExecuteDeleteAsync(ct);
        await actions.RefreshAsync(db, ct);
        await WriteAsync(access, by, "assignment.update", rule, note is null ? summary : summary.Length == 0 ? note : $"{note}: {summary}", ct);
        return null;
    }

    private async Task StoreAsync(Dictionary<AssignmentAction, Dictionary<Guid, string?>> changes, CancellationToken ct)
    {
        foreach (var (kind, list) in changes) await kind.SaveAsync(db, list, ct);
    }

    private Task WriteAsync(EffectiveAccess? access, string by, string action, AssignmentRuleEntity rule, string details, CancellationToken ct)
        => access is null ? audit.WriteAsAsync(null, by, action, rule, details, ct) : audit.WriteAsync(action, rule, details, ct);

    /// <summary>Löscht Zuweisungen samt ihren Aktionen.</summary>
    public async Task<string?> DeleteAsync(IReadOnlyList<AssignmentRuleEntity> rules, EffectiveAccess access, CancellationToken ct)
    {
        var ids = rules.Select(r => r.Id).ToList();
        List<AssignmentRuleEntity> all = [.. rules, .. await db.AssignmentRules.Where(r => r.PilotOf != null && ids.Contains(r.PilotOf.Value)).ToListAsync(ct)];
        var changes = Changes(AssignmentTargets.Of(all).Select(t => t.Id), []);
        if (Missing(changes, access) is not null)
            return $"Daran hängt „{changes.Keys.First(k => !access.HasGlobal(k.Permission)).Label}“. Dafür fehlt dir das Recht, deshalb kannst du sie nicht löschen.";
        db.AssignmentRules.RemoveRange(all);
        await db.SaveChangesAsync(ct);
        await StoreAsync(changes, ct);
        await actions.RefreshAsync(db, ct);
        foreach (var r in rules) await audit.WriteAsync("assignment.delete", r, ct: ct);
        return null;
    }

    /// <summary>Legt eine neue Zuweisung an, auch als Kopie oder aus einer Datei. Aktionen ohne Recht bleiben weg.</summary>
    public async Task<(AssignmentRuleEntity Rule, IReadOnlyList<string> Skipped)> CreateAsync(AssignmentState state, EffectiveAccess access, string by, string audited, string details, CancellationToken ct, Guid? id = null)
    {
        Dictionary<Guid, Guid> ids = [];
        var first = true;
        var rule = new AssignmentRuleEntity { Id = id ?? Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), UpdatedUtc = time.GetUtcNow(), CreatedBy = by };
        state = state.WithIds(old => { if (!first) return Guid.CreateVersion7(); first = false; return rule.Id; });
        var skipped = state.Targets().SelectMany(t => t.Actions.Keys).Distinct().Select(actions.Find).Where(k => k is null || !access.HasGlobal(k.Permission)).ToList();
        bool Allowed(string key) => actions.Find(key) is { } kind && !skipped.Contains(kind);
        Dictionary<string, AssignmentState.Action>? Keep(Dictionary<string, AssignmentState.Action>? list) => list?.Where(a => Allowed(a.Key)).ToDictionary();
        state = state with { Rules = [.. state.Rules!.Select(r => r with { Actions = Keep(r.Actions) })], Else = state.Else is { } other ? other with { Actions = Keep(other.Actions) } : null };
        db.AssignmentRules.Add(Apply(rule, state));
        await db.SaveChangesAsync(ct);
        await StoreAsync(Changes([], state.Targets()), ct);
        if (rule.Active) await actions.RefreshAsync(db, ct);
        await audit.WriteAsync(audited, rule, details, ct);
        return (rule, [.. skipped.Select(k => k?.Label ?? "Unbekannte Aktion")]);
    }

    /// <summary>Schnell ausnehmen oder wieder aufnehmen, ohne den Editor. Läuft eine Testphase, gilt es in beiden Fassungen.</summary>
    public async Task<string?> ExemptAsync(AssignmentRuleEntity rule, AssignmentException exception, bool remove, EffectiveAccess access, string by, CancellationToken ct)
    {
        List<AssignmentException> Change(List<AssignmentException> list) => remove ? [.. list.Where(e => e.Key != exception.Key)] : [.. list.Where(e => e.Key != exception.Key), exception];
        var state = Read(rule);
        var (clean, problem) = await CheckAsync(rule.Id, state with { Exceptions = Change(state.Exceptions!) }, by, ct);
        // Gespeichert wird nur die Ausnahme, alles andere bleibt, wie es ist.
        if (clean is null) return problem;
        if (!remove && clean.Exceptions!.All(e => e.Key != exception.Key)) return "Das gibt es nicht mehr. Bitte die Seite neu laden.";
        if (await PilotAsync(rule.Id, ct) is { } pilot) pilot.ExceptionsJson = AssignmentException.Serialize(Change(AssignmentException.Parse(pilot.ExceptionsJson)));
        return await SaveAsync(rule, state with { Exceptions = clean.Exceptions }, access, by, ct);
    }

    /// <summary>Speichert die globalen Ausnahmen für Zuweisungen und Check-Pakete.</summary>
    public async Task SaveGlobalsAsync(List<AssignmentException> next, CancellationToken ct)
    {
        var before = await GlobalExceptions.LoadAsync(db, ct);
        var words = await AssignmentWords.LoadAsync(db, ct);
        List<string> parts = [];
        if (next.ExceptBy(before.Select(e => e.Key), e => e.Key).Select(words.NameOf).ToList() is { Count: > 0 } added) parts.Add($"neu: {Some(added)}");
        if (before.ExceptBy(next.Select(e => e.Key), e => e.Key).Select(words.NameOf).ToList() is { Count: > 0 } gone) parts.Add($"entfernt: {Some(gone)}");
        void Switched(string label, Func<AssignmentException, bool> on)
        {
            foreach (var turned in next.Where(e => on(e) != (before.FirstOrDefault(b => b.Key == e.Key) is not { } old || on(old))).ToLookup(on))
                parts.Add($"{label} {(turned.Key ? "ein" : "aus")}: {Some([.. turned.Select(words.NameOf)])}");
        }
        Switched("Zuweisungen", e => e.InRules);
        Switched("Check-Pakete", e => e.InPackages);
        if (parts.Count == 0 && !next.Any(e => (before.First(b => b.Key == e.Key).Note ?? "") != (e.Note ?? ""))) return;
        await GlobalExceptions.SaveAsync(db, next, ct);
        await actions.RefreshAsync(db, ct);
        await audit.WriteAsync("assignment.globals", "Globale Ausnahmen", parts.Count == 0 ? "Notiz geändert" : string.Join("; ", parts), ct);
    }

    // ---- Testphase ----
    /// <summary>Die Änderung gilt erst auf den Testgeräten. Läuft schon eine Testphase, beginnt sie mit der neuen Fassung von vorn.</summary>
    public async Task<string?> StartPilotAsync(AssignmentRuleEntity rule, AssignmentState state, List<Guid> devices, int days, EffectiveAccess access, string by, CancellationToken ct)
    {
        devices = [.. devices.Distinct().Take(500)];
        var known = await db.Agents.Where(a => devices.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        known.AddRange(await db.NetworkDevices.Where(a => devices.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct));
        if (known.Count == 0) return "Bitte mindestens ein Testgerät wählen.";
        if (days is < 1 or > AssignmentPilot.MaxDays) return $"Die Testphase dauert zwischen 1 und {AssignmentPilot.MaxDays} Tagen.";
        if (Missing(Changes(Read(rule).Targets().Select(t => t.Id), state.Targets()), access) is { } problem) return problem;
        await DropPilotAsync(rule, ct);
        Dictionary<Guid, Guid> ids = [];
        var own = state.WithIds(id => { var fresh = Guid.CreateVersion7(); ids[fresh] = id; return fresh; });
        var pilot = Apply(new() { Id = Guid.CreateVersion7(), CreatedUtc = time.GetUtcNow(), UpdatedUtc = time.GetUtcNow(), CreatedBy = by, PilotOf = rule.Id, PilotDevices = known }, own);
        pilot.PilotJson = JsonSerializer.Serialize(new AssignmentPilot(time.GetUtcNow(), days, by, ids), JsonSerializerOptions.Web);
        rule.PilotDevices = known;
        db.AssignmentRules.Add(pilot);
        await db.SaveChangesAsync(ct);
        await StoreAsync(Changes([], own.Targets()), ct);
        await actions.RefreshAsync(db, ct);
        var summary = Describe(Read(rule), state, await AssignmentWords.LoadAsync(db, ct));
        await audit.WriteAsync("assignment.pilot", rule, $"{(known.Count == 1 ? "1 Testgerät" : $"{known.Count} Testgeräte")}, {(days == 1 ? "1 Tag" : $"{days} Tage")}: {summary}", ct);
        return null;
    }

    /// <summary>Beendet die Testphase: Die neue Fassung gilt überall oder verschwindet.</summary>
    /// <param name="access">null = die Zeit ist um, das macht Bastion von selbst.</param>
    public async Task<string?> EndPilotAsync(AssignmentRuleEntity rule, bool keep, EffectiveAccess? access, string by, CancellationToken ct)
    {
        if (await PilotAsync(rule.Id, ct) is not { } pilot) return "Es läuft keine Testphase mehr.";
        var state = ReadPilot(pilot);
        if (Missing(Changes(AssignmentTargets.Of(pilot).Select(t => t.Id), []), access) is { } problem) return problem;
        if (keep && Missing(Changes(Read(rule).Targets().Select(t => t.Id), state.Targets()), access) is { } blocked) return blocked;
        await DropPilotAsync(rule, ct);
        if (keep) return await SaveAsync(rule, state, access, by, ct, "Testphase beendet, gilt für alle");
        await actions.RefreshAsync(db, ct);
        await WriteAsync(access, by, "assignment.pilot", rule, "Testphase abgebrochen, die bisherige Fassung gilt weiter", ct);
        return null;
    }

    private async Task DropPilotAsync(AssignmentRuleEntity rule, CancellationToken ct)
    {
        rule.PilotDevices = [];
        if (await PilotAsync(rule.Id, ct) is { } pilot)
        {
            var changes = Changes(AssignmentTargets.Of(pilot).Select(t => t.Id), []);
            db.AssignmentRules.Remove(pilot);
            await db.SaveChangesAsync(ct);
            await StoreAsync(changes, ct);
        }
        else await db.SaveChangesAsync(ct);
    }

    // ---- In Worten ----
    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    internal string Describe(AssignmentState a, AssignmentState b, AssignmentWords words)
    {
        List<string> parts = [];
        if (a.Name != b.Name) parts.Add($"Name: {a.Name} → {b.Name}");
        if (a.Priority != b.Priority) parts.Add($"Priorität: {a.Priority} → {b.Priority}");
        if (a.Type != b.Type) parts.Add($"Typ: {TypeOf(a)} → {TypeOf(b)}");
        if (a.Active != b.Active) parts.Add(b.Active ? "eingeschaltet" : "ausgeschaltet");
        if (a.Ends != b.Ends) parts.Add(b.Ends is { } end ? $"gilt bis {end.ToLocalTime():dd.MM.yyyy HH:mm}" : "gilt ohne Ende");
        static bool Same(List<Guid>? x, List<Guid>? y) => (x ?? []).Order().SequenceEqual((y ?? []).Order());
        if (a.AllCustomers != b.AllCustomers || !Same(a.CustomerIds, b.CustomerIds) || !Same(a.SiteIds, b.SiteIds))
            parts.Add(b.AllCustomers ? "Kunden: alle" : $"Kunden: {Some(b.CustomerIds!, words)}{(b.SiteIds is { Count: > 0 } sites ? $", Standorte: {Some(sites, words)}" : "")}");
        var old = (a.Rules ?? []).ToDictionary(r => r.Id);
        var next = b.Rules ?? [];
        string Label(AssignmentState s, AssignmentState.Rule r) => r.Name ?? $"Regel {s.Rules!.IndexOf(r) + 1}";
        foreach (var r in a.Rules ?? []) if (next.All(x => x.Id != r.Id)) parts.Add($"{Label(a, r)} gelöscht");
        foreach (var r in next)
        {
            if (!old.TryGetValue(r.Id, out var was)) { parts.Add($"{Label(b, r)} neu"); continue; }
            List<string> what = [];
            if (was.Name != r.Name) what.Add($"Name war {was.Name ?? "leer"}");
            if (was.Off != r.Off) what.Add(r.Off ? "ausgeschaltet" : "eingeschaltet");
            if (was.Until != r.Until) what.Add(r.Until is { } until ? $"gilt bis {until:dd.MM.yyyy}" : "gilt unbegrenzt");
            if (AssignmentFilter.Serialize(was.Filter ?? FilterNode.EmptyGroup()) != AssignmentFilter.Serialize(r.Filter ?? FilterNode.EmptyGroup())) what.Add("Bedingungen geändert");
            what.AddRange(ActionChanges(was.Actions, r.Actions));
            if (what.Count > 0) parts.Add($"{Label(b, r)}: {string.Join(", ", what)}");
        }
        if (!next.Where(r => old.ContainsKey(r.Id)).Select(r => r.Id).SequenceEqual((a.Rules ?? []).Where(r => next.Any(x => x.Id == r.Id)).Select(r => r.Id))) parts.Add("Reihenfolge der Regeln");
        if (a.Else is null != b.Else is null) parts.Add(b.Else is null ? "Sonst entfernt" : "Sonst neu");
        else if (ActionChanges(a.Else?.Actions, b.Else?.Actions) is { Count: > 0 } other) parts.Add($"Sonst: {string.Join(", ", other)}");
        parts.AddRange(ExceptionChanges(a.Exceptions ?? [], b.Exceptions ?? [], a.SkipGlobals, b.SkipGlobals, words));
        if (!(a.Tags ?? []).SequenceEqual(b.Tags ?? [])) parts.Add($"Tags: {(b.Tags is { Count: > 0 } tags ? Some(tags) : "keine")}");
        if (!(a.InheritedTags ?? []).ToHashSet().SetEquals(b.InheritedTags ?? [])) parts.Add($"an die Geräte vererbt: {(b.InheritedTags is { Count: > 0 } passing ? Some(passing) : "keine Tags mehr")}");
        return string.Join("; ", parts);
    }

    /// <summary>Was sich an den Ausnahmen geändert hat, für den Activity Feed. Auch für Check-Pakete.</summary>
    internal static IEnumerable<string> ExceptionChanges(IReadOnlyList<AssignmentException> was, IReadOnlyList<AssignmentException> now, bool skipped, bool skips, AssignmentWords words)
    {
        if (now.ExceptBy(was.Select(e => e.Key), e => e.Key).Select(words.NameOf).ToList() is { Count: > 0 } added) yield return $"Ausnahme neu: {Some(added)}";
        if (was.ExceptBy(now.Select(e => e.Key), e => e.Key).Select(words.NameOf).ToList() is { Count: > 0 } gone) yield return $"Ausnahme entfernt: {Some(gone)}";
        if (now.Any(e => was.FirstOrDefault(x => x.Key == e.Key) is { } old && (old.Note ?? "") != (e.Note ?? ""))) yield return "Notiz einer Ausnahme";
        if (skipped != skips) yield return skips ? "globale Ausnahmen gelten hier nicht mehr" : "globale Ausnahmen gelten hier wieder";
    }

    private static string TypeOf(AssignmentState s) => AssignmentFilter.Types.TryGetValue(s.Type ?? "", out var t) ? t.Label : s.Type ?? "";
    private static string Some(IReadOnlyCollection<Guid> ids, AssignmentWords words) => Some([.. ids.Select(words.NameOf)]);
    private static string Some(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" und {names.Count - 5} weitere" : "");

    private List<string> ActionChanges(Dictionary<string, AssignmentState.Action>? a, Dictionary<string, AssignmentState.Action>? b)
    {
        List<string> result = [];
        foreach (var kind in actions.Kinds)
        {
            var (was, now) = (a?.GetValueOrDefault(kind.Key)?.Json, b?.GetValueOrDefault(kind.Key)?.Json);
            if (was != now) result.Add(now is null ? $"{kind.Label} entfernt" : $"{kind.Label}: {kind.Summary(now)}");
        }
        return result;
    }
}

/// <summary>
/// Zeitfenster, Ablaufdatum und Testphasen laufen von selbst um (ab 0.70.2): Jede Minute schaut Bastion, ob eine Bedingung dadurch umgeschlagen ist, und wertet
/// nur dann alle Bereiche neu aus.
/// </summary>
public sealed class AssignmentClock(IServiceScopeFactory scopes, TimeProvider time, ILogger<AssignmentClock> logger) : BackgroundService
{
    private string? _last;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                // Kurz nach jeder vollen Minute, sonst käme ein Fenster ab 22:00 Uhr bis zu einer Minute zu spät.
                await Task.Delay(TimeSpan.FromSeconds(61 - time.GetUtcNow().Second), time, ct);
                try { await RunAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Zeitfenster der Zuweisungen nicht ausgewertet"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var rules = await db.AssignmentRules.AsNoTracking().ToListAsync(ct);
        foreach (var pilot in rules.Where(r => AssignmentPilot.Of(r) is { } p && p.EndUtc <= time.GetUtcNow()))
        {
            var rule = await db.AssignmentRules.FirstAsync(r => r.Id == pilot.PilotOf, ct);
            await scope.ServiceProvider.GetRequiredService<AssignmentStore>().EndPilotAsync(rule, true, null, AuditLog.SystemActor, ct);
        }
        // Zeitlich begrenzte: Danach gilt wieder, was vorher galt. Vorgaben stellt Bastion dabei zurück.
        foreach (var rule in rules.Where(r => r is { Active: true, EndsUtc: { } end } && end <= time.GetUtcNow()))
        {
            var ended = await db.AssignmentRules.FirstAsync(r => r.Id == rule.Id, ct);
            (ended.Active, ended.UpdatedUtc, rule.Active) = (false, time.GetUtcNow(), false);
            await db.SaveChangesAsync(ct);
            _last ??= "";
            if (ended.PilotOf is null) await scope.ServiceProvider.GetRequiredService<AuditLog>().WriteAsAsync(null, AuditLog.SystemActor, "assignment.active", ended, "Zeit abgelaufen, ausgeschaltet", ct);
        }
        var changed = false;
        foreach (var rule in await db.AssignmentRules.Where(r => r.ExceptionsJson != null).ToListAsync(ct))
        {
            var before = AssignmentException.Parse(rule.ExceptionsJson);
            var kept = await AssignmentException.ExistingAsync(db, before, ct);
            if (kept.Count < before.Count) { rule.ExceptionsJson = AssignmentException.Serialize(kept); changed = true; }
        }
        foreach (var package in await db.CheckPackages.Where(p => p.ExceptionsJson != null).ToListAsync(ct))
        {
            var before = AssignmentException.Parse(package.ExceptionsJson);
            var kept = await AssignmentException.ExistingAsync(db, before, ct);
            if (kept.Count < before.Count) { package.ExceptionsJson = AssignmentException.Serialize(kept); changed = true; }
        }
        if (changed) await db.SaveChangesAsync(ct);
        var globals = await GlobalExceptions.LoadAsync(db, ct);
        if (await AssignmentException.ExistingAsync(db, globals, ct) is var left && left.Count < globals.Count) await GlobalExceptions.SaveAsync(db, left, ct);
        var state = State(rules, DateTime.Now);
        if (_last is not null && _last != state) await scope.ServiceProvider.GetRequiredService<AssignmentActions>().RefreshAsync(db, ct);
        _last = state;
    }

    /// <summary>Wie alles, was von der Uhr abhängt, gerade steht.</summary>
    internal static string State(IEnumerable<AssignmentRuleEntity> rules, DateTime now)
        => string.Join(';', rules.Where(r => r.Active).OrderBy(r => r.Id).SelectMany(r => AssignmentBranches.Of(r).Rules).Select(b =>
            $"{b.Id}:{(b.Counts(DateOnly.FromDateTime(now)) ? 1 : 0)}{string.Concat(b.Filter.Descendants().Where(n => n.Field == "time").Select(n => TimeWindow.Parse(n.Value)?.Contains(now) == true ? 1 : 0))}"));
}
