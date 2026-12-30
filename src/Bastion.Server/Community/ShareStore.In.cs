using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Api;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Commands;
using Bastion.Server.CustomFields;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Firewalls;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Packages;
using Bastion.Server.Recent;
using Bastion.Server.Sharing;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

// Herein: Alles läuft durch dieselben Prüfungen wie im Editor. Neues ist aus und hat kein Ziel.
public sealed partial class ShareStore
{
    /// <summary>Legt etwas an oder bringt es auf die neue Fassung. Ein- und ausgeschaltet, Ziele und Namen bleiben dabei, wie sie hier sind.</summary>
    /// <param name="local">null = neu.</param>
    /// <param name="notes">Was hier fehlt oder noch zu tun ist.</param>
    /// <returns>Kennung und Name hier.</returns>
    /// <exception cref="ShareException">Wenn etwas nicht passt.</exception>
    public async Task<(string Local, string Name)> InAsync(string kind, string? local, string name, string about, JsonObject content, string origin, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var access = await userAccess.GetAsync(ct);
        var id = Id(local ?? "");
        try
        {
            switch (kind)
            {
                case ShareKinds.Script: return await ScriptInAsync(name, about, content, origin, notes, ct);
                case ShareKinds.Workflow: return await WorkflowInAsync(id, name, about, content, origin, access, names, notes, ct);
                case ShareKinds.Job: return await JobInAsync(id, name, about, content, names, notes, ct);
                case ShareKinds.CheckPackage: return await CheckPackageInAsync(id, name, about, content, access, names, notes, ct);
                case ShareKinds.Assignment: return await AssignmentInAsync(id, name, content, access, names, notes, ct);
                case ShareKinds.Snmp:
                {
                    var basis = new JsonObject { ["description"] = about };
                    foreach (var key in new[] { "category", "maker", "deviceClass", "version", "port", "timeout", "retries" }) if (content[key] is { } value) basis[key] = value.DeepClone();
                    if (local is null) basis["name"] = name = await FreeAsync(db.SnmpTemplates.Select(t => t.Name), name, 100, ct); else basis["id"] = local;
                    var made = await CallAsync(local is null ? "create_snmp_template" : "update_snmp_template", basis, ct);
                    local ??= made?["id"]?.Deserialize<string>() ?? throw new ShareException("Die Vorlage ließ sich nicht anlegen.");
                    await CallAsync("set_snmp_template_items", new() { ["id"] = local, ["items"] = content["items"]?.DeepClone() ?? new JsonArray() }, ct);
                    return (local, await db.SnmpTemplates.AsNoTracking().Where(t => t.Id == Id(local)).Select(t => t.Name).FirstAsync(ct));
                }
                case ShareKinds.Command:
                {
                    name = local is null ? await FreeAsync(db.AiCommands.Select(t => t.Name), name, 100, ct) : await db.AiCommands.Where(t => t.Id == id).Select(t => t.Name).FirstOrDefaultAsync(ct) ?? throw Gone();
                    JsonObject args = new() { ["name"] = name, ["description"] = about };
                    foreach (var key in new[] { "windowsShell", "windows", "linux", "mac", "changes", "seconds" }) if (content[key] is { } value) args[key] = value.DeepClone();
                    if (local is not null) args["id"] = local;
                    await CallAsync(local is null ? "create_ai_command" : "update_ai_command", args, ct);
                    var command = local is null ? await db.AiCommands.AsNoTracking().Where(c => c.Name == name).Select(c => c.Id).FirstAsync(ct) : id;
                    // Auch wenn die alte Fassung freigegeben war: Die neue hat noch niemand gelesen.
                    await db.AiCommands.Where(c => c.Id == command).ExecuteUpdateAsync(c => c.SetProperty(x => x.AiAllowed, false), ct);
                    notes.Add("Für die KI ist der Befehl nicht freigegeben.");
                    return (command.ToString(), name);
                }
                case ShareKinds.OpnSense:
                {
                    if (local is null) name = Free([.. (await RunTemplates.ListAsync(db.FirewallTemplates, OpnSamples.Shipped, ct)).Select(t => t.Name)], name, 100);
                    else name = (await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct) ?? throw Gone()).Name;
                    JsonObject args = new() { ["name"] = name, ["description"] = about, ["items"] = content["items"]?.DeepClone() };
                    if (local is not null) args["id"] = local;
                    await CallAsync("save_opnsense_template", args, ct);
                    return (local ?? (await db.FirewallTemplates.AsNoTracking().Where(t => t.Name == name && !t.Gone).Select(t => t.Id).FirstAsync(ct)).ToString(), name);
                }
                case ShareKinds.MikroTik:
                {
                    if (local is null) name = Free([.. (await RunTemplates.ListAsync(db.MikroTikTemplates, RosSamples.Shipped, ct)).Select(t => t.Name)], name, 100);
                    else name = (await RunTemplates.FindAsync(db.MikroTikTemplates, RosSamples.Shipped, id, ct) ?? throw Gone()).Name;
                    JsonObject args = new() { ["name"] = name, ["description"] = about, ["script"] = content["script"]?.DeepClone() };
                    if (local is not null) args["id"] = local;
                    await CallAsync("save_mikrotik_template", args, ct);
                    return (local ?? (await db.MikroTikTemplates.AsNoTracking().Where(t => t.Name == name && !t.Gone).Select(t => t.Id).FirstAsync(ct)).ToString(), name);
                }
                case ShareKinds.Programs: return await ProgramsInAsync(id, name, content, notes, ct);
                case ShareKinds.Patch: return await PatchInAsync(id, name, content, notes, ct);
                case ShareKinds.Fields: return await FieldsInAsync(id, name, content, notes, ct);
                case ShareKinds.Language: return await LanguageInAsync(local, content, notes, ct);
                case ShareKinds.View: return await ViewInAsync(local, name, content, names, notes, ct);
                case ShareKinds.Message:
                {
                    var (text, problem) = MessageTexts.Clean(content["title"]?.ToString(), content["text"]?.ToString());
                    if (text is null) throw new ShareException(problem!);
                    var row = local is null ? null : await db.Templates.FirstOrDefaultAsync(t => t.Id == id && t.Kind == MessageTexts.Kind, ct) ?? throw Gone();
                    if (row is null) db.Templates.Add(row = new() { Id = Guid.CreateVersion7(), Kind = MessageTexts.Kind, Name = await FreeAsync(db.Templates.Where(t => t.Kind == MessageTexts.Kind).Select(t => t.Name), name, 100, ct), Hint = Validation.Clean(about, 300) });
                    (row.Json, row.UpdatedUtc, row.UpdatedBy) = (text.Json(), time.GetUtcNow(), By);
                    await db.SaveChangesAsync(ct);
                    return (row.Id.ToString(), row.Name);
                }
                case ShareKinds.Network: return await NetworkInAsync(content, notes, ct);
                default: throw new ShareException("Diese Art kennt dieses Bastion nicht.");
            }
        }
        catch (ArgumentException e) { throw new ShareException(e.Message); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NotSupportedException) { throw new ShareException($"„{name}“ ist beschädigt und lässt sich nicht übernehmen."); }
    }

    private static ShareException Gone() => new("Diesen Eintrag gibt es hier nicht mehr.");
    private static T? Read<T>(JsonNode? node) where T : class => node.Deserialize<T>(ShareEntry.Json);
    private static List<string> Strings(JsonNode? node) => node is JsonArray a ? [.. a.Select(x => x?.ToString()).OfType<string>()] : [];

    /// <summary>Ruft eine Funktion von Bastion auf, mit allen Prüfungen und Rechten wie beim Klick.</summary>
    private async Task<JsonNode?> CallAsync(string id, JsonObject args, CancellationToken ct)
    {
        var op = Operations.Rest.First(o => o.Id == id);
        var result = await runner.RunAsync(accessor.HttpContext!, op, args, [], ct);
        if (result.File is { } file) await file.Content.DisposeAsync();
        if (result.Ok && result.Json?["ok"]?.ToString() != "false") return result.Json;
        throw new ShareException(result.Json?["error"]?.ToString() is { Length: > 0 } why ? why : result.Json?["message"]?.ToString() is { Length: > 0 } said ? said : ApiRunner.Denied);
    }

    /// <summary>Derselbe Name, wenn er frei ist, sonst mit „(2)“ dahinter.</summary>
    internal static string Free(IReadOnlyCollection<string> taken, string name, int max)
    {
        var known = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var start = Validation.Clean(name, max - 6);
        var free = start;
        for (var i = 2; known.Contains(free); i++) free = $"{start} ({i})";
        return free;
    }
    private static async Task<string> FreeAsync(IQueryable<string> taken, string name, int max, CancellationToken ct) => Free(await taken.ToListAsync(ct), name, max);

    private async Task<(string, string)> ScriptInAsync(string name, string about, JsonObject content, string origin, List<string> notes, CancellationToken ct)
    {
        var d = Read<ScriptDefinition>(content["definition"]) ?? throw Gone();
        var key = Guid.TryParse(content["key"]?.ToString(), out var k) ? k : Guid.NewGuid();
        // Der Schlüssel aus der Community passt zur gleichnamigen Kategorie hier, auf Deutsch oder Englisch. Neu angelegt wird hier keine.
        var sorts = CommunityCategories.Read(await db.Settings.AsNoTracking().Where(s => s.Key == CommunityCategories.Key).Select(s => s.Value).FirstOrDefaultAsync(ct));
        List<string> wanted = content["category"]?.ToString().Trim().ToLowerInvariant() is { Length: > 0 } text ? sorts.Match(text) is { } known ? [text, .. known.Names.Select(n => n.ToLowerInvariant())] : [text] : [];
        var category = wanted.Count > 0 ? await db.ScriptCategories.AsNoTracking().Where(c => wanted.Contains(c.Name.ToLower())).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) : null;
        var (bySensor, byJob) = (content["checks"]?.GetValue<bool>() ?? true, content["jobs"]?.GetValue<bool>() ?? true);
        var byFlow = content["workflows"]?.GetValue<bool>() ?? byJob;
        var author = content["author"]?.ToString() ?? "";
        var read = new ReadScript(name, about, d, true, author) { Meta = new(key, name, about, "", author, content["license"]?.ToString() ?? "", bySensor, byJob, d) };
        var (script, _, _, problem) = await library.ImportAsync(read, d.ToJson(), new(null, "community", origin, "", content["license"]?.ToString() ?? "", author, "", null), category, bySensor, byJob, ct, forWorkflows: byFlow);
        if (script is null) throw new ShareException(problem ?? "Das Skript ließ sich nicht übernehmen.");
        if (problem is not null) notes.Add(problem);
        else if (script.ReleasedId != script.CurrentId) notes.Add($"Das Skript „{script.Name}“ läuft erst, wenn es geprüft und freigegeben ist.");
        return (script.Id.ToString(), script.Name);
    }

    private async Task<(string, string)> WorkflowInAsync(Guid id, string name, string about, JsonObject content, string origin, EffectiveAccess access, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var d = Read<WorkflowDefinition>(content["definition"]) ?? throw Gone();
        var minutes = content["minutes"]?.GetValue<int>() ?? 0;
        List<string> tags = Strings(content["tags"]);
        var kind = content["block"]?.GetValue<bool>() == true ? WorkflowEntity.Block : WorkflowEntity.Whole;
        if (id == Guid.Empty)
        {
            var made = (await workflows.ImportAsync(new(WorkflowTransfer.Format, 1, [new(Guid.Empty, kind, name, about, tags, minutes, d)]), origin, By, ct, names))[0];
            notes.AddRange(made.Missing);
            notes.Add($"„{made.Name}“ ist ausgeschaltet.");
            return (made.Id.ToString(), made.Name);
        }
        var w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
        notes.AddRange(WorkflowTransfer.In(d, names, new Dictionary<string, Guid>()));
        await workflows.SaveAsync(id, new(w.Name, about, tags, minutes, d, Note: "Neue Fassung aus der Community"), access, userAccess.UserId, By, w.Origin, ct);
        notes.Add($"„{w.Name}“ ist nach der neuen Fassung ausgeschaltet. Sieh ihn an und schalte ihn wieder ein.");
        return (id.ToString(), w.Name);
    }

    private async Task<(string, string)> JobInAsync(Guid id, string name, string about, JsonObject content, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var raw = content["options"]?.DeepClone().AsObject() ?? [];
        var (script, values) = (raw["script"]?.GetValueKind() == JsonValueKind.String && content["kind"]?.ToString() == JobKinds.Script ? raw["script"]!.ToString() : null, raw["values"]);
        if (script is not null) { raw.Remove("script"); raw.Remove("values"); }
        var options = Read<JobOptions>(raw) ?? new();
        var now = time.GetUtcNow();
        var j = id == Guid.Empty ? null : await db.Jobs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
        var before = j is null ? null : JobRules.Options(j);
        if (content["kind"]?.ToString() == JobKinds.Script)
        {
            if (names.Find("script", script) is not { } found) throw new ShareException(script is null ? "Dem Job fehlt sein Skript." : $"Das Skript „{script}“ gibt es hier nicht.");
            var known = scripts.Find(found);
            var given = ScriptIndex.Parse(values?.ToJsonString());
            // Was hier schon eingetragen war, bleibt.
            if (before?.ScriptId == Id(found)) foreach (var (key, value) in before.Values ?? new Dictionary<string, ScriptValue>()) given[key] = value;
            options = options with { ScriptId = Id(found), ScriptName = known?.Name, ScriptOs = known?.Definition?.Platforms ?? options.ScriptOs, Values = given.Count > 0 ? given : null };
        }
        // Kennwörter und Dateien, die hier schon eingetragen waren, bleiben.
        if (options.Block is not null && before?.Block == options.Block && before?.Values is { } had) options = options with { Values = had.Concat(options.Values ?? new Dictionary<string, ScriptValue>()).GroupBy(v => v.Key).ToDictionary(g => g.Key, g => g.Last().Value) };
        if (before?.Macs is { Count: > 0 } macs) options = options with { Macs = macs };
        var fresh = j is null;
        j ??= new() { Id = Guid.CreateVersion7(), Name = await FreeAsync(db.Jobs.Select(x => x.Name), name, JobRules.MaxName, ct), CreatedUtc = now, CreatedBy = By, Alarm = jobSettings.Alarm, WarnAlarm = jobSettings.WarnAlarm, Repeat = JobPlan.Weekly, CatchUp = jobSettings.CatchUp };
        var input = new JobInput { Description = about, Enabled = false, Kind = content["kind"]?.ToString(), Options = options, Plan = Read<JobTime>(content["plan"]), Alarm = content["alarm"]?.ToString(), Retry = content["retry"]?.GetValue<int>(),
            Holidays = content["holidays"]?.ToString(), Secure = content["secure"]?.ToString(), InWaves = content["waves"] is not null, Waves = Read<JobWaves>(content["waves"]) };
        if ((input.Apply(j, jobSettings) ?? JobRules.Problem(j)) is { } wrong && !(options.Macs is null && j.Kind == JobKinds.Wol)) throw new ShareException(wrong);
        if (j.Kind == JobKinds.Block) scripts.FillJob(j, null, false);
        (j.PlanUtc, j.UpdatedUtc, j.UpdatedBy, j.UserId) = (now, now, By, userAccess.UserId);
        if (fresh) db.Jobs.Add(j);
        await db.SaveChangesAsync(ct);
        await jobs.ChangedAsync(db);
        notes.Add(fresh ? $"Der Job „{j.Name}“ ist ausgeschaltet und hat noch keine Zuweisung." : $"Der Job „{j.Name}“ ist nach der neuen Fassung ausgeschaltet. Sieh ihn an und schalte ihn wieder ein.");
        return (j.Id.ToString(), j.Name);
    }

    private async Task<(string, string)> CheckPackageInAsync(Guid id, string name, string about, JsonObject content, EffectiveAccess access, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var package = id == Guid.Empty ? null : await db.CheckPackages.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw Gone();
        var before = package is null ? null : CheckPackageStore.Read(package, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct));
        Dictionary<Guid, Guid> ids = [];
        var branches = Read<List<CheckPackageState.Block>>(content["branches"]) ?? [];
        for (var i = 0; i < branches.Count; i++)
        {
            ids[branches[i].Id] = before?.Branches?.ElementAtOrDefault(i)?.Id ?? Guid.NewGuid();
            notes.AddRange(names.In(branches[i].Filter));
            branches[i] = branches[i] with { Id = ids[branches[i].Id] };
        }
        Guid? otherwise = Guid.TryParse(content["otherwise"]?.ToString(), out var o) ? ids[o] = before?.Else ?? Guid.NewGuid() : null;
        List<CheckService.Input> list = [];
        List<CheckService.Input> old = [.. before?.Checks ?? []];
        foreach (var c in Read<List<CheckService.Input>>(content["checks"]) ?? [])
        {
            if (checks.Sensors.Find(c.Sensor) is not { } sensor) { notes.Add($"Der Check „{c.Name}“ braucht einen Sensor, den es hier nicht gibt, und fehlt deshalb."); continue; }
            var settings = new Dictionary<string, string>(c.Settings ?? []);
            var on = c.Enabled;
            // Derselbe Check wie bisher behält seinen Verlauf, seine Kennwörter und seine Adresse.
            var mine = old.Find(x => x.Sensor == c.Sensor && string.Equals(x.Name, c.Name, StringComparison.OrdinalIgnoreCase));
            if (mine is not null) old.Remove(mine);
            foreach (var f in sensor.Fields)
                if (mine?.Settings?.GetValueOrDefault(f.Key) is { Length: > 0 } value && (f.Secret || settings.GetValueOrDefault(f.Key) is { } sample && Example(sample) == sample)) settings[f.Key] = value;
            if (c.Sensor == ScriptChecks.SensorId)
            {
                if (!access.HasGlobal(Permissions.LibraryRun)) throw new ShareException(ScriptIndex.NeedsRun);
                var wanted = settings.GetValueOrDefault(ScriptChecks.ScriptField);
                if (names.Find("script", wanted) is not { } script) { notes.Add($"Der Check „{c.Name}“ braucht das Skript „{wanted}“, das es hier nicht gibt, und fehlt deshalb."); continue; }
                settings[ScriptChecks.ScriptField] = script;
                if (mine?.Settings?.GetValueOrDefault(ScriptChecks.ScriptField) == script && mine.Settings.GetValueOrDefault(ScriptChecks.ValuesField) is { } own)
                {
                    var given = ScriptIndex.Parse(settings.GetValueOrDefault(ScriptChecks.ValuesField));
                    foreach (var (key, value) in ScriptIndex.Parse(own)) given[key] = value;
                    settings[ScriptChecks.ValuesField] = ScriptIndex.Write(given);
                }
                if (scripts.Find(script)?.Definition is null) { on = false; notes.Add($"Der Check „{c.Name}“ ist aus, bis sein Skript freigegeben ist."); }
                else if (scripts.SealCheck(settings).Problem is { } problem) { notes.Add($"Der Check „{c.Name}“ fehlt: {problem}"); continue; }
            }
            if (c.Sensor == SnmpTemplateSensor.SensorId)
            {
                var wanted = settings.GetValueOrDefault(SnmpTemplateSensor.TemplateField);
                if (names.Find("snmp", wanted) is not { } template) { notes.Add($"Der Check „{c.Name}“ braucht die SNMP-Vorlage „{wanted}“, die es hier nicht gibt, und fehlt deshalb."); continue; }
                settings[SnmpTemplateSensor.TemplateField] = template;
            }
            list.Add(c with { Id = mine?.Id, Settings = settings, Enabled = on, Branch = c.Branch is { } b && ids.TryGetValue(b, out var to) ? to : null, Rollout = true, Detach = false });
        }
        if (list.Count == 0 && branches.Count == 0) throw new ShareException("Von diesem Check-Paket passt hier kein einziger Check.");
        var skip = content["skipGlobals"]?.GetValue<bool>() ?? false;
        if (package is null)
        {
            (package, var problem) = await checkPackages.CreateAsync(await FreeAsync(db.CheckPackages.Select(p => p.Name), name, 100, ct), about, By, ct, new(null, null, false, false, [], branches, otherwise, list, null, skip));
            if (package is null) throw new ShareException(problem!);
            notes.Add($"Das Check-Paket „{package.Name}“ ist ausgeschaltet und hat noch keine Zuweisung.");
        }
        else if (await checkPackages.SaveAsync(package, before! with { Description = about, Branches = branches, Else = otherwise, Checks = list, SkipGlobals = skip }, By, ct) is { } wrong) throw new ShareException(wrong);
        return (package.Id.ToString(), package.Name);
    }

    private async Task<(string, string)> AssignmentInAsync(Guid id, string name, JsonObject content, EffectiveAccess access, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var rule = id == Guid.Empty ? null : await db.AssignmentRules.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw Gone();
        if (rule is not null && await assignments.PilotAsync(id, ct) is not null) throw new ShareException("Für diese Zuweisung läuft gerade eine Testphase. Beende sie zuerst.");
        var before = rule is null ? null : assignments.Read(rule);
        Dictionary<string, AssignmentState.Action>? Actions(JsonNode? given, Dictionary<string, AssignmentState.Action>? mine)
        {
            // Aktionen, die nicht mitgeteilt werden, bleiben hier, wie sie sind.
            var list = (mine ?? []).Where(a => !OpenActions.Contains(a.Key)).ToDictionary();
            foreach (var (key, value) in given as JsonObject ?? [])
            {
                if (!OpenActions.Contains(key) || value is not JsonObject action) continue;
                var (kind, field) = key switch { "checks" => ("checkpackage", "packages"), "software" => ("programs", "configs"), "job" => ("job", "jobs"), "patch" => ("patch", "policy"), _ => ("", "") };
                if (kind.Length == 0) { list[key] = new(action.ToJsonString()); continue; }
                var many = action[field] is JsonArray;
                List<string> found = [];
                foreach (var wanted in many ? Strings(action[field]) : [action[field]?.ToString() ?? ""])
                    if (names.Find(kind, wanted) is { } hit) found.Add(hit); else if (wanted.Length > 0) notes.Add($"{ShareKinds.Find(kind)!.One} „{wanted}“ gibt es hier nicht.");
                if (found.Count > 0) list[key] = new((many ? new JsonObject { [field] = new JsonArray([.. found.Select(x => (JsonNode)x)]) } : new JsonObject { [field] = found[0] }).ToJsonString());
            }
            return list.Count > 0 ? list : null;
        }
        List<AssignmentState.Rule> rules = [];
        foreach (var (r, i) in (content["rules"] as JsonArray ?? []).Select((r, i) => (r, i)))
        {
            var filter = Read<FilterNode>(r?["filter"]);
            notes.AddRange(names.In(filter));
            var mine = before?.Rules?.ElementAtOrDefault(i);
            rules.Add(new(mine?.Id ?? Guid.CreateVersion7(), r?["name"]?.ToString(), filter, r?["off"]?.GetValue<bool>() ?? false, DateOnly.TryParse(r?["until"]?.ToString(), CultureInfo.InvariantCulture, out var until) ? until : null, Actions(r?["actions"], mine?.Actions)));
        }
        var other = content["otherwise"] is JsonObject e ? new AssignmentState.Other(before?.Else?.Id ?? Guid.CreateVersion7(), Actions(e["actions"], before?.Else?.Actions)) : null;
        var state = new AssignmentState(rule?.Name ?? await FreeAsync(db.AssignmentRules.Select(r => r.Name), name, 200, ct), content["priority"]?.GetValue<int>() ?? 100, content["type"]?.ToString(), before?.Active ?? false, before?.AllCustomers ?? true, before?.CustomerIds, before?.SiteIds,
            rules, other, before?.Exceptions, before?.Tags ?? Strings(content["tags"]), content["skipGlobals"]?.GetValue<bool>() ?? false, before?.InheritedTags);
        var (clean, problem) = await assignments.CheckAsync(id, state, By, ct);
        if (clean is null) throw new ShareException(problem!);
        if (rule is null)
        {
            (rule, var skipped) = await assignments.CreateAsync(clean, access, By, "assignment.import", "aus der Community", ct);
            if (skipped.Count > 0) notes.Add($"Ohne Recht nicht übernommen: {string.Join(", ", skipped)}");
            notes.Add($"Die Zuweisung „{rule.Name}“ ist ausgeschaltet. Wähle vor dem Einschalten, für welche Kunden sie gilt.");
        }
        else if (await assignments.SaveAsync(rule, clean, access, By, ct, "Neue Fassung aus der Community") is { } wrong) throw new ShareException(wrong);
        return (rule.Id.ToString(), rule.Name);
    }

    private static string Clock(JsonNode? times) => string.Join(',', (times as JsonArray ?? []).Select(t => t!.GetValue<int>()).Select(t => $"{t / 60:00}:{t % 60:00}"));
    private static void Copy(JsonObject from, JsonObject to, params string[] keys) { foreach (var key in keys) if (from[key] is { } value) to[key] = value.DeepClone(); }

    private async Task<(string, string)> ProgramsInAsync(Guid id, string name, JsonObject content, List<string> notes, CancellationToken ct)
    {
        var source = content["source"]?.ToString() ?? "";
        if (!Sources.ContainsKey(source)) throw new ShareException("Diese Paketquelle gibt es hier nicht.");
        var old = id == Guid.Empty ? null : await db.PackageConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw Gone();
        var mine = old is null ? [] : PackageRules.Packages(old).Where(p => p.Parameters is { Length: > 0 }).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Die Punkte stehen für „so lassen, wie es hier ist“.
        var list = (Read<List<ConfigPackage>>(content["packages"]) ?? []).Select(p => p with { Parameters = mine.Contains(p.Id) ? "•••" : null });
        JsonObject args = new() { ["packages"] = JsonSerializer.Serialize(list, JsonSerializerOptions.Web), ["times"] = Clock(content["times"]) };
        Copy(content, args, "auto", "kiosk", "kioskRemove", "runAs", "what", "schedule", "missed", "atBoot", "every", "fromBoot", "repeat", "days", "day", "week");
        if (old is null)
        {
            (args["source"], args["enabled"], args["name"]) = (source, false, name = await FreeAsync(db.PackageConfigs.Where(c => c.Source == source).Select(c => c.Name), name, 100, ct));
            if (Strings(content["tags"]) is { Count: > 0 } tags) args["tags"] = string.Join(',', tags);
        }
        else (args["config"], name) = (id.ToString(), old.Name);
        await CallAsync(old is null ? "create_package_config" : "update_package_config", args, ct);
        if (old is null) notes.Add($"„{name}“ ist ausgeschaltet und hat noch keine Zuweisung.");
        return (old is null ? (await db.PackageConfigs.AsNoTracking().Where(c => c.Source == source && c.Name == name).Select(c => c.Id).FirstAsync(ct)).ToString() : id.ToString(), name);
    }

    private async Task<(string, string)> PatchInAsync(Guid id, string name, JsonObject content, List<string> notes, CancellationToken ct)
    {
        var old = id == Guid.Empty ? null : await db.PatchPolicies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw Gone();
        JsonObject args = new() { ["times"] = Clock(content["times"]), ["warnings"] = string.Join(',', Strings(content["warnings"])) };
        Copy(content, args, "priority", "mode", "office", "schedule", "missed", "atBoot", "every", "fromBoot", "repeat", "days", "day", "week", "restart", "postpone", "asks", "askEvery");
        foreach (var (key, value) in content["approvals"] as JsonObject ?? [])
            if (Patching.PatchRules.Severities.Any(s => s.Key == key)) (args[key], args[key + "Days"]) = (value?["action"]?.ToString(), value?["days"] is { } days ? days.DeepClone() : -1);
        if (old is null) (args["enabled"], args["name"]) = (false, name = await FreeAsync(db.PatchPolicies.Select(c => c.Name), name, 100, ct));
        else (args["policy"], name) = (id.ToString(), old.Name);
        await CallAsync(old is null ? "create_patch_policy" : "update_patch_policy", args, ct);
        if (old is null) notes.Add($"„{name}“ ist ausgeschaltet und hat noch keine Zuweisung.");
        return (old is null ? (await db.PatchPolicies.AsNoTracking().Where(c => c.Name == name).Select(c => c.Id).FirstAsync(ct)).ToString() : id.ToString(), name);
    }

    /// <summary>Ein Feld, das es hier schon gibt, bekommt nur dazu, was fehlt. So geht kein gespeicherter Wert verloren.</summary>
    private async Task<(string, string)> FieldsInAsync(Guid id, string name, JsonObject content, List<string> notes, CancellationToken ct)
    {
        var category = id == Guid.Empty ? await db.CustomFieldCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Name.ToLower() == name.ToLower(), ct) : await db.CustomFieldCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw Gone();
        if (category is null)
        {
            await CallAsync("create_field_category", new() { ["name"] = name = Validation.Clean(name, 100) }, ct);
            category = await db.CustomFieldCategories.AsNoTracking().FirstAsync(c => c.Name == name, ct);
        }
        foreach (var f in content["fields"] as JsonArray ?? [])
        {
            var (tech, type) = (f?["techName"]?.ToString() ?? "", f?["type"]?.ToString() ?? "");
            var old = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(x => x.TechName.ToLower() == tech.ToLower(), ct);
            if (old is not null && (old.Type != type || old.CategoryId != category.Id)) { notes.Add($"Ein Feld mit dem technischen Namen „{tech}“ gibt es hier schon. Es bleibt, wie es ist."); continue; }
            var (names, colors) = (Strings(f!["options"]), Strings(f["colors"]));
            List<CustomFieldRules.OptionInput> options = [.. (old?.Options ?? []).Select(o => new CustomFieldRules.OptionInput(o, o, CustomFieldRules.ColorOf(old!, o))), .. names.Select((o, i) => new CustomFieldRules.OptionInput(null, o, colors.ElementAtOrDefault(i))).Where(o => old?.Options.Contains(o.Name!, StringComparer.OrdinalIgnoreCase) != true)];
            JsonObject args = new()
            {
                ["name"] = old?.Name ?? f["name"]?.ToString(), ["techName"] = old?.TechName ?? tech, ["categoryId"] = category.Id.ToString(), ["targets"] = Node(Strings(f["targets"]).Union(old?.Targets ?? [])), ["inheritTo"] = Node(Strings(f["inheritTo"]).Union(old?.InheritTo ?? [])),
                ["mask"] = f["mask"]?.ToString() ?? "", ["options"] = JsonSerializer.Serialize(options, JsonSerializerOptions.Web), ["multiple"] = old?.Multiple == true || f["multiple"]?.GetValue<bool>() == true, ["required"] = f["required"]?.GetValue<bool>() == true,
                ["defaultValue"] = old?.DefaultValue is { Length: > 0 } own ? own : f["defaultValue"]?.ToString() ?? "", ["description"] = f["description"]?.ToString() ?? "",
            };
            if (old is null) args["type"] = type;
            else
            {
                (args["id"], args["only"]) = (old.Id.ToString(), old.OnlyJson ?? "");
                (args["scriptWindows"], args["scriptUnix"]) = (old.ScriptWindows, old.ScriptUnix);
            }
            try { await CallAsync(old is null ? "create_custom_field" : "update_custom_field", args, ct); }
            catch (ShareException e) { notes.Add($"„{f["name"]}“: {e.Message}"); }
        }
        return (category.Id.ToString(), category.Name);
    }

    private async Task<(string, string)> LanguageInAsync(string? local, JsonObject content, List<string> notes, CancellationToken ct)
    {
        var (file, problem, skipped) = LanguageStore.Check(Encoding.UTF8.GetBytes(content.ToJsonString()));
        if (file is null) throw new ShareException(problem!);
        // Beim ersten Übernehmen haben die eigenen Übersetzungen Vorrang.
        if (local is null && languages.Uploaded(file.Language) is { } mine)
        {
            var texts = new Dictionary<string, string>(file.Texts, StringComparer.Ordinal);
            foreach (var (key, value) in mine.Texts) if (value.Length > 0) texts[key] = value;
            file = file with { Texts = texts };
            notes.Add("Deine eigenen Übersetzungen haben Vorrang, nur Fehlendes kam dazu.");
        }
        if (skipped.Count > 0) notes.Add(skipped.Count == 1 ? "1 Text passt nicht zu dieser Version und fehlt." : $"{skipped.Count} Texte passen nicht zu dieser Version und fehlen.");
        await languages.UploadAsync(db, file, By, ct);
        return (file.Language, file.Name);
    }

    private async Task<(string, string)> ViewInAsync(string? local, string name, JsonObject content, PortableNames names, List<string> notes, CancellationToken ct)
    {
        var me = userAccess.UserId ?? throw new ShareException("Filtervorlagen gehören zu einem Benutzer. Übernimm sie in der Oberfläche.");
        var user = await db.Users.FirstAsync(u => u.Id == me, ct);
        var area = content["area"]?.ToString() ?? "";
        JsonNode? Back(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: return new JsonObject(o.Select(p => (Key: Text(p.Key), p.Value)).Where(p => p.Key is not null).Select(p => KeyValuePair.Create(p.Key!, Back(p.Value))));
                case JsonArray a: return new JsonArray([.. a.Select(Back).Where(x => x is not null)]);
                case JsonValue v when v.TryGetValue(out string? s): return Text(s) is { } text ? JsonValue.Create(text) : null;
                default: return n?.DeepClone();
            }
        }
        string? Text(string s)
        {
            if (!s.StartsWith("cf:@", StringComparison.Ordinal)) return s;
            if (names.Find("field", s[4..]) is { } field) return "cf:" + field;
            notes.Add($"Eigenes Feld „{s[4..]}“ gibt es hier nicht.");
            return null;
        }
        if (area == Columns)
        {
            var keys = DeviceViews.CleanColumns(Strings(Back(content["columns"])));
            if (keys is not { Count: > 0 }) throw new ShareException("In den Spalten steht nichts, das hier passt.");
            user.DeviceColumnsJson = JsonSerializer.Serialize(keys, JsonSerializerOptions.Web);
            await db.SaveChangesAsync(ct);
            return (ViewId(me, Columns, "", Columns), Texts.Say(Views[Columns]));
        }
        if (!Views.ContainsKey(area)) throw new ShareException("Diese Liste gibt es hier nicht.");
        var list = DeviceViews.Parse(ViewsOf(user, area));
        var parts = local?.Split('|', 4);
        if (parts is { Length: 4 }) name = parts[3];
        else name = Free([.. list.Select(v => v.Name)], name, DeviceViews.MaxNameLength);
        var state = JsonSerializer.SerializeToElement(Back(content["state"]));
        var old = list.Find(v => v.Name == name);
        if (DeviceViews.Clean(name, state, content["scope"]?.ToString()) is not { } view) throw new ShareException("Die Filtervorlage ist beschädigt.");
        if (list.Count >= DeviceViews.MaxViews && old is null) throw new ShareException($"Mehr als {DeviceViews.MaxViews} Filtervorlagen gehen nicht. Lösche zuerst eine.");
        view = view with { Color = old?.Color ?? (TagStore.CleanColor(content["color"]?.ToString()) is { Length: > 0 } color ? color : null), Default = old?.Default ?? false };
        SetViews(user, area, DeviceViews.Serialize(DeviceViews.Save(list, view)));
        await db.SaveChangesAsync(ct);
        return (ViewId(me, area, view.Scope, view.Name), view.Name);
    }

    private async Task<(string, string)> NetworkInAsync(JsonObject content, List<string> notes, CancellationToken ct)
    {
        var fresh = Read<List<Kind>>(content["kinds"]) ?? [];
        var added = 0;
        if (await categories.ChangeAsync(db, list =>
        {
            foreach (var k in fresh)
            {
                var at = list.FindIndex(x => string.Equals(x.Label, k.Label, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) { if (list[at].Own) list[at] = list[at] with { Symbol = k.Symbol, Color = k.Color }; continue; }
                list.Insert(list[^1].Key == NetworkDeviceKinds.Other ? list.Count - 1 : list.Count, new(DeviceCategories.NewKey(), k.Label, k.Symbol, k.Color, k.Active));
                added++;
            }
            return null;
        }, ct) is { } problem) throw new ShareException(problem);
        var known = await ScanPorts.LoadAsync(db, ct);
        var all = known.Union((content["ports"] as JsonArray ?? []).Select(p => p!.GetValue<int>()).Where(p => p is > 0 and < 65536)).Order().ToList();
        if (all.Count > ScanPorts.Max) notes.Add($"Der Netzwerkscan sucht nach höchstens {ScanPorts.Max} Ports. Deine Liste bleibt, wie sie ist.");
        else if (all.Count > known.Count) await ScanPorts.SaveAsync(db, all, ct);
        notes.Add($"{added} neue Kategorien, {(all.Count > ScanPorts.Max ? 0 : all.Count - known.Count)} neue Ports.");
        return ("network", "Netzwerkerkennung");
    }
    private sealed record Kind(string Label, string Symbol, string Color, bool Active = true);
}
