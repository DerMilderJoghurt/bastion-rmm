using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Raw = Bastion.Server.Pages.Jobs.IndexModel.Raw;

namespace Bastion.Server.Pages.Scripts;

/// <summary>
/// Bibliothek (ab 0.111.0): Skripte mit Kategorien, Quellen auf GitHub und SNMP-Vorlagen. Gezeichnet wird alles in library.js.
/// Freigeben geht nur hier in der Oberfläche, nie über API oder MCP, siehe <see cref="ScriptLibrary"/>.
/// </summary>
[RequirePermission(Permissions.LibraryView)]
public sealed partial class IndexModel(BastionDbContext db, UserAccess userAccess, ScriptLibrary library, ScriptIndex index, ScriptSources sources, ScriptLauncher launcher, ScriptBatches batches, RemoteGate gate, AgentConnectionTracker tracker, AuditLog audit, TimeProvider time) : PageModel
{
    public static readonly IReadOnlyList<(string Key, string Label, string Icon)> Tabs =
    [
        ("scripts", "Skripte", "M8 7l-5 5 5 5M16 7l5 5-5 5M13.500 5l-3 14"),
        ("sources", "Quellen", "M6 4v10M6 14a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM18 4a3 3 0 1 0 0 6 3 3 0 0 0 0-6zM18 10c0 4-6 4-9 5"),
        ("snmp", "SNMP-Vorlagen", "M4 14h16v5H4zM12 14V9M8.500 9a5 5 0 0 1 7 0M6 6.500a8.500 8.500 0 0 1 12 0M7 16.500h.01"),
    ];

    public string Tab { get; private set; } = "scripts";
    public IReadOnlyDictionary<string, int> Count { get; private set; } = new Dictionary<string, int>();

    public async Task OnGetAsync(string? tab, CancellationToken ct)
    {
        if (Tabs.Any(t => t.Key == tab)) Tab = tab!;
        Count = new Dictionary<string, int> { ["scripts"] = await db.Scripts.CountAsync(ct), ["sources"] = await db.ScriptSources.CountAsync(ct), ["snmp"] = await db.SnmpTemplates.CountAsync(ct) };
    }

    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private static JsonResult Denied(string right) => new(new { ok = false, message = Texts.Say($"Dafür fehlt das Recht „{Permissions.LabelOf(right)}“.") }) { StatusCode = StatusCodes.Status403Forbidden };
    private async Task<bool> MayAsync(string right, CancellationToken ct) => (await userAccess.GetAsync(ct)).HasGlobal(right);
    private static long Ms(DateTimeOffset at) => at.ToUnixTimeMilliseconds();
    private static long? Ms(DateTimeOffset? at) => at?.ToUnixTimeMilliseconds();
    private static List<Guid> Ids(string? list) => [.. (list ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Guid.TryParse(x, out var id) ? id : default).Where(id => id != default).Distinct()];
    private static Raw Say(string text) => new(text);

    // ---------- Liste ----------

