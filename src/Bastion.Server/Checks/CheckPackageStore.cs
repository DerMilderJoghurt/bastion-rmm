using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Ein Check-Paket, wie es im Editor steht (ab 0.76.0).</summary>
/// <param name="Rules">Regeln von Zuweisungen, deren Geräte das Paket bekommen.</param>
/// <param name="Branches">„Wenn“ und „Sonst wenn“ im Paket. Es gilt nur der erste Block, der passt.</param>
/// <param name="Else">Kennung von „Sonst“, null = gibt es nicht.</param>
/// <param name="Checks">In ihrer Reihenfolge. Ohne Block laufen sie auf jedem Gerät des Pakets.</param>
/// <param name="Exceptions">Was das Paket auslässt, egal was die Blöcke sagen.</param>
/// <param name="SkipGlobals">Die globalen Ausnahmen aus den Einstellungen gelten hier nicht.</param>
public sealed record CheckPackageState(string? Name, string? Description, bool Enabled = true, bool Everywhere = false, List<Guid>? Rules = null, List<CheckPackageState.Block>? Branches = null, Guid? Else = null, List<CheckService.Input>? Checks = null,
    List<AssignmentException>? Exceptions = null, bool SkipGlobals = false)
{
    public sealed record Block(Guid Id, string? Name, FilterNode? Filter, bool Off = false, DateOnly? Until = null);
}

/// <summary>Anlegen, ändern und löschen von Check-Paketen.</summary>
public sealed class CheckPackageStore(BastionDbContext db, CheckService checks, AssignmentStore assignments, AuditLog audit, TimeProvider time, ConditionGuard guard)
{
    public const int MaxChecks = 200;

    public static CheckPackageState Read(CheckPackageEntity package, IEnumerable<CheckEntity> list) => new(package.Name, package.Description, package.Enabled, package.Everywhere, package.Rules,
        [.. package.Branches.Rules.Select(b => new CheckPackageState.Block(b.Id, b.Name, b.Filter, b.Off, b.Until))], package.Branches.Else,
        [.. list.OrderBy(c => c.Position).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(c => new CheckService.Input(c.Id, c.Sensor, c.Name, c.IntervalSeconds, c.Settings, c.Limits, c.Confirm, c.Enabled, c.BranchId, c.Silent, c.DailyAt, c.CatchUp, c.Live, c.Rollout))], AssignmentException.Parse(package.ExceptionsJson), package.SkipGlobals);

    /// <summary>Prüft die Blöcke aus dem Browser.</summary>
    /// <param name="draft">Noch nicht fertig, zum Beispiel für die Vorschau: Ein Block ohne Bedingung trifft dann niemanden.</param>
    public async Task<(AssignmentBranches Branches, string? Problem)> BranchesAsync(CheckPackageState input, bool draft, CancellationToken ct)
    {
        var types = await AssignmentLoader.CustomTypesAsync(db, ct);
        List<AssignmentBranch> list = [];
        var blocks = input.Branches ?? [];
        if (blocks.Count > AssignmentBranches.Max) return (new([]), $"Ein Check-Paket kann höchstens {AssignmentBranches.Max} Blöcke haben.");
        foreach (var (block, i) in blocks.Select((b, i) => (b, i)))
        {
            var name = Validation.Clean(block.Name, 100);
            var label = name.Length > 0 ? $"„{name}“" : i == 0 ? "„Wenn“" : $"„Sonst wenn“ ({i + 1}. Block)";
            FilterNode filter;
            try { filter = AssignmentFilter.Sanitize(block.Filter, types); }
            catch (ArgumentException e) { return (new([]), $"{label}: {e.Message}"); }
            if (!filter.Descendants().Any(n => !n.IsGroup))
            {
                if (!draft) return (new([]), $"{label}: Bitte mindestens eine Bedingung angeben. Checks, die immer laufen sollen, gehören nach „Immer“.");
                filter = AssignmentBranches.Nothing;
            }
            list.Add(new(block.Id == default || list.Any(b => b.Id == block.Id) ? Guid.NewGuid() : block.Id, name.Length > 0 ? name : null, filter, block.Off, block.Until));
        }
        if (input.Else is not null && list.Count == 0) return (new([]), "„Sonst“ braucht mindestens ein „Wenn“ davor.");
        return (new(list, input.Else), null);
    }

