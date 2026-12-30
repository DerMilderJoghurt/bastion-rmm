using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Library;

/// <summary>Angaben aus dem Editor oder der API.</summary>
/// <param name="Key">Kennung für den Austausch, nur beim Anlegen.</param>
public sealed record ScriptForm(string? Name, string? Description, Guid? CategoryId, bool ForChecks, bool ForJobs, ScriptDefinition? Definition, string? Note = null, Guid? Key = null, bool? ForWorkflows = null);

/// <summary>Wo ein Skript benutzt wird.</summary>
public sealed record ScriptPlaces(IReadOnlyList<string> Jobs, IReadOnlyList<string> Checks, IReadOnlyList<string> Heals)
{
    public int Count => Jobs.Count + Checks.Count + Heals.Count;
}

/// <summary>Was beim Import neben der Datei feststeht.</summary>
public sealed record ImportOrigin(Guid? Source, string Kind, string Name, string Path, string License, string Author, string Commit, DateTimeOffset? CommitUtc);

/// <summary>
/// Verwaltet die Bibliothek. Was von außen kommt oder was jemand ohne das Recht zum Freigeben schreibt, ist gesperrt, bis es ein Mensch in der Oberfläche freigibt. Über API und MCP geht das nie.
/// </summary>
public sealed class ScriptLibrary(BastionDbContext db, ScriptIndex index, ScriptVault vault, UserAccess userAccess, Jobs.JobService jobs, CheckService checks, AuditLog audit, TimeProvider time)
{
    public const string Missing = "Das Skript gibt es nicht mehr.";
    public bool ByKey => userAccess.ApiKeyId is not null;
    /// <summary>Darf der Aufrufer freigeben? Nie über einen API-Key oder den MCP-Server.</summary>
    public async Task<bool> MayReleaseAsync(CancellationToken ct) => !ByKey && (await userAccess.GetAsync(ct)).HasGlobal(Permissions.LibraryRelease);