    /// <summary>Alle Skripte ohne ihren Quelltext und die Kategorien.</summary>
    public async Task<IActionResult> OnGetScriptsAsync(CancellationToken ct)
    {
        var rows = await db.Scripts.AsNoTracking().Include(s => s.Current).OrderBy(s => s.Name).ToListAsync(ct);
        var places = await library.PlacesAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            categories = (await db.ScriptCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Select(c => new { c.Id, c.Name }),
            scripts = rows.Select(s =>
            {
                var d = ScriptDefinition.Parse(s.Current?.DefinitionJson);
                var p = places.GetValueOrDefault(s.Id);
                return new
                {
                    s.Id, s.Name, description = Say(s.Description), category = s.CategoryId, d.Shell, d.Language, platforms = d.Platforms, checks = s.ForChecks, jobs = s.ForJobs, workflows = s.ForWorkflows, inputs = d.Inputs.Count, s.Origin, originName = Say(s.OriginName), s.State,
                    author = Say(s.Author), license = Say(s.License), usedJobs = p?.Jobs.Select(Say) ?? [], usedChecks = p?.Checks.Select(Say) ?? [], usedHeals = p?.Heals.Select(Say) ?? [], updated = Ms(s.UpdatedUtc), by = s.UpdatedBy,
                };
            }),
        });
    }

    /// <summary>Sucht auch im Quelltext.</summary>
    public async Task<IActionResult> OnGetFindAsync(string? q, CancellationToken ct)
    {
        var words = (q ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(10).ToList();
        if (words.Count == 0) return new JsonResult(new { ok = true, ids = Array.Empty<Guid>() });
        List<Guid> ids = [];
        await foreach (var s in db.Scripts.AsNoTracking().Where(s => s.Current != null).Select(s => new { s.Id, s.Current!.DefinitionJson }).AsAsyncEnumerable().WithCancellation(ct))
            if (ScriptDefinition.Parse(s.DefinitionJson).Script is var text && words.TrueForAll(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))) ids.Add(s.Id);
        return new JsonResult(new { ok = true, ids });
    }

    // ---------- Ein Skript ----------

    private static object VersionOf(ScriptVersionEntity v, ScriptEntity s) => new
    {
        v.Id, v.Number, note = Say(v.Note), v.Commit, committed = Ms(v.CommitUtc), created = Ms(v.CreatedUtc), by = v.CreatedBy, released = Ms(v.ReleasedUtc), releasedBy = Say(v.ReleasedBy ?? ""), current = v.Id == s.CurrentId, active = v.Id == s.ReleasedId,
    };

    /// <param name="version">Eine frühere Fassung statt der neuesten.</param>
    public async Task<IActionResult> OnGetScriptAsync(Guid id, Guid? version, CancellationToken ct)
    {
        if (await db.Scripts.AsNoTracking().Include(s => s.Source).FirstOrDefaultAsync(s => s.Id == id, ct) is not { } s) return Answer(false, ScriptLibrary.Missing);
        var versions = await db.ScriptVersions.AsNoTracking().Where(v => v.ScriptId == id).OrderByDescending(v => v.Number).ToListAsync(ct);
        if (versions.Find(v => v.Id == (version ?? s.CurrentId)) is not { } shown) return Answer(false, "Diese Fassung gibt es nicht mehr.");
        var places = (await library.PlacesAsync(ct)).GetValueOrDefault(id);
        return new JsonResult(new
        {
            ok = true, s.Id, identity = s.Key, s.Name, description = Say(s.Description), category = s.CategoryId, checks = s.ForChecks, jobs = s.ForJobs, workflows = s.ForWorkflows, s.Origin, originName = Say(s.OriginName), path = s.Path, license = Say(s.License), author = Say(s.Author),
            shared = await db.CommunityShares.AnyAsync(x => x.Kind == "script" && x.Local == id.ToString() && x.State == CommunityShareEntity.Published, ct),
            link = s.Source is { } from ? SourceAddress.Link(from, s.Path) : null, s.State, updated = Ms(s.UpdatedUtc), by = s.UpdatedBy, definition = ScriptDefinition.Parse(shown.DefinitionJson).Shown(), version = shown.Id, shown.Number,
            versions = versions.Select(v => VersionOf(v, s)), places = places is null ? [] : places.Jobs.Concat(places.Checks).Concat(places.Heals).Select(Say),
        });
    }

    /// <summary>Alles zum Prüfen: Quelltext, Hinweise und, wenn es schon eine freigegebene Fassung gibt, der Vergleich mit ihr.</summary>
    public async Task<IActionResult> OnGetReviewAsync(Guid id, CancellationToken ct)
    {
        if (await db.Scripts.AsNoTracking().Include(s => s.Source).Include(s => s.Current).Include(s => s.Release).FirstOrDefaultAsync(s => s.Id == id, ct) is not { Current: { } current } s) return Answer(false, ScriptLibrary.Missing);
        var now = ScriptDefinition.Parse(current.DefinitionJson);
        var old = s.Release is { } r && r.Id != current.Id ? ScriptDefinition.Parse(r.DefinitionJson) : null;
        var diff = old is null ? null : ScriptReview.Diff(old.Script, now.Script);
        var hints = ScriptReview.Hints(now.Script);
        // Beim Vergleich zählt nur, was neu ist.
        if (diff is not null) { var fresh = diff.Where(l => l.Kind == "add").Select(l => l.New).ToHashSet(); hints.RemoveAll(h => !fresh.Contains(h.Line)); }
        var places = (await library.PlacesAsync(ct)).GetValueOrDefault(id);
        return new JsonResult(new
        {
            ok = true, s.Id, s.Name, description = Say(s.Description), s.Origin, originName = Say(s.OriginName), path = s.Path, license = Say(s.License), author = Say(s.Author), link = s.Source is { } from ? SourceAddress.Link(from, s.Path) : null, s.State,
            definition = now.Shown(), now.Language, current = VersionOf(current, s), release = s.Release is { } rel && old is not null ? VersionOf(rel, s) : null, hints = hints.Select(h => new { h.Line, h.Text, more = Say(h.More) }),
            diff = diff?.Select(l => new { l.Kind, old = l.Old, @new = l.New, text = Say(l.Text) }), other = old is null ? [] : Changes(old, now), places = places is null ? [] : places.Jobs.Concat(places.Checks).Concat(places.Heals).Select(Say),
            mayRelease = await library.MayReleaseAsync(ct),
        });
    }

    /// <summary>Was sich neben dem Quelltext geändert hat.</summary>
    private static List<string> Changes(ScriptDefinition old, ScriptDefinition now)
    {
        List<string> list = [];
        if (old.Language != now.Language) list.Add($"Läuft mit {now.Language} statt {old.Language}");
        if (old.User != now.User) list.Add(now.User ? "Läuft jetzt als angemeldeter Benutzer" : "Läuft jetzt als SYSTEM");
        if (old.Seconds != now.Seconds) list.Add($"Höchstdauer {now.Seconds} statt {old.Seconds} Sekunden");
        if (!old.Platforms.SequenceEqual(now.Platforms)) list.Add("Andere Betriebssysteme");
        if ((old.Ok, old.Warning, old.Bad) != (now.Ok, now.Warning, now.Bad)) list.Add("Andere Rückgabewerte");
        list.AddRange(now.Inputs.Where(i => old.Inputs.All(o => o.Name != i.Name)).Select(i => $"Neue Eingabe „{i.Label}“"));
        list.AddRange(old.Inputs.Where(o => now.Inputs.All(i => o.Name != i.Name)).Select(o => $"Eingabe „{o.Label}“ entfällt"));
        list.AddRange(now.Inputs.Where(i => old.Inputs.FirstOrDefault(o => o.Name == i.Name) is { } o && JsonSerializer.Serialize(o) != JsonSerializer.Serialize(i)).Select(i => $"Eingabe „{i.Label}“ geändert"));
        if (JsonSerializer.Serialize(old.Outputs) != JsonSerializer.Serialize(now.Outputs)) list.Add("Rückgaben geändert");
        if (JsonSerializer.Serialize(old.Heal) != JsonSerializer.Serialize(now.Heal)) list.Add("Selbstheilung geändert");
        if (JsonSerializer.Serialize(old.Mask) != JsonSerializer.Serialize(now.Mask) || JsonSerializer.Serialize(old.View) != JsonSerializer.Serialize(now.View)) list.Add("Anzeige geändert");
        return list;
    }

    /// <summary>Eigene Felder und Skripte, die im Editor zur Wahl stehen.</summary>
    public async Task<IActionResult> OnGetChoicesAsync(CancellationToken ct)
    {
        var fields = await db.CustomFields.AsNoTracking().OrderBy(f => f.Name).ToListAsync(ct);
        return new JsonResult(new
        {
            ok = true,
            fields = fields.Select(f => new { key = f.TechName, f.Name, f.Type, f.Targets, fill = FieldScripts.Allowed(f.Type) && f.Targets.Exists(t => t is not ("customer" or "site")) }),
            heals = index.All.Where(s => ScriptIndex.UnusableForHealing(s) is null).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Select(s => new { s.Id, s.Name, s.Category, s.Definition!.Language, platforms = s.Definition.Platforms, checks = s.ForChecks, jobs = s.ForJobs }),
            categories = await db.ScriptCategories.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct),
        });
    }

    // ---------- Ändern ----------

    /// <param name="Script">Vorhandenes Skript, leer = neues.</param>
    /// <param name="Definition">Beim Ändern reicht, was sich ändert.</param>
    public sealed record ScriptInputForm(Guid? Script, string? Name, string? Description, JsonElement? Category, bool? Checks, bool? Jobs, JsonObject? Definition, string? Note, Guid? Identity, bool? Workflows = null);

    public async Task<IActionResult> OnPostSaveAsync([FromBody] ScriptInputForm input, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryEdit, ct)) return Denied(Permissions.LibraryEdit);
        var (script, problem) = await SaveAsync(input, ct);
        return script is null ? Answer(false, problem!) : Answer(true, script.State == ScriptEntity.Released ? "Gespeichert." : "Gespeichert, muss aber noch geprüft und freigegeben werden. Bis dahin läuft es nicht.", new { id = script.Id, state = script.State });
    }

    private async Task<(ScriptEntity? Script, string? Problem)> SaveAsync(ScriptInputForm input, CancellationToken ct)
    {
        var before = input.Script is { } id ? await db.Scripts.AsNoTracking().Include(s => s.Current).FirstOrDefaultAsync(s => s.Id == id, ct) : null;
        if (input.Script is not null && before is null) return (null, ScriptLibrary.Missing);
        var definition = before?.Current is { } c ? JsonSerializer.SerializeToNode(ScriptDefinition.Parse(c.DefinitionJson), JsonSerializerOptions.Web)!.AsObject() : [];
        foreach (var (name, value) in input.Definition ?? []) definition[definition.FirstOrDefault(d => d.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key ?? name] = value?.DeepClone();
        ScriptDefinition wanted;
        try { wanted = definition.Deserialize<ScriptDefinition>(JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return (null, "Die Angaben zum Skript lassen sich nicht lesen."); }
        Guid? category = input.Category is { ValueKind: JsonValueKind.String } text ? Guid.TryParse(text.GetString(), out var g) ? g : null : input.Category is null ? before?.CategoryId : null;
        return await library.SaveAsync(input.Script, new(input.Name ?? before?.Name, input.Description ?? before?.Description, category, input.Checks ?? before?.ForChecks ?? false, input.Jobs ?? before?.ForJobs ?? false, wanted, input.Note, input.Identity, input.Workflows), ct);
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? ids, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryDelete, ct)) return Denied(Permissions.LibraryDelete);
        var (count, problem) = await library.DeleteAsync(Ids(ids), ct);
        return problem is not null ? Answer(false, problem) : count == 0 ? Answer(false, ScriptLibrary.Missing) : Answer(true, count == 1 ? "Skript gelöscht." : $"{count} Skripte gelöscht.");
    }

    /// <summary>Kategorie oder Einsatz mehrerer Skripte.</summary>
    /// <param name="category">Leer = ändern lassen, „none“ = ohne Kategorie.</param>
    public async Task<IActionResult> OnPostArrangeAsync(string? ids, string? category, bool? checks, bool? jobs, bool? workflows, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryEdit, ct)) return Denied(Permissions.LibraryEdit);
        var to = Guid.TryParse(category, out var id) ? id : (Guid?)null;
        if (to is null && category is { Length: > 0 } and not "none") return Answer(false, "Die Kategorie gibt es nicht mehr.");
        var count = await library.ArrangeAsync(Ids(ids), !string.IsNullOrEmpty(category), to, checks, jobs, ct, workflows);
        return count == 0 ? Answer(false, ScriptLibrary.Missing) : Answer(true, "Gespeichert.");
    }

    public async Task<IActionResult> OnPostReleaseAsync(Guid id, Guid version, CancellationToken ct)
        => await library.ReleaseAsync(id, version, ct) is { } problem ? Answer(false, problem) : Answer(true, "Freigegeben.");
    public async Task<IActionResult> OnPostLockAsync(Guid id, CancellationToken ct)
        => !await MayAsync(Permissions.LibraryRelease, ct) ? Denied(Permissions.LibraryRelease) : await library.LockAsync(id, ct) is { } problem ? Answer(false, problem) : Answer(true, "Die Freigabe ist zurückgenommen. Das Skript läuft nicht mehr, bis es wieder jemand freigibt.");
    public async Task<IActionResult> OnPostSkipAsync(Guid id, CancellationToken ct)
        => !await MayAsync(Permissions.LibraryRelease, ct) ? Denied(Permissions.LibraryRelease) : await library.SkipAsync(id, ct) is { } problem ? Answer(false, problem) : Answer(true, "Übersprungen. Es bleibt bei der freigegebenen Fassung.");
    public async Task<IActionResult> OnPostRestoreAsync(Guid id, Guid version, CancellationToken ct)
        => !await MayAsync(Permissions.LibraryEdit, ct) ? Denied(Permissions.LibraryEdit) : await library.RestoreAsync(id, version, ct) is { } problem ? Answer(false, problem) : Answer(true, "Die frühere Fassung ist wieder da.");

    public async Task<IActionResult> OnPostCategoryAsync(Guid? id, string? name, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryCategories, ct)) return Denied(Permissions.LibraryCategories);
        var (saved, problem) = await library.SaveCategoryAsync(id, name, ct);
        return problem is not null ? Answer(false, problem) : Answer(true, "Gespeichert.", new { id = saved });
    }
    public async Task<IActionResult> OnPostDeleteCategoryAsync(Guid id, CancellationToken ct)
        => !await MayAsync(Permissions.LibraryCategories, ct) ? Denied(Permissions.LibraryCategories) : await library.DeleteCategoryAsync(id, ct) ? Answer(true, "Kategorie gelöscht.") : Answer(false, "Die Kategorie gibt es nicht mehr.");

    // ---------- Dateien ----------

    /// <param name="Data">Inhalt in Base64, oder <paramref name="Text"/>.</param>
    /// <param name="Shell">Von Hand gewählte Sprache, leer = erkennen.</param>
    public sealed record DroppedFile(string? Name, string? Data, string? Text, string? Shell);
    private const int MaxFiles = 100;

    /// <summary>Erkennt Sprache, Name, Beschreibung und Eingaben, ohne etwas zu speichern.</summary>
    public async Task<IActionResult> OnPostReadAsync([FromBody] DroppedFile[]? files, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryEdit, ct)) return Denied(Permissions.LibraryEdit);
        if (files is null or { Length: 0 }) return Answer(false, "Es ist keine Datei angekommen.");
        if (files.Length > MaxFiles) return Answer(false, $"Auf einmal gehen höchstens {MaxFiles} Dateien.");
        var known = await db.Scripts.AsNoTracking().Select(s => new { s.Id, s.Key, s.Name }).ToListAsync(ct);
        var categories = await db.ScriptCategories.AsNoTracking().ToListAsync(ct);
        List<object> list = [];
        foreach (var f in files)
        {
            var name = f.Name ?? "";
            string? text = f.Text, problem = null;
            if (text is null) try { text = ScriptReader.Decode(Convert.FromBase64String(f.Data ?? "")); } catch (FormatException) { }
            if (text is null) problem = "Das ist keine Textdatei.";
            else if (text.Length > ScriptSetupDto.MaxScript) problem = $"Ein Skript darf höchstens {ScriptSetupDto.MaxScript} Zeichen haben.";
            else if (text.Trim().Length == 0) problem = "Die Datei ist leer.";
            if (problem is not null) { list.Add(new { file = name, problem }); continue; }
            var shell = f.Shell is ScriptShells.PowerShell or ScriptShells.Cmd or ScriptShells.Bash ? f.Shell : null;
            var read = ScriptReader.Read(name, text!, shell);
            var first = text!.Split('\n', 2)[0].Trim();
            var how = read.Meta is not null ? "Angaben in der Datei" : shell is not null ? "Von Hand gewählt" : ScriptReader.Extensions.ContainsKey(Path.GetExtension(name)) ? "Dateiendung" : read.Sure ? "Erste Zeile" : "Vermutet aus dem Inhalt";
            var same = read.Meta is { } meta ? known.Find(k => k.Key == meta.Key) : null;
            list.Add(new
            {
                file = name, read.Name, description = Say(read.Description), definition = ScriptLibrary.Strip(read.Definition), sure = read.Sure, how, first = how == "Erste Zeile" ? Say(first.Length > 60 ? first[..60] : first) : null, identity = read.Meta?.Key,
                checks = read.Meta?.Checks, jobs = read.Meta?.Jobs, workflows = read.Meta?.Workflows ?? read.Meta?.Jobs, category = read.Meta is { } m ? categories.Find(c => c.Name.Equals(m.Category, StringComparison.OrdinalIgnoreCase))?.Id : null, known = same?.Id, knownName = same is null ? null : Say(same.Name),
            });
        }
        return new JsonResult(new { ok = true, files = list });
    }

    /// <summary>Legt mehrere Skripte an. Was nicht geht, steht unter „problems“.</summary>
    public async Task<IActionResult> OnPostAddAsync([FromBody] ScriptInputForm[]? scripts, CancellationToken ct)
    {
        if (!await MayAsync(Permissions.LibraryEdit, ct)) return Denied(Permissions.LibraryEdit);
        if (scripts is null or { Length: 0 }) return Answer(false, "Es ist kein Skript angekommen.");
        if (scripts.Length > MaxFiles) return Answer(false, $"Auf einmal gehen höchstens {MaxFiles} Dateien.");
        var (done, locked) = (0, 0);
        List<object> problems = [];
        for (var i = 0; i < scripts.Length; i++)
        {
            var (script, problem) = await SaveAsync(scripts[i], ct);
            if (script is null) { problems.Add(new { index = i, text = Texts.Say(problem!) }); continue; }
            done++;
            if (script.State != ScriptEntity.Released) locked++;
        }
        var text = done == 1 ? "Ein Skript angelegt." : $"{done} Skripte angelegt.";
        if (locked > 0) text += " Vor dem ersten Lauf muss es noch jemand prüfen und freigeben.";
        return Answer(done > 0, done > 0 ? text : "Es wurde kein Skript angelegt.", new { problems });
    }
}
