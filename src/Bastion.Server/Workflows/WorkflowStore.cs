using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.Library;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Was Browser, API und KI beim Speichern schicken.</summary>
public sealed record WorkflowInput(string? Name, string? Description, List<string>? Tags, int Minutes, WorkflowDefinition? Definition, int? Number = null, string? Kind = null, string? Note = null);

/// <summary>Speichern, Fassungen, Testlauf, Rückschau und Auswertung. Fehler für die Oberfläche kommen als <see cref="ArgumentException"/>.</summary>
public sealed class WorkflowStore(BastionDbContext db, WorkflowEngine engine, WorkflowVault vault, ScriptIndex scripts, ScriptVault scriptVault, AgentConnectionTracker tracker, TimeProvider time)
{
    public const int KeepVersions = 100;
    public const string Missing = "Den Workflow gibt es nicht mehr.";

    public static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    private static byte[] HashOf(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    public async Task<Func<string, WorkflowDefinition?>> OthersAsync(CancellationToken ct)
    {
        var all = (await db.Workflows.AsNoTracking().ToListAsync(ct)).ToDictionary(w => w.Id.ToString(), w => WorkflowDefinition.Parse(w.DefinitionJson), StringComparer.OrdinalIgnoreCase);
        return id => all.GetValueOrDefault(id);
    }

    /// <summary>Wirft, wenn jemandem ein Recht für einen der Schritte fehlt.</summary>
    private async Task AllowAsync(WorkflowDefinition d, EffectiveAccess access, CancellationToken ct)
    {
        var needs = WorkflowRules.Rights(d, await OthersAsync(ct));
        if (WorkflowRules.Lacks(access, needs, null, true) is not { } right) return;
        var step = needs.First(n => n.Right == right).Step;
        throw new ArgumentException($"{(step is null ? "Ein Auslöser" : $"Der Schritt „{WorkflowCatalog.StepOf(step.Kind)?.Label}“")} braucht das Recht „{Permissions.LabelOf(right)}“, das dir fehlt. Mit deinen Rechten läuft der Workflow.");
    }

    /// <summary>Eingaben von Skripten: Kennwörter verschlüsseln, Platzhalter stehen lassen, den Rest prüfen.</summary>
    private void Scripts(WorkflowDefinition d, WorkflowDefinition? before, bool confirm)
    {
        var known = (before?.Steps ?? []).Where(s => WorkflowCatalog.ScriptOf(s) is not null).GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var s in d.Steps.Where(s => s.Kind == WorkflowCatalog.Script || WorkflowCatalog.ScriptOf(s) is not null))
        {
            if (scripts.Find(WorkflowCatalog.ScriptOf(s)) is not { Definition: { } definition } script) { s.With.Remove("values"); continue; }
            var given = ScriptIndex.Parse(s.With.GetValueOrDefault("values"));
            var old = known.GetValueOrDefault(s.Id) is { } o && WorkflowCatalog.ScriptOf(o) == WorkflowCatalog.ScriptOf(s) ? ScriptIndex.Parse(o.With.GetValueOrDefault("values")) : [];
            Dictionary<string, ScriptValue> result = [];
            foreach (var input in definition.Inputs)
            {
                if (!given.TryGetValue(input.Name, out var value) || value.Mode is not (ScriptValue.Fixed or ScriptValue.Field)) continue;
                var filled = value.Mode == ScriptValue.Fixed && WorkflowText.Names(value.Value).Any();
                if (value.Mode == ScriptValue.Field || filled && input.Type != ScriptTypes.Password) { result[input.Name] = value with { Value = WorkflowText.Clip(value.Value, script.Block is null ? WorkflowRules.MaxText : Blocks.BlockCatalog.MaxValue) }; continue; }
                if (input.Type == ScriptTypes.Password)
                {
                    var text = value.Value == ScriptMask.Stars ? old.GetValueOrDefault(input.Name)?.Value ?? "" : value.Value;
                    if (filled && WorkflowText.Names(text).ToList() is not [var only]) throw new ArgumentException($"In „{input.Label}“ darf nur eine einzelne Eingabe vom Typ „Kennwort“ stehen, zum Beispiel {{Eingabe.kennwort}}.");
                    if (ScriptVault.Sealed(text) && old.GetValueOrDefault(input.Name)?.Value != text) text = "";
                    result[input.Name] = new(ScriptValue.Fixed, filled || ScriptVault.Sealed(text) ? text : scriptVault.Seal(script.Id, input.Name, text));
                    continue;
                }
                var (clean, problem) = ScriptTypes.Clean(input.Type, input.Label, value.Value, input.Options);
                if (problem is not null) throw new ArgumentException($"„{script.Name}“: {problem}");
                result[input.Name] = new(ScriptValue.Fixed, clean);
            }
            if (confirm && script.Block is { } block)
            {
                if (block.Inputs.FirstOrDefault(i => i.Required && i.Default.Length == 0 && !(result.GetValueOrDefault(i.Name)?.Value.Length > 0)) is { } empty) throw new ArgumentException($"„{block.Label}“: „{empty.Label}“ fehlt.");
                if (Blocks.BlockCatalog.Problem(block, result) is { } wrong) throw new ArgumentException($"„{block.Label}“: {wrong}");
            }
            s.With["values"] = ScriptIndex.Write(result);
        }
    }