    /// <summary>Speichert den ganzen Stand. Checks behalten ihre Kennung, damit Verlauf, Alarme und Abweichungen einzelner Geräte bleiben.</summary>
    /// <returns>Problem in Worten oder null.</returns>
    public async Task<string?> SaveAsync(CheckPackageEntity package, CheckPackageState input, string by, CancellationToken ct)
    {
        var name = Validation.Clean(input.Name, 100);
        if (name.Length == 0) return "Bitte einen Namen angeben.";
        if (await TakenAsync(name, package.Id, ct)) return "Ein Check-Paket mit diesem Namen gibt es schon.";
        var (branches, problem) = await BranchesAsync(input, false, ct);
        if (problem is not null) return problem;
        if (await guard.ProblemAsync(branches.Nodes, package.Branches.Nodes, ct) is { } denied) return denied;
        var wanted = input.Checks ?? [];
        if (wanted.Count > MaxChecks) return $"Ein Check-Paket kann höchstens {MaxChecks} Checks haben.";
        var known = branches.Rules.Select(b => (Guid?)b.Id).Append(branches.Else).OfType<Guid>().ToHashSet();
        var targets = (await AssignmentTargets.LoadAsync(db, ct)).ToDictionary(t => t.Id, t => t.Name);
        List<string> changes = [];
        void Note(string what, string from, string to) { if (from != to) changes.Add($"{what}: {(from.Length == 0 ? "–" : from)} → {(to.Length == 0 ? "–" : to)}"); }

        var now = time.GetUtcNow();
        var before = (await db.Checks.Where(c => c.PackageId == package.Id).ToListAsync(ct)).ToDictionary(c => c.Id);
        HashSet<Guid> kept = [];
        foreach (var (item, i) in wanted.Select((c, i) => (c, i)))
        {
            if (item.Branch is { } branch && !known.Contains(branch)) return $"„{Validation.Clean(item.Name, 100)}“ gehört zu einem Block, den es nicht mehr gibt.";
            var old = item.Id is { } id && kept.Add(id) ? before.GetValueOrDefault(id) : null;
            var check = old ?? new CheckEntity { Id = Guid.NewGuid(), PackageId = package.Id, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by };
            CheckEntity was = new() { Sensor = check.Sensor, Name = check.Name, IntervalSeconds = check.IntervalSeconds, Live = check.Live, DailyAt = check.DailyAt, CatchUp = check.CatchUp, Confirm = check.Confirm, Rollout = check.Rollout, Enabled = check.Enabled, Silent = check.Silent, SettingsJson = check.SettingsJson, LimitsJson = check.LimitsJson, BranchId = check.BranchId };
            // Der Sensor eines Checks bleibt, sonst passte der Verlauf nicht mehr dazu.
            if (checks.Fill(check, old is null ? item : item with { Sensor = old.Sensor }) is { } wrong) { db.ChangeTracker.Clear(); return $"„{Validation.Clean(item.Name, 100)}“: {wrong}"; }
            (check.BranchId, check.Position) = (item.Branch, i);
            if (old is null) { db.Checks.Add(check); changes.Add($"neu: {check.Name}"); continue; }
            var differences = checks.Compare(was, check).ToList();
            if (was.Enabled != check.Enabled) differences.Add(("freigegeben", was.Enabled ? "an" : "aus", check.Enabled ? "an" : "aus"));
            if (was.Rollout != check.Rollout) differences.Add(("Ausrollen", was.Rollout ? "an" : "aus", check.Rollout ? "an" : "aus"));
            if (was.BranchId != check.BranchId) differences.Add(("Gilt für", Of(package.Branches, was.BranchId), Of(branches, check.BranchId)));
            if (differences.Count == 0) continue;
            (check.UpdatedUtc, check.UpdatedBy) = (now, by);
            changes.Add($"{check.Name}: {CheckViews.Words(differences)}");
        }
        foreach (var gone in before.Values.Where(c => !kept.Contains(c.Id))) { db.Checks.Remove(gone); changes.Add($"gelöscht: {gone.Name}"); }

        List<Guid> rules = [.. (input.Rules ?? []).Where(targets.ContainsKey).Distinct()];
        string Names(IEnumerable<Guid> ids) => string.Join(", ", ids.Select(targets.GetValueOrDefault).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase));
        var about = Validation.Clean(input.Description, 1000);
        Note("Name", package.Name, name);
        Note("Beschreibung", package.Description, about);
        Note("Aktiv", package.Enabled ? "an" : "aus", input.Enabled ? "an" : "aus");
        Note("Zuweisung", package.Everywhere ? "alle Geräte" : Names(package.Rules), input.Everywhere ? "alle Geräte" : Names(rules));
        if (package.BranchesJson is { } json ? new CheckPackageEntity { BranchesJson = json }.Branches.ToJson() != branches.ToJson() : branches.ToJson() is not null) changes.Add("Bedingungen geändert");
        var (exceptions, had) = (await assignments.CleanAsync(input.Exceptions, by, ct), AssignmentException.Parse(package.ExceptionsJson));
        changes.AddRange(AssignmentStore.ExceptionChanges(had, exceptions, package.SkipGlobals, input.SkipGlobals, await AssignmentWords.LoadAsync(db, ct)));
        (package.Name, package.Description, package.Enabled, package.Everywhere, package.Rules, package.Branches) = (name, about, input.Enabled, input.Everywhere, rules, branches);
        (package.ExceptionsJson, package.SkipGlobals) = (AssignmentException.Serialize(exceptions), input.SkipGlobals);
        if (changes.Count == 0) return null;
        (package.UpdatedUtc, package.UpdatedBy) = (now, by);
        await db.SaveChangesAsync(ct);
        await checks.ChangedAsync(db, ct);
        await audit.WriteAsync("checkpackage.update", package, string.Join("; ", changes), ct);
        return null;
    }

    private static string Of(AssignmentBranches branches, Guid? id)
    {
        if (id is null) return "immer";
        if (id == branches.Else) return "Sonst";
        var at = branches.Rules.ToList().FindIndex(b => b.Id == id);
        return at < 0 ? "–" : branches.Rules[at].Name ?? (at == 0 ? "Wenn" : $"Sonst wenn {at + 1}");
    }

    private async Task<bool> TakenAsync(string name, Guid except, CancellationToken ct) => await db.CheckPackages.AnyAsync(p => p.Id != except && p.Name.ToLower() == name.ToLower(), ct);

    public async Task<(CheckPackageEntity? Package, string? Problem)> CreateAsync(string? name, string? description, string by, CancellationToken ct, CheckPackageState? content = null)
    {
        var clean = Validation.Clean(name, 100);
        if (clean.Length == 0) return (null, "Bitte einen Namen angeben.");
        if (await TakenAsync(clean, default, ct)) return (null, "Ein Check-Paket mit diesem Namen gibt es schon.");
        var now = time.GetUtcNow();
        CheckPackageEntity package = new() { Id = Guid.NewGuid(), Name = clean, Description = Validation.Clean(description, 1000), CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by };
        db.CheckPackages.Add(package);
        await db.SaveChangesAsync(ct);
        await checks.LoadAsync(db, ct);
        await audit.WriteAsync("checkpackage.create", package, "", ct);
        // Der Inhalt einer Vorlage geht denselben Weg wie ein Speichern im Editor.
        if (content is { Checks.Count: > 0 } or { Branches.Count: > 0 } && await SaveAsync(package, content! with { Name = clean, Description = package.Description }, by, ct) is { } problem)
        {
            await DeleteAsync([package.Id], ct);
            return (null, problem);
        }
        return (package, null);
    }

    /// <summary>Kopie mit allen Checks und Bedingungen. Sie ist erst einmal ausgeschaltet, sonst liefe alles doppelt.</summary>
    public async Task<CheckPackageEntity?> DuplicateAsync(Guid id, string by, CancellationToken ct)
    {
        if (await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is not { } source) return null;
        var name = Validation.Clean($"{source.Name} (Kopie)", 100);
        for (var n = 2; await TakenAsync(name, default, ct); n++) { var end = $" (Kopie {n})"; name = source.Name[..Math.Min(source.Name.Length, 100 - end.Length)] + end; }
        var now = time.GetUtcNow();
        var ids = source.Branches.Rules.Select(b => b.Id).Concat(source.Branches.Else is { } other ? [other] : []).ToDictionary(b => b, _ => Guid.NewGuid());
        CheckPackageEntity copy = new()
        {
            Id = Guid.NewGuid(), Name = name, Description = source.Description, Enabled = false, Everywhere = source.Everywhere, Rules = [.. source.Rules],
            Branches = new([.. source.Branches.Rules.Select(b => b with { Id = ids[b.Id] })], source.Branches.Else is { } last ? ids[last] : null), ExceptionsJson = source.ExceptionsJson, SkipGlobals = source.SkipGlobals, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by,
        };
        db.CheckPackages.Add(copy);
        foreach (var c in await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct))
            db.Checks.Add(new() { Id = Guid.NewGuid(), PackageId = copy.Id, BranchId = c.BranchId is { } b ? ids.GetValueOrDefault(b) : null, Position = c.Position, Sensor = c.Sensor, Name = c.Name, IntervalSeconds = c.IntervalSeconds, Live = c.Live, DailyAt = c.DailyAt, CatchUp = c.CatchUp,
                SettingsJson = c.SettingsJson, LimitsJson = c.LimitsJson, Confirm = c.Confirm, Rollout = c.Rollout, Enabled = c.Enabled, Silent = c.Silent, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by });
        await db.SaveChangesAsync(ct);
        await checks.LoadAsync(db, ct);
        await audit.WriteAsync("checkpackage.create", copy, $"Vorlage: {source.Name}", ct);
        return copy;
    }

    /// <returns>So viele hat das geändert.</returns>
    public async Task<int> SwitchAsync(IReadOnlyCollection<Guid> ids, bool on, string by, CancellationToken ct)
    {
        var list = await db.CheckPackages.Where(p => ids.Contains(p.Id) && p.Enabled != on).ToListAsync(ct);
        foreach (var p in list) (p.Enabled, p.UpdatedUtc, p.UpdatedBy) = (on, time.GetUtcNow(), by);
        if (list.Count == 0) return 0;
        await db.SaveChangesAsync(ct);
        await checks.ChangedAsync(db, ct);
        foreach (var p in list) await audit.WriteAsync(on ? "checkpackage.on" : "checkpackage.off", p, "", ct);
        return list.Count;
    }

    /// <summary>Löscht Pakete mit ihren Checks, deren Verlauf und Alarmen. Abgekoppelte Checks an den Geräten bleiben.</summary>
    public async Task<IReadOnlyList<CheckPackageEntity>> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var list = await db.CheckPackages.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        if (list.Count == 0) return list;
        db.CheckPackages.RemoveRange(list);
        await db.SaveChangesAsync(ct);
        await checks.ChangedAsync(db, ct);
        foreach (var p in list) await audit.WriteAsync("checkpackage.delete", p, "", ct);
        return list;
    }
}