    private static AuditTarget Target(ScriptEntity s) => new("script", s.Name) { Id = s.Id };
    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
    private string Actor => Clip(audit.Actor, 64);
    private static string Line(string? text, int max) => Clip(new string((CleanText.Of(text ?? "") ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim(), max);
    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n").TrimEnd())));

    /// <summary>Verschlüsselt neu eingegebene Vorgaben von Kennwörtern.</summary>
    private (ScriptDefinition Definition, string? Problem) Seal(Guid script, ScriptDefinition d)
    {
        List<ScriptInput> inputs = [];
        foreach (var i in (d.Inputs ?? []).Where(i => i is not null))
        {
            var name = (i.Name ?? "").Trim().TrimStart('$');
            if (i.Type != ScriptTypes.Password || string.IsNullOrEmpty(i.Default)) { inputs.Add(i); continue; }
            if (ScriptVault.Sealed(i.Default))
            {
                if (vault.Open(script, name, i.Default) is null) return (d, $"Bitte die Vorgabe von „{i.Label}“ neu eingeben, die gespeicherte ist nicht mehr lesbar.");
                inputs.Add(i);
            }
            else if (i.Default.Length > ScriptRules.MaxValue) return (d, $"„{i.Label}“ darf höchstens {ScriptRules.MaxValue} Zeichen haben.");
            else inputs.Add(i with { Default = vault.Seal(script, name, CleanText.Of(i.Default)!) });
        }
        return (d with { Inputs = inputs }, null);
    }

    /// <summary>„***“ heißt: Das gespeicherte Kennwort bleibt.</summary>
    private static ScriptDefinition Keep(ScriptDefinition d, ScriptVersionEntity? before)
    {
        if (d.Inputs is null || !d.Inputs.Any(i => i is { Type: ScriptTypes.Password, Default: ScriptMask.Stars })) return d;
        var known = before is null ? [] : ScriptDefinition.Parse(before.DefinitionJson).Inputs;
        return d with { Inputs = [.. d.Inputs.Select(i => i is { Type: ScriptTypes.Password, Default: ScriptMask.Stars } ? i with { Default = known.FirstOrDefault(k => k.Type == ScriptTypes.Password && k.Name.Equals(i.Name?.Trim().TrimStart('$'), StringComparison.OrdinalIgnoreCase))?.Default ?? "" } : i)] };
    }

    /// <summary>Räumt eine Fassung so auf wie beim Speichern, ohne sie zu speichern.</summary>
    public (ScriptDefinition? Definition, string? Problem) Prepare(Guid script, ScriptDefinition d, ScriptVersionEntity? before)
    {
        var (definition, problem) = Seal(script, Keep(d, before));
        return problem is null ? ScriptRules.Check(definition) : (null, problem);
    }

    private async Task<string?> ProblemAsync(Guid? id, string name, Guid? category, ScriptDefinition d, CancellationToken ct)
    {
        if (name.Length is 0) return "Bitte einen Namen angeben.";
        if (await db.Scripts.AnyAsync(s => s.Id != id && s.Name.ToLower() == name.ToLower(), ct)) return $"Ein Skript „{name}“ gibt es schon.";
        if (category is { } c && !await db.ScriptCategories.AnyAsync(x => x.Id == c, ct)) return "Die Kategorie gibt es nicht mehr.";
        if (d.Heal is { Enabled: true, Script: { } heal })
        {
            if (heal == id) return "Ein Skript kann sich nicht selbst heilen. Wähle ein anderes.";
            if (ScriptIndex.UnusableForHealing(index.Find(heal)) is { } why) return why;
        }
        return null;
    }

    public async Task<(ScriptEntity? Script, string? Problem)> SaveAsync(Guid? id, ScriptForm form, CancellationToken ct)
    {
        var name = Line(form.Name, ScriptRules.MaxName);
        var about = Clip((CleanText.Of(form.Description ?? "") ?? "").ReplaceLineEndings("\n").Trim(), ScriptRules.MaxDescription);
        var script = id is null ? null : await db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (id is not null && script is null) return (null, Missing);
        var target = script?.Id ?? Guid.CreateVersion7();
        var before = script?.CurrentId is { } current ? await db.ScriptVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == current, ct) : null;
        var (definition, problem) = Prepare(target, form.Definition ?? new(), before);
        problem ??= await ProblemAsync(id, name, form.CategoryId, definition!, ct);
        if (problem is not null) return (null, problem);

        var (now, may, fresh) = (time.GetUtcNow(), await MayReleaseAsync(ct), script is null);
        if (script is null)
        {
            var key = form.Key is { } k && k != Guid.Empty ? k : Guid.NewGuid();
            if (await db.Scripts.AnyAsync(s => s.Key == key, ct)) return (null, "Ein Skript mit dieser Kennung gibt es schon.");
            db.Scripts.Add(script = new() { Id = target, Key = key, CreatedUtc = now, CreatedBy = Actor });
        }
        else if (form.Key is { } other && other != Guid.Empty && other != script.Key)
        {
            if (await db.Scripts.AnyAsync(s => s.Key == other, ct)) return (null, "Ein Skript mit dieser Kennung gibt es schon.");
            script.Key = other;
        }
        (script.Name, script.Description, script.CategoryId, script.ForChecks, script.ForJobs, script.ForWorkflows) = (name, about, form.CategoryId, form.ForChecks, form.ForJobs, form.ForWorkflows ?? (fresh ? form.ForJobs : script.ForWorkflows));
        (script.UpdatedUtc, script.UpdatedBy) = (now, Actor);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var json = definition!.ToJson();
        ScriptVersionEntity? version = null;
        if (before is null || ScriptDefinition.Parse(before.DefinitionJson).ToJson() != json)
        {
            // Wer eine ungeprüfte Fassung nur ändert, hat sie damit noch nicht freigegeben.
            var release = may && (before is null || script.ReleasedId == script.CurrentId);
            version = await AddAsync(script, json, Line(form.Note, 500), "", "", null, now, ct);
            if (release) (script.ReleasedId, version.ReleasedUtc, version.ReleasedBy) = (version.Id, now, Actor);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        await ReloadAsync(ct);
        var note = version is null ? "" : $"Fassung {version.Number}" + (version.ReleasedUtc is null ? ", muss noch freigegeben werden" : "");
        await audit.WriteAsync(fresh ? "script.create" : "script.update", Target(script), note, ct);
        return (script, null);
    }

    private async Task<ScriptVersionEntity> AddAsync(ScriptEntity script, string json, string note, string hash, string commit, DateTimeOffset? at, DateTimeOffset now, CancellationToken ct)
    {
        var number = await db.ScriptVersions.Where(v => v.ScriptId == script.Id).MaxAsync(v => (int?)v.Number, ct) ?? 0;
        var version = new ScriptVersionEntity { Id = Guid.CreateVersion7(), ScriptId = script.Id, Number = number + 1, DefinitionJson = json, Note = note, Hash = hash, Commit = commit, CommitUtc = at, CreatedUtc = now, CreatedBy = Actor };
        db.ScriptVersions.Add(version);
        await db.SaveChangesAsync(ct);
        script.CurrentId = version.Id;
        return version;
    }

    /// <summary>Freigabe durch einen Menschen in der Oberfläche.</summary>
    /// <param name="version">Fassung, die er gelesen hat. Kam inzwischen eine neuere, bleibt die gesperrt.</param>
    public async Task<string?> ReleaseAsync(Guid id, Guid version, CancellationToken ct)
    {
        if (!await MayReleaseAsync(ct)) return "Freigeben kann nur, wer das Recht dazu hat, und nur in der Oberfläche.";
        if (await db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } script || await db.ScriptVersions.FirstOrDefaultAsync(v => v.Id == version && v.ScriptId == id, ct) is not { } v) return Missing;
        (script.ReleasedId, v.ReleasedUtc, v.ReleasedBy) = (v.Id, time.GetUtcNow(), Actor);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync("script.release", Target(script), $"Fassung {v.Number}" + (v.Commit.Length > 0 ? $", Stand {v.Commit[..Math.Min(7, v.Commit.Length)]}" : ""), ct);
        return null;
    }

    /// <summary>Nimmt die Freigabe zurück. Jobs und Checks mit dem Skript laufen dann nicht mehr.</summary>
    public async Task<string?> LockAsync(Guid id, CancellationToken ct)
    {
        if (await db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } script) return Missing;
        if (script.ReleasedId is null) return null;
        script.ReleasedId = null;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync("script.lock", Target(script), ct: ct);
        return null;
    }