    /// <summary>Für Browser, API und Fassungen: ohne Geheimes, auch in den Eingaben der Skripte.</summary>
    public WorkflowDefinition Shown(string json)
    {
        var d = WorkflowRules.Masked(WorkflowDefinition.Parse(json));
        foreach (var s in d.Steps.Where(s => s.With.ContainsKey("values")))
            s.With["values"] = ScriptIndex.Write(ScriptIndex.Mask(scripts.Find(WorkflowCatalog.ScriptOf(s))?.Definition, ScriptIndex.Parse(s.With["values"])));
        return d;
    }

    private async Task NameAsync(WorkflowEntity w, string? name, CancellationToken ct)
    {
        name = (name ?? "").Trim();
        if (name.Length is 0 or > WorkflowRules.MaxName) throw new ArgumentException(name.Length == 0 ? "Bitte einen Namen eingeben." : $"Der Name darf höchstens {WorkflowRules.MaxName} Zeichen haben.");
        if (await db.Workflows.AnyAsync(x => x.Id != w.Id && x.Name.ToLower() == name.ToLower(), ct)) throw new ArgumentException($"„{name}“ gibt es schon.");
        w.Name = name;
    }

    /// <param name="secrets">Woher verdeckte Geheimnisse kommen, sonst aus der jetzigen Fassung.</param>
    /// <param name="draft">Entwurf von API oder KI: bleibt aus und gilt als ungeprüft, eingeschaltet wird er nur in der Oberfläche.</param>
    public async Task<WorkflowEntity> SaveAsync(Guid? id, WorkflowInput input, EffectiveAccess access, Guid? user, string by, string? draft, CancellationToken ct, WorkflowDefinition? secrets = null)
    {
        var now = time.GetUtcNow();
        WorkflowEntity w;
        if (id is { } known)
        {
            w = await db.Workflows.FirstOrDefaultAsync(x => x.Id == known, ct) ?? throw new ArgumentException(Missing);
            if (input.Number is { } number && number != w.Number) throw new ArgumentException($"{w.UpdatedBy} hat inzwischen gespeichert. Lade die Seite neu, sonst ginge die andere Änderung verloren.");
        }
        else
        {
            w = new() { Id = Guid.NewGuid(), Key = Guid.NewGuid(), Kind = input.Kind == WorkflowEntity.Block ? WorkflowEntity.Block : WorkflowEntity.Whole, CreatedUtc = now, CreatedBy = by, Number = 0, Origin = draft ?? "own" };
            db.Workflows.Add(w);
        }
        await NameAsync(w, input.Name, ct);
        var before = secrets ?? (id is null ? null : WorkflowDefinition.Parse(w.DefinitionJson));
        var enabled = w.Enabled && draft is null;
        var clean = WorkflowRules.Clean(input.Definition ?? new(), w.Kind == WorkflowEntity.Block, before, vault, await AssignmentLoader.CustomTypesAsync(db, ct), enabled || w.Kind == WorkflowEntity.Block);
        Scripts(clean, before, enabled || w.Kind == WorkflowEntity.Block);
        await AllowAsync(clean, access, ct);
        await CircleAsync(w.Id, clean, ct);
        var json = clean.Json();
        // Wer nur Name oder Tags ändert, macht keine neue Fassung.
        if (json != w.DefinitionJson || w.Number == 0)
        {
            w.Number++;
            db.WorkflowVersions.Add(new() { Id = Guid.NewGuid(), WorkflowId = w.Id, Number = w.Number, Name = w.Name, DefinitionJson = json, Note = WorkflowText.Clip(input.Note?.Trim(), 300), SavedUtc = now, SavedBy = by });
        }
        (w.Description, w.Tags, w.Minutes, w.DefinitionJson) = (WorkflowText.Clip(input.Description?.Trim(), 1000), [.. (input.Tags ?? []).Select(t => t.Trim()).Where(t => t.Length is > 0 and <= 50).Distinct(StringComparer.OrdinalIgnoreCase).Take(20)], Math.Clamp(input.Minutes, 0, 10_000), json);
        (w.UpdatedUtc, w.UpdatedBy, w.OwnerId, w.Problem, w.Enabled) = (now, by, user, null, enabled);
        if (draft is not null) w.Unchecked = true;
        if (!clean.Triggers.Exists(t => t.Kind == WorkflowCatalog.Hook)) (w.HookHash, w.HookUtc) = (null, null);
        await db.SaveChangesAsync(ct);
        await db.WorkflowVersions.Where(v => v.WorkflowId == w.Id && v.Number <= w.Number - KeepVersions).ExecuteDeleteAsync(ct);
        return w;
    }

    /// <summary>Ein Baustein darf sich nicht selbst enthalten, auch nicht über andere.</summary>
    private async Task CircleAsync(Guid me, WorkflowDefinition d, CancellationToken ct)
    {
        var others = await OthersAsync(ct);
        HashSet<string> seen = [];
        bool Has(WorkflowDefinition x) => x.Steps.Where(s => s.Kind == WorkflowCatalog.Block).Select(s => s.With.GetValueOrDefault("block") ?? "").Any(b => b.Equals(me.ToString(), StringComparison.OrdinalIgnoreCase) || seen.Add(b) && others(b) is { } inner && Has(inner));
        if (Has(d)) throw new ArgumentException("Ein Baustein kann sich nicht selbst enthalten.");
    }

    public async Task<WorkflowEntity> SwitchAsync(Guid id, bool on, EffectiveAccess access, Guid? user, string by, CancellationToken ct)
    {
        var w = await db.Workflows.FirstOrDefaultAsync(x => x.Id == id && x.Kind == WorkflowEntity.Whole, ct) ?? throw new ArgumentException(Missing);
        if (on)
        {
            var d = WorkflowDefinition.Parse(w.DefinitionJson);
            // Noch einmal alles prüfen: Seit dem Speichern können Rechte, Skripte oder Felder weggefallen sein.
            WorkflowRules.Clean(d, false, d, vault, await AssignmentLoader.CustomTypesAsync(db, ct), true);
            await AllowAsync(d, access, ct);
            if (WorkflowRules.Missing(d, await WorkflowWords.LoadAsync(db, ct)) is [var first, ..]) throw new ArgumentException(first);
            (w.OwnerId, w.Unchecked, w.Problem) = (user, false, null);
        }
        (w.Enabled, w.UpdatedUtc, w.UpdatedBy) = (on, time.GetUtcNow(), by);
        if (!on) w.NextUtc = null;
        await db.SaveChangesAsync(ct);
        return w;
    }

    /// <summary>Welche Workflows diesen starten oder als Baustein benutzen.</summary>
    public async Task<List<string>> UsersOfAsync(Guid id, CancellationToken ct)
        => [.. (await db.Workflows.AsNoTracking().Where(w => w.Id != id).ToListAsync(ct)).Where(w => WorkflowDefinition.Parse(w.DefinitionJson).Steps.Any(s => (s.With.GetValueOrDefault("block") ?? s.With.GetValueOrDefault("workflow") ?? "").Equals(id.ToString(), StringComparison.OrdinalIgnoreCase))).Select(w => w.Name)];