    /// <summary>„Diese Fassung überspringen“: Es bleibt bei der freigegebenen, die übersprungene steht unter „Frühere Fassungen“.</summary>
    public async Task<string?> SkipAsync(Guid id, CancellationToken ct)
    {
        if (await db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } script) return Missing;
        if (script.ReleasedId is null) return "Es gibt noch keine freigegebene Fassung, bei der es bleiben könnte.";
        if (script.ReleasedId == script.CurrentId) return null;
        var number = await db.ScriptVersions.Where(v => v.Id == script.CurrentId).Select(v => v.Number).FirstOrDefaultAsync(ct);
        script.CurrentId = script.ReleasedId;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync("script.skip", Target(script), $"Fassung {number}", ct);
        return null;
    }

    /// <summary>Holt eine frühere Fassung zurück, als neue Fassung.</summary>
    public async Task<string?> RestoreAsync(Guid id, Guid version, CancellationToken ct)
    {
        if (await db.Scripts.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } script || await db.ScriptVersions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == version && v.ScriptId == id, ct) is not { } old) return Missing;
        if (script.CurrentId == version) return null;
        // Was schon einmal freigegeben war, braucht keine neue Prüfung.
        var release = old.ReleasedUtc is not null && await MayReleaseAsync(ct);
        var now = time.GetUtcNow();
        var fresh = await AddAsync(script, old.DefinitionJson, $"Wie Fassung {old.Number}", old.Hash, old.Commit, old.CommitUtc, now, ct);
        if (release) (script.ReleasedId, fresh.ReleasedUtc, fresh.ReleasedBy) = (fresh.Id, now, Actor);
        (script.UpdatedUtc, script.UpdatedBy) = (now, Actor);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync("script.update", Target(script), $"Fassung {fresh.Number}, wieder wie Fassung {old.Number}", ct);
        return null;
    }

    /// <summary>Nimmt eine Datei von außen auf. Gibt es das Skript schon, wird daraus eine neue Fassung.</summary>
    /// <param name="original">Text der Datei, so wie sie dort liegt.</param>
    /// <returns>Fresh: neu, Changed: neue Fassung. Beides false = es war schon da.</returns>
    public async Task<(ScriptEntity? Script, bool Fresh, bool Changed, string? Problem)> ImportAsync(ReadScript read, string original, ImportOrigin from, Guid? category, bool? forChecks, bool? forJobs, CancellationToken ct, bool reload = true, bool? forWorkflows = null)
    {
        var (definition, problem) = ScriptRules.Check(Strip(read.Definition), strict: false);
        if (definition is null) return (null, false, false, problem);
        var (hash, now) = (HashOf(original), time.GetUtcNow());
        var script = read.Meta is { } meta ? await db.Scripts.FirstOrDefaultAsync(s => s.Key == meta.Key, ct) : null;
        script ??= from.Source is { } source ? await db.Scripts.FirstOrDefaultAsync(s => s.SourceId == source && s.Path == from.Path, ct) : null;
        if (script is not null)
        {
            if (await db.ScriptVersions.Where(v => v.ScriptId == script.Id && v.Hash != "").OrderByDescending(v => v.Number).Select(v => v.Hash).FirstOrDefaultAsync(ct) == hash) return (script, false, false, null);
            if (script.Origin == "own" && from.Kind != "own") return (script, false, false, $"„{script.Name}“ mit derselben Kennung hast du selbst geschrieben. Es bleibt, wie es ist.");
            // Was hier ergänzt wurde, bleibt, solange die neue Fassung keine eigenen Angaben mitbringt.
            if (read.Meta is null && script.CurrentId is { } now0 && await db.ScriptVersions.AsNoTracking().Where(v => v.Id == now0).Select(v => v.DefinitionJson).FirstOrDefaultAsync(ct) is { } json) definition = Merge(ScriptDefinition.Parse(json), definition);
            var version = await AddAsync(script, definition.ToJson(), read.Note, hash, from.Commit, from.CommitUtc, now, ct);
            (script.License, script.UpdatedUtc, script.UpdatedBy) = (Clip(from.License, 100), now, Actor);
            await db.SaveChangesAsync(ct);
            if (reload) await ReloadAsync(ct);
            await audit.WriteAsync("script.newer", Target(script), $"Fassung {version.Number}, muss noch freigegeben werden", ct);
            return (script, false, true, null);
        }
        var name = Line(read.Name, ScriptRules.MaxName - 6) is { Length: > 0 } n ? n : ScriptReader.NameOf(from.Path);
        var taken = (await db.Scripts.Where(s => s.Name.ToLower().StartsWith(name.ToLower())).Select(s => s.Name).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 2; taken.Contains(name); i++) name = $"{Line(read.Name, ScriptRules.MaxName - 6)} ({i})";
        script = new()
        {
            Id = Guid.CreateVersion7(), Key = read.Meta?.Key ?? Guid.NewGuid(), Name = name, Description = Clip(read.Description.Trim(), ScriptRules.MaxDescription), CategoryId = category, ForChecks = forChecks ?? read.Meta?.Checks ?? false,
            ForJobs = forJobs ?? read.Meta?.Jobs ?? false, ForWorkflows = forWorkflows ?? forJobs ?? read.Meta?.Workflows ?? read.Meta?.Jobs ?? false, SourceId = from.Source, Origin = from.Kind, OriginName = Clip(from.Name, 200), Path = Clip(from.Path, 400), License = Clip(from.License, 100),
            Author = Line(from.Author.Length > 0 ? from.Author : read.Author, 100), CreatedUtc = now, CreatedBy = Actor, UpdatedUtc = now, UpdatedBy = Actor,
        };
        db.Scripts.Add(script);
        await db.SaveChangesAsync(ct);
        await AddAsync(script, definition.ToJson(), read.Note, hash, from.Commit, from.CommitUtc, now, ct);
        await db.SaveChangesAsync(ct);
        if (reload) await ReloadAsync(ct);
        await audit.WriteAsync("script.import", Target(script), string.Join(", ", new[] { from.Name, from.Path, from.License }.Where(t => t.Length > 0)), ct);
        return (script, true, false, null);
    }

    /// <summary>Verweise auf dieses Bastion haben in einem fremden Skript nichts verloren, und umgekehrt auch nicht.</summary>
    internal static ScriptDefinition Strip(ScriptDefinition d) => d with
    {
        Inputs = [.. (d.Inputs ?? []).Where(i => i is not null).Select(i => i with { Field = "", Default = i.Type == ScriptTypes.Password ? "" : i.Default })],
        Outputs = [.. (d.Outputs ?? []).Where(o => o is not null).Select(o => o with { Field = "" })],
        Heal = new(),
    };

    /// <summary>Neues Skript mit den Angaben, die hier gemacht wurden.</summary>
    internal static ScriptDefinition Merge(ScriptDefinition mine, ScriptDefinition fresh)
    {
        List<ScriptInput> inputs = [.. fresh.Inputs.Select(i => mine.Inputs.FirstOrDefault(m => m.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase)) ?? i), .. mine.Inputs.Where(m => !fresh.Inputs.Any(i => i.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)) && fresh.Script.Contains(m.Name, StringComparison.OrdinalIgnoreCase))];
        return mine with { Script = fresh.Script, Inputs = inputs, Mask = [.. mine.Mask.Where(f => inputs.Any(i => i.Name.Equals(f.Input, StringComparison.OrdinalIgnoreCase)))] };
    }

    /// <returns>Gelöschte Skripte oder das Problem.</returns>
    public async Task<(int Count, string? Problem)> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var scripts = await db.Scripts.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        var places = await PlacesAsync(ct);
        foreach (var s in scripts)
            if (places.GetValueOrDefault(s.Id) is { Count: > 0 } p) return (0, $"„{s.Name}“ wird noch benutzt: {string.Join(", ", p.Jobs.Concat(p.Checks).Concat(p.Heals).Take(5))}. Nimm es dort zuerst heraus.");
        foreach (var s in scripts) (s.CurrentId, s.ReleasedId) = (null, null);
        await db.SaveChangesAsync(ct);
        db.Scripts.RemoveRange(scripts);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        foreach (var s in scripts) await audit.WriteAsync("script.delete", Target(s), ct: ct);
        return (scripts.Count, null);
    }

    /// <summary>Ändert Kategorie oder Einsatz mehrerer Skripte.</summary>
    public async Task<int> ArrangeAsync(IReadOnlyCollection<Guid> ids, bool setCategory, Guid? category, bool? forChecks, bool? forJobs, CancellationToken ct, bool? forWorkflows = null)
    {
        if (setCategory && category is { } c && !await db.ScriptCategories.AnyAsync(x => x.Id == c, ct)) return 0;
        var scripts = await db.Scripts.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        foreach (var s in scripts)
        {
            if (setCategory) s.CategoryId = category;
            (s.ForChecks, s.ForJobs, s.ForWorkflows) = (forChecks ?? s.ForChecks, forJobs ?? s.ForJobs, forWorkflows ?? s.ForWorkflows);
        }
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        foreach (var s in scripts) await audit.WriteAsync("script.update", Target(s), "", ct);
        return scripts.Count;
    }

    // ---- Kategorien ----
    public async Task<(Guid? Id, string? Problem)> SaveCategoryAsync(Guid? id, string? name, CancellationToken ct)
    {
        var text = Line(name, 64);
        if (text.Length == 0) return (null, "Bitte einen Namen angeben.");
        if (await db.ScriptCategories.AnyAsync(c => c.Id != id && c.Name.ToLower() == text.ToLower(), ct)) return (null, $"Eine Kategorie „{text}“ gibt es schon.");
        var row = id is null ? null : await db.ScriptCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (id is not null && row is null) return (null, "Die Kategorie gibt es nicht mehr.");
        if (row is null) db.ScriptCategories.Add(row = new() { Id = Guid.CreateVersion7() });
        row.Name = text;
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync(id is null ? "scriptcategory.create" : "scriptcategory.update", new AuditTarget("scriptcategory", text) { Id = row.Id }, ct: ct);
        return (row.Id, null);
    }

    /// <summary>Die Skripte darin bleiben und stehen danach unter „Ohne Kategorie“.</summary>
    public async Task<bool> DeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        if (await db.ScriptCategories.FirstOrDefaultAsync(c => c.Id == id, ct) is not { } row) return false;
        db.ScriptCategories.Remove(row);
        await db.SaveChangesAsync(ct);
        await ReloadAsync(ct);
        await audit.WriteAsync("scriptcategory.delete", new AuditTarget("scriptcategory", row.Name) { Id = id }, ct: ct);
        return true;
    }

    // ---- Verwendung ----
    /// <summary>Nach jeder Änderung: Jobs kennen Name und Betriebssysteme ihres Skripts, Checks zeigen, warum sie gerade nicht laufen.</summary>
    public async Task ReloadAsync(CancellationToken ct)
    {
        await index.LoadAsync(db, ct);
        var changed = false;
        foreach (var job in await db.Jobs.Where(j => j.Kind == Jobs.JobKinds.Script).ToListAsync(ct))
        {
            var o = Jobs.JobRules.Options(job);
            if (index.Find(o.ScriptId) is not { } script) continue;
            var json = Jobs.JobRules.ToJson(o with { ScriptName = script.Name, ScriptOs = script.Definition?.Platforms ?? o.ScriptOs });
            if (json == job.OptionsJson) continue;
            (job.OptionsJson, changed) = (json, true);
        }
        if (changed)
        {
            await db.SaveChangesAsync(ct);
            await jobs.ChangedAsync(db);
        }
        checks.Touch();
    }

    public async Task<Dictionary<Guid, ScriptPlaces>> PlacesAsync(CancellationToken ct)
    {
        Dictionary<Guid, (List<string> Jobs, List<string> Checks, List<string> Heals)> found = [];
        (List<string> Jobs, List<string> Checks, List<string> Heals) At(Guid id) => found.TryGetValue(id, out var f) ? f : found[id] = ([], [], []);
        foreach (var job in await db.Jobs.AsNoTracking().Where(j => j.Kind == Jobs.JobKinds.Script).Select(j => new { j.Name, j.OptionsJson }).ToListAsync(ct))
            if (Jobs.JobRules.Options(new() { OptionsJson = job.OptionsJson }).ScriptId is { } id) At(id).Jobs.Add($"Job „{job.Name}“");
        foreach (var check in await db.Checks.AsNoTracking().Where(c => c.Sensor == ScriptChecks.SensorId).Select(c => new { c.Name, c.SettingsJson, c.PackageId, Package = db.CheckPackages.Where(p => p.Id == c.PackageId).Select(p => p.Name).FirstOrDefault() }).ToListAsync(ct))
            if (Guid.TryParse(CheckEntity.Read<string>(check.SettingsJson).GetValueOrDefault(ScriptChecks.ScriptField), out var id)) At(id).Checks.Add(check.Package is null ? $"Check „{check.Name}“" : $"Check-Paket „{check.Package}“");
        foreach (var s in index.All) if (s.Definition?.Heal is { Enabled: true, Script: { } heal }) At(heal).Heals.Add($"Selbstheilung von „{s.Name}“");
        return found.ToDictionary(f => f.Key, f => new ScriptPlaces([.. f.Value.Jobs.Distinct()], [.. f.Value.Checks.Distinct()], [.. f.Value.Heals.Distinct()]));
    }
}