    public async Task<string> DeleteAsync(Guid id, string by, CancellationToken ct)
    {
        var w = await db.Workflows.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new ArgumentException(Missing);
        if (await UsersOfAsync(id, ct) is { Count: > 0 } users) throw new ArgumentException($"„{w.Name}“ wird noch benutzt: {string.Join(", ", users.Take(5))}.");
        await engine.StopAsync(db, db.WorkflowRuns.Where(r => r.WorkflowId == id), by, ct);
        db.Workflows.Remove(w);
        await db.SaveChangesAsync(ct);
        return w.Name;
    }

    public async Task<WorkflowEntity> CopyAsync(Guid id, EffectiveAccess access, Guid? user, string by, CancellationToken ct)
    {
        var w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new ArgumentException(Missing);
        await AllowAsync(WorkflowDefinition.Parse(w.DefinitionJson), access, ct);
        var name = await FreeAsync($"{WorkflowText.Clip(w.Name, WorkflowRules.MaxName - 12)} (Kopie)", ct);
        var now = time.GetUtcNow();
        var copy = new WorkflowEntity { Id = Guid.NewGuid(), Key = Guid.NewGuid(), Kind = w.Kind, Name = name, Description = w.Description, Tags = [.. w.Tags], DefinitionJson = w.DefinitionJson, Minutes = w.Minutes, OwnerId = user, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by, Unchecked = w.Unchecked };
        db.Workflows.Add(copy);
        db.WorkflowVersions.Add(new() { Id = Guid.NewGuid(), WorkflowId = copy.Id, Number = 1, Name = name, DefinitionJson = copy.DefinitionJson, Note = $"Kopie von „{WorkflowText.Clip(w.Name, 200)}“", SavedUtc = now, SavedBy = by });
        await db.SaveChangesAsync(ct);
        return copy;
    }

    public async Task<string> FreeAsync(string name, CancellationToken ct)
    {
        var taken = (await db.Workflows.AsNoTracking().Select(w => w.Name).ToListAsync(ct)).Concat(db.Workflows.Local.Select(w => w.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = name;
        for (var i = 2; taken.Contains(free); i++) free = $"{WorkflowText.Clip(name, WorkflowRules.MaxName - 5)} {i}";
        return free;
    }

    /// <summary>Neuer Schlüssel für die Webadresse. Der alte gilt sofort nicht mehr.</summary>
    public async Task<string> HookAsync(Guid id, CancellationToken ct)
    {
        var w = await db.Workflows.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new ArgumentException(Missing);
        if (!WorkflowDefinition.Parse(w.DefinitionJson).Triggers.Exists(t => t.Kind == WorkflowCatalog.Hook)) throw new ArgumentException("Füge zuerst den Auslöser „Webadresse“ hinzu und speichere.");
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        (w.HookHash, w.HookUtc) = (HashOf(secret), time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return $"/hooks/workflows/{w.Id:N}/{secret}";
    }
    public static bool Opens(WorkflowEntity w, string secret) => w.HookHash is { } hash && CryptographicOperations.FixedTimeEquals(hash, HashOf(secret));

    // ---- Import ----

    public sealed record Imported(Guid Id, string Name, IReadOnlyList<string> Missing);

    /// <summary>Legt alles aus einer Datei an, ausgeschaltet. Dasselbe noch einmal wird eine eigene Kopie.</summary>
    public async Task<List<Imported>> ImportAsync(WorkflowTransfer.File file, string origin, string by, CancellationToken ct, Sharing.PortableNames? names = null)
    {
        names ??= await Sharing.PortableNames.LoadAsync(db, ct);
        var fields = await AssignmentLoader.CustomTypesAsync(db, ct);
        var items = file.Workflows!;
        var ids = items.Select(_ => Guid.NewGuid()).ToList();
        Dictionary<string, Guid> inside = new(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++) inside[items[i].Name.Trim()] = ids[i];
        List<Imported> result = [];
        var now = time.GetUtcNow();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var missing = WorkflowTransfer.In(item.Definition, names, inside);
            var block = item.Kind == WorkflowEntity.Block;
            var d = WorkflowRules.Clean(item.Definition, block, null, vault, fields, false);
            Scripts(d, null, false);
            var w = new WorkflowEntity
            {
                Id = ids[i], Key = item.Key == Guid.Empty || await db.Workflows.AnyAsync(x => x.Key == item.Key, ct) ? Guid.NewGuid() : item.Key, Kind = block ? WorkflowEntity.Block : WorkflowEntity.Whole, Name = await FreeAsync(WorkflowText.Clip(item.Name.Trim(), WorkflowRules.MaxName), ct), Description = WorkflowText.Clip(item.Description, 1000),
                Tags = [.. (item.Tags ?? []).Where(t => t.Length is > 0 and <= 50).Take(20)], Minutes = Math.Clamp(item.Minutes, 0, 10_000), DefinitionJson = d.Json(), Unchecked = true, Origin = origin, CreatedUtc = now, CreatedBy = by, UpdatedUtc = now, UpdatedBy = by,
            };
            db.Workflows.Add(w);
            db.WorkflowVersions.Add(new() { Id = Guid.NewGuid(), WorkflowId = w.Id, Number = 1, Name = w.Name, DefinitionJson = w.DefinitionJson, Note = "Importiert", SavedUtc = now, SavedBy = by });
            result.Add(new(w.Id, w.Name, missing));
        }
        await db.SaveChangesAsync(ct);
        return result;
    }

    // ---- Von Hand starten ----

    /// <summary>Prüft die Antworten aus dem Formular.</summary>
    /// <param name="plain">Aus dem Agent-Fenster: Text darf nur aus harmlosen Zeichen bestehen.</param>
    public (Dictionary<string, string> Input, Dictionary<string, string> Secrets) Answers(WorkflowDefinition d, IReadOnlyDictionary<string, string>? given, bool plain = false)
    {
        Dictionary<string, string> input = [], secrets = [];
        foreach (var q in d.Questions)
        {
            var value = (given?.FirstOrDefault(g => g.Key.Equals(q.Key, StringComparison.OrdinalIgnoreCase)).Value ?? "").Replace("\0", "");
            if (q.Type != WorkflowQuestion.Password) value = value.Trim();
            if (value.Length > 1000) throw new ArgumentException($"„{q.Label}“ ist zu lang.");
            if (q.Type == WorkflowQuestion.Switch) value = value is "true" or "1" or "on" or "ja" ? "ja" : "nein";
            if (value.Length == 0) { if (q.Required) throw new ArgumentException($"Bitte „{q.Label}“ ausfüllen."); input[q.Key] = ""; continue; }
            if (q.Type == WorkflowQuestion.Choice && !q.Choices.Contains(value)) throw new ArgumentException($"„{value}“ steht bei „{q.Label}“ nicht zur Auswahl.");
            if (q.Type == WorkflowQuestion.Number && !decimal.TryParse(value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out _)) throw new ArgumentException($"„{q.Label}“ muss eine Zahl sein.");
            if (q.Type == WorkflowQuestion.Date && !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new ArgumentException($"„{q.Label}“ muss ein Datum sein.");
            if (plain && q.Type == WorkflowQuestion.Text && (value.Length > 100 || !value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or ',' or '_' or '-'))) throw new ArgumentException($"In „{q.Label}“ gehen nur Buchstaben, Ziffern, Leerzeichen und . , _ -");
            if (q.Type == WorkflowQuestion.Password) secrets[q.Key] = vault.Seal(value); else input[q.Key] = value;
        }
        return (input, secrets);
    }

    /// <summary>Startet einen Workflow für Geräte oder ohne. Wer startet, braucht selbst jedes Recht, das die Schritte brauchen.</summary>
    public async Task<List<WorkflowRunEntity>> StartAsync(Guid id, IReadOnlyCollection<Guid> devices, IReadOnlyDictionary<string, string>? given, EffectiveAccess access, string by, string trigger, CancellationToken ct)
    {
        var w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Kind == WorkflowEntity.Whole, ct) ?? throw new ArgumentException(Missing);
        if (w.Unchecked) throw new ArgumentException("Diesen Workflow hat noch niemand geprüft. Schalte ihn zuerst ein.");
        if (w.OwnerId is null) throw new ArgumentException("Speichere den Workflow zuerst neu, er gehört keinem Benutzer.");
        var d = WorkflowDefinition.Parse(w.DefinitionJson);
        WorkflowRules.Clean(d, false, d, vault, await AssignmentLoader.CustomTypesAsync(db, ct), true);
        if (devices.Count > d.MaxDevices) throw new ArgumentException($"{devices.Count} Geräte, erlaubt sind {d.MaxDevices} je Lauf. Die Grenze steht im Workflow.");
        var known = await WorkflowDevice.LoadAsync(db, devices, ct);
        if (known.Count != devices.Distinct().Count()) throw new ArgumentException("Eins der Geräte gibt es nicht mehr.");
        var needs = WorkflowRules.Rights(d, await OthersAsync(ct));
        foreach (var customer in devices.Count == 0 ? [null] : known.Values.Select(x => x.CustomerId).Distinct())
        {
            if (!(devices.Count == 0 ? access.HasAny(Permissions.WorkflowsRun) : access.Has(Permissions.WorkflowsRun, customer) && access.Has(Permissions.DevicesView, customer))) throw new ArgumentException($"Dafür fehlt das Recht „{Permissions.LabelOf(Permissions.WorkflowsRun)}“.");
            if (WorkflowRules.Lacks(access, needs, customer, devices.Count == 0) is { } right) throw new ArgumentException($"Dieser Workflow braucht das Recht „{Permissions.LabelOf(right)}“, das dir fehlt.");
        }
        var (input, secrets) = Answers(d, given);
        IReadOnlyList<WorkflowTarget> targets = devices.Count == 0 ? [new(null, trigger, "Von Hand gestartet")] : [.. known.Keys.Select(x => new WorkflowTarget(x, trigger, "Von Hand gestartet"))];
        var runs = await engine.AddAsync(db, w, targets, by, true, ct, input, secrets);
        await db.SaveChangesAsync(ct);
        engine.Signal();
        return runs;
    }

    // ---- Testlauf ----

    public sealed record TestLine(string Number, string Kind, string Title, string Text, string? Note, bool Bad);
    public sealed record TestRow(Guid? Id, bool Network, string Name, string Place, bool Online, string Branch, string Why, IReadOnlyList<TestLine> Steps);

    /// <summary>Was der Workflow mit den Geräten von jetzt machen würde. Es passiert nichts.</summary>
    public async Task<(List<TestRow> Rows, int Then, int Else, int Total)> TestAsync(WorkflowDefinition given, string name, IReadOnlyCollection<Guid>? only, EffectiveAccess access, CancellationToken ct)
    {
        var d = WorkflowRules.Clean(given, false, given, vault, await AssignmentLoader.CustomTypesAsync(db, ct), false);
        var words = await WorkflowWords.LoadAsync(db, ct);
        var blocks = await WorkflowEngine.BlocksAsync(db, ct);
        var agents = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => a.RemovalRequestedUtc == null);
        if (only is not null) agents = agents.Where(a => only.Contains(a.Id));
        var filters = d.Steps.Where(s => s is { Kind: WorkflowCatalog.Branch, If: not null }).Select(s => s.If!).Prepend(d.If ?? new FilterNode { Op = "and", Items = [] }).ToList();
        var matcher = await WorkflowMatcher.LoadAsync(db, filters, agents, null, ct);
        var hits = matcher.Devices.Select(x => (Device: x, Hit: matcher.Matches(filters[0], x.Id))).ToList();
        var shown = hits.Where(h => h.Hit || d.Else.Count > 0 || only is not null).OrderByDescending(h => h.Hit).ThenBy(h => h.Device.Name, StringComparer.CurrentCultureIgnoreCase).Take(200).ToList();
        var needs = (await db.Agents.AsNoTracking().Where(a => shown.Select(s => s.Device.Id).Contains(a.Id)).ToListAsync(ct)).ToDictionary(a => a.Id);
        List<TestRow> rows = [];
        foreach (var (device, hit) in shown)
        {
            var agent = needs[device.Id];
            var online = tracker.IsConnected(device.Id);
            var plan = WorkflowPlan.Of(hit ? d.Then : d.Else, blocks);
            string Fill(string text) => WorkflowText.Fill(text, n => n switch { "Gerät" => device.Name, "Kunde" => device.Customer ?? "", "Standort" => device.Site ?? "", "Betriebssystem" => device.Os, "Benutzer" => agent.LastUser ?? "", "Workflow" => name, "Datum" => time.GetLocalNow().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), _ => null });
            List<TestLine> lines = [];
            for (var i = 0; i < plan.Count && lines.Count < WorkflowRules.MaxSteps; i++)
            {
                var item = plan[i];
                if (item.Op == PlanItem.Goto) { i = item.Jump - 1; continue; }
                var s = item.Step!;
                var (title, more) = words.Step(s);
                if (item.Op == PlanItem.If)
                {
                    // Nach einem Wert entscheidet sich erst im Lauf, wie es weitergeht.
                    if (s.With.GetValueOrDefault("by") == "value") { lines.Add(new(item.Number, s.Kind, title, more, "Das entscheidet sich erst beim Lauf, hier steht der Weg „Dann“.", false)); continue; }
                    var yes = s.If is null || matcher.Matches(s.If, device.Id);
                    lines.Add(new(item.Number, s.Kind, title, more, yes ? "Trifft zu" : "Trifft nicht zu", false));
                    if (!yes) i = item.Jump - 1;
                    continue;
                }
                var (note, bad) = Foresee(s, agent, device, online, access);
                lines.Add(new(item.Number, s.Kind, title, Fill(more), note, bad));
            }
            rows.Add(new(device.Id, false, device.Name, string.Join(", ", new[] { device.Customer, device.Site }.Where(x => !string.IsNullOrEmpty(x))), online, hit ? "then" : d.Else.Count > 0 ? "else" : "", matcher.Explain(filters[0], device.Id, words.Filters) is { } why ? Reason(why, hit) : "", lines));
        }
        return (rows, hits.Count(h => h.Hit), hits.Count(h => !h.Hit), hits.Count);
    }

    /// <summary>Die Bedingungen in Worten, bei „trifft nicht zu“ nur die, an denen es lag.</summary>
    private static string Reason(FilterStep step, bool hit)
    {
        List<string> parts = [];
        void Walk(FilterStep s)
        {
            if (s.Items is { Count: > 0 } items) { foreach (var i in items) Walk(i); return; }
            if (s.Text.Length > 0 && (hit ? s.Ok == true : s.Ok != true)) parts.Add(hit || s.Actual is null ? s.Text : $"{s.Text} (hier: {(s.Actual.Length > 0 ? s.Actual : "leer")})");
        }
        Walk(step);
        return string.Join(", ", parts.Take(6));
    }

    private (string? Note, bool Bad) Foresee(WorkflowStep s, AgentEntity agent, DeviceFacts device, bool online, EffectiveAccess access)
    {
        string W(string key) => s.With.GetValueOrDefault(key) ?? "";
        var kind = WorkflowCatalog.StepOf(s.Kind)!;
        if (WorkflowRules.Lacks(access, WorkflowRules.Rights(new() { Then = [s] }, _ => null), device.CustomerId, false) is { } right) return ($"Dafür fehlt dir das Recht „{Permissions.LabelOf(right)}“.", true);
        switch (s.Kind)
        {
            case "tag" when W("op") != "remove" == agent.Tags.Contains(W("tag"), StringComparer.OrdinalIgnoreCase): return (W("op") == "remove" ? "Das Gerät hat den Tag nicht." : "Der Tag ist schon gesetzt.", false);
            case var _ when s.Kind == WorkflowCatalog.Script || kind.Ready is not null:
                var script = scripts.Find(WorkflowCatalog.ScriptOf(s));
                if (ScriptIndex.UnusableInWorkflow(script) is { } unusable) return (unusable, true);
                if (ScriptLauncher.Unable(script!.Definition!, script.Name, agent) is { } unable) return (unable, true);
                break;
            case WorkflowCatalog.Remove: return ("Fragt vorher nach.", false);
        }
        if (!online && (kind.Ready is not null || s.Kind is WorkflowCatalog.Script or "service" or "uninstall" or "updates" or "netScan")) return ("Das Gerät ist gerade offline, der Schritt würde fehlschlagen.", true);
        if (!online && s.Kind is "job" or "install") return ("Das Gerät ist gerade offline, das startet, sobald es wieder da ist.", false);
        return (WorkflowRules.Disturbs(kind, s.With) ? "Stört den Benutzer oder löscht etwas." : null, false);
    }

    // ---- Was wäre passiert? ----

    public sealed record PastRow(DateTimeOffset At, Guid Device, string Name, string Place, string Reason, bool Hit);

    /// <summary>Wendet Auslöser und Bedingungen auf die letzten Tage an. Die Bedingungen gelten mit den Daten von heute, frühere Stände hebt Bastion nicht auf.</summary>
    /// <returns>Dazu, für welche Auslöser es keine Aufzeichnung gibt.</returns>
    public async Task<(List<PastRow> Rows, int Runs, List<string> Unknown, bool Cut)> PastAsync(WorkflowDefinition given, int days, EffectiveAccess access, CancellationToken ct)
    {
        const int Most = 2000;
        var d = WorkflowRules.Clean(given, false, given, vault, await AssignmentLoader.CustomTypesAsync(db, ct), false);
        var (now, words) = (time.GetUtcNow(), await WorkflowWords.LoadAsync(db, ct));
        var from = now.AddDays(-Math.Clamp(days, 1, 30));
        List<WorkflowEvent> events = [];
        List<string> unknown = [];
        Dictionary<string, List<WorkflowTrigger>> kinds = d.Triggers.GroupBy(t => t.Kind).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var group in d.Triggers.GroupBy(t => t.Kind))
        {
            if (WorkflowCatalog.Direct.Contains(group.Key)) continue;
            if (!WorkflowWatch.Recorded.Contains(group.Key)) { unknown.Add(words.Trigger(group.First()).Title); continue; }
            events.AddRange((await WorkflowWatch.RecordedAsync(db, group.Key, from, now, ct)).Where(e => group.Any(t => WorkflowWatch.Fits(t, e))));
        }
        if (d.Together > 0)
        {
            WorkflowTogether pair = new();
            events = [.. events.OrderBy(e => e.At).SelectMany(e => kinds[e.Kind].Where(t => WorkflowWatch.Fits(t, e)).Select(t => pair.Add(d, t, e, e.At))).OfType<WorkflowEvent>()];
        }
        var filter = d.If ?? new FilterNode { Op = "and", Items = [] };
        var ids = events.Select(e => e.Device).Distinct().ToList();
        var matcher = await WorkflowMatcher.LoadAsync(db, [filter], ids, ids, ct);
        var devices = await WorkflowDevice.LoadAsync(db, ids, ct);
        List<PastRow> rows = [];
        Dictionary<Guid, DateTimeOffset> last = [];
        foreach (var e in events.OrderBy(e => e.At))
        {
            if (devices.GetValueOrDefault(e.Device) is not { } device || !access.Has(Permissions.DevicesView, device.CustomerId)) continue;
            // Die Pause je Gerät gilt auch hier.
            if (d.PauseMinutes > 0 && last.TryGetValue(e.Device, out var before) && e.At < before.AddMinutes(d.PauseMinutes)) continue;
            var hit = matcher.Matches(filter, e.Device);
            if (!hit && d.Else.Count == 0) continue;
            last[e.Device] = e.At;
            rows.Add(new(e.At, e.Device, device.Name, device.Place, e.Reason, hit));
        }
        var count = rows.Count;
        rows.Reverse();
        return ([.. rows.Take(Most)], count, unknown, count > Most);
    }

    // ---- Auswertung ----

    public sealed record Stat(int Ok, int Partly, int Failed, long Minutes);
    public async Task<Dictionary<Guid, Stat>> StatsAsync(DateTimeOffset since, CancellationToken ct)
        => (await db.WorkflowRuns.AsNoTracking().Where(r => r.ParentId == null && r.WorkflowId != null && r.FinishedUtc != null && r.StartedUtc >= since).GroupBy(r => r.WorkflowId!.Value)
            .Select(g => new { g.Key, Ok = g.Count(r => r.State == WorkflowRunEntity.Ok), Partly = g.Count(r => r.State == WorkflowRunEntity.Partly), Failed = g.Count(r => r.State == WorkflowRunEntity.Failed), Minutes = g.Sum(r => (long)r.Minutes) }).ToListAsync(ct)).ToDictionary(x => x.Key, x => new Stat(x.Ok, x.Partly, x.Failed, x.Minutes));
}
