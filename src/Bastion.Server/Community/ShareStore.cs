using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Api;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Server.Firewalls;
using Bastion.Server.Jobs;
using Bastion.Server.Languages;
using Bastion.Server.Library;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Packages;
using Bastion.Server.Patching;
using Bastion.Server.Recent;
using Bastion.Server.Sharing;
using Bastion.Server.Users;
using Bastion.Server.Workflows;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

/// <summary>Etwas, das hier liegt und geteilt werden kann.</summary>
/// <param name="Local">Kennung hier, je nach Art eine Id oder ein Name.</param>
public sealed record ShareItem(string Kind, string Local, [property: AsIs] string Name, [property: AsIs] string Description);

/// <summary>Was hinausgehen würde.</summary>
/// <param name="Removed">Was herausgenommen wurde.</param>
/// <param name="Needs">Was es zum Arbeiten braucht, als Art und Kennung hier.</param>
public sealed record ShareDraft(string Name, string Description, string Vendor, IReadOnlyList<string> Systems, JsonObject Content, IReadOnlyList<string> Removed, IReadOnlyList<(string Kind, string Local)> Needs);

/// <summary>Liest alles Teilbare in einer Form, die in jedes Bastion passt, und schreibt es wieder zurück (ab 0.111.0).</summary>
public sealed partial class ShareStore(BastionDbContext db, UserAccess userAccess, ScriptLibrary library, ScriptIndex scripts, SnmpTemplates snmp, CheckService checks, CheckPackageStore checkPackages, AssignmentStore assignments, WorkflowStore workflows,
    LanguageStore languages, DeviceCategories categories, JobService jobs, JobSettings jobSettings, PackageService packages, PatchService patching, ApiRunner runner, IHttpContextAccessor accessor, TimeProvider time)
{
    /// <summary>Diese Regeln in „Dann“ passen in jedes Bastion. Alles andere nennt Konten, Ordner oder Quellen von hier.</summary>
    private static readonly HashSet<string> OpenActions = ["remote", "sensors", "tools", "maintenance", "scan", "checks", "patch", "software", "job"];
    /// <summary>Listen mit Filtervorlagen. Die der Benutzerliste nennt Personen und bleibt hier.</summary>
    private static readonly Dictionary<string, string> Views = new() { ["device"] = "Geräteliste", ["alarm"] = "Alarme", ["package"] = "Check-Pakete", ["infra"] = "Inventar", ["columns"] = "Spalten der Geräteliste" };
    private const string Columns = "columns", LocalKey = "$local";
    /// <summary>Quellen, die jedes Bastion hat. Eigene Pakete und Quellen aus Erweiterungen gehen nicht hinaus.</summary>
    private static readonly Dictionary<string, string> Sources = new() { ["winget"] = "windows", ["brew"] = "macos", ["apt"] = "linux", ["dnf"] = "linux", ["flatpak"] = "linux", ["snap"] = "linux" };

    private string By => userAccess.UserName;
    private static JsonObject Json(object value) => JsonSerializer.SerializeToNode(value, ShareEntry.Json)!.AsObject();
    private static JsonNode? Node(object? value) => JsonSerializer.SerializeToNode(value, ShareEntry.Json);
    private static Guid Id(string local) => Guid.TryParse(local, out var id) ? id : Guid.Empty;

    /// <summary>Kennung eines mitgelieferten Teils: immer dieselbe, verrät aber nichts über dieses Bastion.</summary>
    public static Guid PartId(string kind, string local) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"bastion-part:{kind}:{local.ToLowerInvariant()}")).AsSpan(0, 16));

    // ---------- Liste ----------

    /// <summary>Alles einer Art, das sich teilen lässt.</summary>
    public async Task<List<ShareItem>> ListAsync(string kind, CancellationToken ct)
    {
        ShareItem Of(Guid id, string name, string about) => new(kind, id.ToString(), name, about);
        List<ShareItem> list = kind switch
        {
            ShareKinds.Script => [.. (await db.Scripts.AsNoTracking().Select(x => new { x.Id, x.Name, x.Description }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.Workflow => [.. (await db.Workflows.AsNoTracking().Select(x => new { x.Id, x.Name, x.Description }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.Assignment => [.. (await db.AssignmentRules.AsNoTracking().Where(r => r.PilotOf == null).Select(x => new { x.Id, x.Name }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, ""))],
            ShareKinds.Job => [.. (await db.Jobs.AsNoTracking().ToListAsync(ct)).Where(j => !JobRules.OnlyOne(j)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.CheckPackage => [.. (await db.CheckPackages.AsNoTracking().Select(x => new { x.Id, x.Name, x.Description }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.Snmp => [.. (await db.SnmpTemplates.AsNoTracking().Select(x => new { x.Id, x.Name, x.Description }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.Command => [.. (await db.AiCommands.AsNoTracking().Select(x => new { x.Id, x.Name, x.Description }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.OpnSense => [.. (await RunTemplates.ListAsync(db.FirewallTemplates, OpnSamples.Shipped, ct)).Where(t => !t.BuiltIn || t.Changed).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.MikroTik => [.. (await RunTemplates.ListAsync(db.MikroTikTemplates, RosSamples.Shipped, ct)).Where(t => !t.BuiltIn || t.Changed).Select(x => Of(x.Id, x.Name, x.Description))],
            ShareKinds.Programs => [.. (await db.PackageConfigs.AsNoTracking().Where(c => Sources.Keys.Contains(c.Source)).Select(x => new { x.Id, x.Name }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, ""))],
            ShareKinds.Patch => [.. (await db.PatchPolicies.AsNoTracking().Select(x => new { x.Id, x.Name }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, ""))],
            ShareKinds.Fields => [.. (await db.CustomFieldCategories.AsNoTracking().Where(c => db.CustomFields.Any(f => f.CategoryId == c.Id)).Select(x => new { x.Id, x.Name }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, ""))],
            ShareKinds.Language => [.. languages.All.Where(l => !l.IsGerman && languages.State(l) is { Own: > 0 }).Select(l => new ShareItem(kind, l.Code, l.Name, ""))],
            ShareKinds.View => await ViewsAsync(ct),
            ShareKinds.Message => [.. (await db.Templates.AsNoTracking().Where(t => t.Kind == MessageTexts.Kind && !t.Gone).Select(x => new { x.Id, x.Name, x.Hint }).ToListAsync(ct)).Select(x => Of(x.Id, x.Name, x.Hint))],
            ShareKinds.Network => [new(kind, "network", "Kategorien und Ports für den Netzwerkscan", "")],
            _ => [],
        };
        return [.. list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task<List<ShareItem>> ViewsAsync(CancellationToken ct)
    {
        if (userAccess.UserId is not { } me || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == me, ct) is not { } user) return [];
        List<ShareItem> list = [.. Views.Keys.Where(a => a != Columns).SelectMany(area => DeviceViews.Parse(ViewsOf(user, area)).Select(v => new ShareItem(ShareKinds.View, ViewId(me, area, v.Scope, v.Name), v.Name, Texts.Say(Views[area]))))];
        if (user.DeviceColumnsJson is { Length: > 4 }) list.Add(new(ShareKinds.View, ViewId(me, Columns, "", Columns), Texts.Say(Views[Columns]), ""));
        return list;
    }
    private static string ViewId(Guid user, string area, string scope, string name) => $"{user}|{area}|{scope}|{name}";
    private static string? ViewsOf(UserEntity u, string area) => area switch { "device" => u.DeviceViewsJson, "alarm" => u.AlarmViewsJson, "package" => u.PackageViewsJson, "infra" => u.InfraViewsJson, _ => null };
    private static void SetViews(UserEntity u, string area, string json)
    {
        if (area == "device") u.DeviceViewsJson = json; else if (area == "alarm") u.AlarmViewsJson = json; else if (area == "package") u.PackageViewsJson = json; else if (area == "infra") u.InfraViewsJson = json;
    }

    // ---------- Hinaus ----------

    /// <summary>So geht es hinaus: Namen statt Kennungen, ohne Kunden, Geräte, Personen, Adressen und Kennwörter.</summary>
    public async Task<ShareDraft> OutAsync(string kind, string local, PortableNames names, CancellationToken ct)
    {
        List<string> gone = [];
        List<(string, string)> needs = [];
        var id = Id(local);
        HashSet<string> own = [];
        string? Ref(string to, string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (names.Of(to, value) is not { } name) { gone.Add("Verweis auf etwas, das es nicht mehr gibt"); return null; }
            if (own.Contains(value)) { gone.Add("Eigene Pakete und Pakete aus Erweiterungen"); return null; }
            needs.Add((to, value));
            return name;
        }
        ShareDraft Done(string name, string about, string vendor, IEnumerable<string> systems, JsonObject content) => new(name, about, vendor, ShareKinds.CleanSystems(systems), content, [.. gone.Distinct()], [.. needs.Distinct()]);
        ShareException Gone() => new("Diesen Eintrag gibt es hier nicht mehr.");
        switch (kind)
        {
            case ShareKinds.Script:
            {
                var s = await db.Scripts.AsNoTracking().Include(x => x.Current).Include(x => x.Category).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                var d = ScriptDefinition.Parse(s.Current?.DefinitionJson);
                if (d.Inputs.Any(i => i.Type == ScriptTypes.Password && i.Default.Length > 0)) gone.Add("Vorgaben von Kennwörtern");
                if (d.Inputs.Any(i => i.Field.Length > 0) || d.Outputs.Any(o => o.Field.Length > 0)) gone.Add("Verbindungen zu eigenen Feldern");
                if (d.Heal != new ScriptHeal()) gone.Add("Selbstheilung");
                return Done(s.Name, s.Description, "", d.Platforms, Json(new { key = s.Key, category = s.Category?.Name ?? "", author = s.Author, license = s.License, checks = s.ForChecks, jobs = s.ForJobs, workflows = s.ForWorkflows, definition = ScriptLibrary.Strip(d) }));
            }
            case ShareKinds.Workflow:
            {
                var w = await db.Workflows.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                foreach (var s in WorkflowDefinition.Parse(w.DefinitionJson).Steps)
                    foreach (var f in WorkflowCatalog.StepOf(s.Kind)?.Fields.Where(f => f.Type is "script" or "job" or "block" or "workflow") ?? [])
                        if (s.With.GetValueOrDefault(f.Key) is { Length: > 0 } wanted && names.Of(f.Type, wanted) is not null && wanted != local) needs.Add((f.Type is "block" ? ShareKinds.Workflow : f.Type, wanted));
                var (item, removed) = WorkflowTransfer.Out(w, names, true);
                gone.AddRange(removed);
                return Done(w.Name, w.Description, "", [], Json(new { block = w.Kind == WorkflowEntity.Block, minutes = w.Minutes, tags = w.Tags, definition = item.Definition }));
            }
            case ShareKinds.Job:
            {
                var j = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                var form = JobInput.Of(j);
                var o = JobRules.Options(j);
                var options = Json(o with { ScriptId = null, Values = null, ScriptName = null });
                if (o.ScriptId is { } script)
                {
                    options["script"] = Ref(ShareKinds.Script, script.ToString());
                    if (o.Values is { Count: > 0 } values) options["values"] = JsonNode.Parse(WorkflowTransfer.Values(ScriptIndex.Write(values), true, gone));
                }
                if (o is { Block: { } block, Values: { Count: > 0 } given } && Blocks.BlockCatalog.Find(block)?.Script.Definition is { } made)
                {
                    // Schalter, Auswahl und Zahlen verraten nichts. Freie Texte, Kennwörter und hochgeladene Dateien bleiben hier.
                    bool Plain(string key) => made.Inputs.FirstOrDefault(i => i.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) is { } i && i.Type is ScriptTypes.Bool or ScriptTypes.Choice or ScriptTypes.Number;
                    foreach (var (key, _) in given.Where(v => !Plain(v.Key) && v.Value.Value.Length > 0)) gone.Add($"Eingabe „{made.Inputs.FirstOrDefault(i => i.Name == key)?.Label ?? key}“");
                    options["values"] = JsonNode.Parse(ScriptIndex.Write(given.Where(v => Plain(v.Key)).ToDictionary(v => v.Key, v => v.Value)));
                }
                if (o.Source == SoftwareSets.Key) throw new ShareException("Softwarepakete gibt es nur auf diesem Server. Nimm im Job einzelne Programme, dann kannst du ihn teilen.");
                if (o.Source == OwnPackaging.Manager) throw new ShareException("Eigene Pakete gibt es nur auf diesem Server. Einen Job damit kannst du nicht teilen.");
                if (o.Macs is { Count: > 0 }) { gone.Add("MAC-Adressen"); options.Remove("macs"); }
                if (j.Rules.Count + j.Devices.Count > 0) gone.Add("Zuweisungen und Geräte");
                return Done(j.Name, j.Description, "", o.ScriptOs ?? [], Json(new { kind = j.Kind, options, plan = form.Plan, alarm = form.Alarm, warnAlarm = form.WarnAlarm, retry = form.Retry, holidays = form.Holidays, secure = form.Secure, waves = form.Waves is { } w ? w with { Devices = [] } : null }));
            }
            case ShareKinds.CheckPackage:
            {
                var p = await db.CheckPackages.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                var s = CheckPackageStore.Read(p, await db.Checks.AsNoTracking().Where(c => c.PackageId == id).ToListAsync(ct));
                HashSet<string> systems = [];
                List<CheckService.Input> list = [];
                foreach (var c in s.Checks!)
                {
                    var sensor = checks.Sensors.Find(c.Sensor);
                    var settings = CheckSecrets.Strip(sensor, c.Settings) ?? [];
                    if (settings.Count < (c.Settings?.Count ?? 0)) gone.Add($"Kennwort im Check „{c.Name}“");
                    if (c.Sensor == ScriptChecks.SensorId)
                    {
                        if (scripts.Find(settings.GetValueOrDefault(ScriptChecks.ScriptField))?.Definition is { } d) systems.UnionWith(d.Platforms);
                        settings[ScriptChecks.ScriptField] = Ref(ShareKinds.Script, settings.GetValueOrDefault(ScriptChecks.ScriptField)) ?? "";
                        if (c.Settings!.GetValueOrDefault(ScriptChecks.ValuesField) is { Length: > 0 } values) settings[ScriptChecks.ValuesField] = WorkflowTransfer.Values(values, true, gone);
                    }
                    else if (c.Sensor == SnmpTemplateSensor.SensorId) { settings[SnmpTemplateSensor.TemplateField] = Ref(ShareKinds.Snmp, settings.GetValueOrDefault(SnmpTemplateSensor.TemplateField)) ?? ""; systems.Add("snmp"); }
                    else if (sensor is not null)
                    {
                        systems.UnionWith(sensor.Platforms ?? []);
                        foreach (var f in sensor.Fields.Where(f => f.Type is "host" or "text"))
                            if (settings.GetValueOrDefault(f.Key) is { Length: > 0 } text && (f.Type == "host" || f.Key == sensor.Subject) && Example(text) is { } example) { settings[f.Key] = example; gone.Add($"Adresse im Check „{c.Name}“"); }
                    }
                    list.Add(c with { Settings = settings });
                }
                foreach (var b in s.Branches ?? []) gone.AddRange(names.Out(b.Filter, true).Select(_ => "Werte in Bedingungen"));
                if (s.Exceptions is { Count: > 0 }) gone.Add("Ausnahmen");
                return Done(p.Name, p.Description, "", systems, Json(new { branches = s.Branches, otherwise = s.Else, checks = list, skipGlobals = s.SkipGlobals }));
            }
            case ShareKinds.Assignment:
            {
                var r = await db.AssignmentRules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                var (s, _) = await assignments.CurrentAsync(r, ct);
                // Eigene Pakete bleiben hier, der Rest der Zuweisung geht trotzdem hinaus.
                own = [.. (await db.PackageConfigs.AsNoTracking().Where(c => !Sources.Keys.Contains(c.Source)).Select(c => c.Id).ToListAsync(ct)).Select(c => c.ToString())];
                Dictionary<string, JsonNode?>? Actions(Dictionary<string, AssignmentState.Action>? list)
                {
                    Dictionary<string, JsonNode?> kept = [];
                    foreach (var (key, action) in list ?? [])
                    {
                        if (!OpenActions.Contains(key)) { gone.Add(action.Summary is { Length: > 0 } ? $"Aktion: {action.Summary}" : "Aktion"); continue; }
                        kept[key] = key switch
                        {
                            "checks" => Linked(ShareKinds.CheckPackage, "packages"), "software" => Linked(ShareKinds.Programs, "configs"), "job" => Linked(ShareKinds.Job, "jobs"), "patch" => Linked(ShareKinds.Patch, "policy"), _ => JsonNode.Parse(action.Json),
                        };
                        JsonNode Linked(string to, string field) => JsonNode.Parse(action.Json)![field] is JsonArray many ? new JsonObject { [field] = new JsonArray([.. many.Select(x => Ref(to, x?.ToString())).OfType<string>().Select(x => (JsonNode)x)]) } : new JsonObject { [field] = Ref(to, JsonNode.Parse(action.Json)![field]?.ToString()) };
                    }
                    return kept.Count > 0 ? kept : null;
                }
                foreach (var rule in s.Rules ?? []) gone.AddRange(names.Out(rule.Filter, true).Select(_ => "Werte in Bedingungen"));
                if (!s.AllCustomers) gone.Add("Kunden und Standorte");
                if (s.Exceptions is { Count: > 0 }) gone.Add("Ausnahmen");
                return Done(r.Name, "", "", [], Json(new { priority = s.Priority, type = s.Type, tags = s.Tags, skipGlobals = s.SkipGlobals, rules = (s.Rules ?? []).Select(x => new { x.Name, x.Filter, x.Off, x.Until, actions = Actions(x.Actions) }), otherwise = s.Else is null ? null : new { actions = Actions(s.Else.Actions) } }));
            }
            case ShareKinds.Snmp:
            {
                var t = await db.SnmpTemplates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                if (t.Secrets is not null || t.User.Length > 0) gone.Add("Community und Zugang für SNMP v3");
                return Done(t.Name, t.Description, t.Maker, ["snmp"], Json(new { category = t.Category, maker = t.Maker, deviceClass = t.DeviceClass, version = t.Version == SnmpOptions.V3 ? SnmpOptions.Versions[0] : t.Version, port = t.Port, timeout = t.TimeoutMs, retries = t.Retries, items = SnmpTemplateItem.Parse(t.ItemsJson) }));
            }
            case ShareKinds.Command:
            {
                var c = await db.AiCommands.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                return Done(c.Name, c.Description, "", new[] { c.WindowsScript.Length > 0 ? "windows" : "", c.LinuxScript.Length > 0 ? "linux" : "", c.MacScript.Length > 0 ? "macos" : "" }, Json(new { windowsShell = c.WindowsShell, windows = c.WindowsScript, linux = c.LinuxScript, mac = c.MacScript, changes = c.Changes, seconds = c.Seconds }));
            }
            case ShareKinds.OpnSense:
            {
                var t = await RunTemplates.FindAsync(db.FirewallTemplates, OpnSamples.Shipped, id, ct) ?? throw Gone();
                return Done(t.Name, t.Description, "Deciso", ["opnsense"], Json(new { items = JsonNode.Parse(t.Body) }));
            }
            case ShareKinds.MikroTik:
            {
                var t = await RunTemplates.FindAsync(db.MikroTikTemplates, RosSamples.Shipped, id, ct) ?? throw Gone();
                return Done(t.Name, t.Description, "MikroTik", ["mikrotik"], Json(new { script = t.Body }));
            }
            case ShareKinds.Programs:
            {
                var c = await db.PackageConfigs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                if (!Sources.TryGetValue(c.Source, out var system)) throw new ShareException("Eigene Pakete und Pakete aus Erweiterungen lassen sich nicht teilen.");
                // Was aus Softwarepaketen kommt, geht als einzelne Programme mit.
                c.FromSets = packages.Book.Configs.FirstOrDefault(x => x.Id == c.Id)?.FromSets ?? [];
                var list = PackageRules.Packages(c);
                if (list.Any(p => p.Parameters is { Length: > 0 })) gone.Add("Parameter der Programme");
                if (c.Rules.Count > 0) gone.Add("Zuweisungen");
                return Done(c.Name, "", "", [system], Json(new { source = c.Source, auto = c.Auto, kiosk = c.Kiosk, kioskRemove = c.KioskRemove, runAs = c.RunAs, what = c.What, tags = c.Tags, packages = list.Select(p => p with { Parameters = null }), schedule = c.Schedule == Timetable.Once ? "none" : c.Schedule, times = c.Times, missed = c.Missed, atBoot = c.AtBoot || c.Schedule == Timetable.Once, every = c.Every, fromBoot = c.FromBoot, repeat = c.Repeat, days = c.Days, day = c.MonthDay, week = c.MonthWeek }));
            }
            case ShareKinds.Patch:
            {
                var p = await db.PatchPolicies.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                if (p.Rules.Count > 0) gone.Add("Zuweisungen");
                return Done(p.Name, "", "Microsoft", ["windows"], Json(new { priority = p.Priority, mode = p.Mode, office = p.Office, approvals = PatchRules.Approvals(p), schedule = p.Schedule, times = p.Times, missed = p.Missed, atBoot = p.AtBoot, every = p.Every, fromBoot = p.FromBoot, repeat = p.Repeat, days = p.Days, day = p.MonthDay, week = p.MonthWeek, restart = p.Restart, postpone = p.Postpone, asks = p.Asks, askEvery = p.AskEvery, warnings = p.Warnings }));
            }
            case ShareKinds.Fields:
            {
                var c = await db.CustomFieldCategories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw Gone();
                var fields = await db.CustomFields.AsNoTracking().Where(f => f.CategoryId == id).OrderBy(f => f.Position).ThenBy(f => f.Name).ToListAsync(ct);
                if (fields.Any(f => f.OnlyJson is not null)) gone.Add("„Nur bei“");
                if (fields.Any(f => f.ScriptWindows.Length + f.ScriptUnix.Length > 0)) gone.Add("Skripte, die Felder füllen");
                if (fields.Any(f => f.DefaultValue.Length > 0 && f.Type is "password" or "user")) gone.Add("Vorgaben von Kennwörtern und Benutzern");
                return Done(c.Name, "", "", [], Json(new { fields = fields.Select(f => new { techName = f.TechName, name = f.Name, description = f.Description, type = f.Type, targets = f.Targets, inheritTo = f.InheritTo, mask = f.Mask, options = f.Options, colors = f.OptionColors, multiple = f.Multiple, required = f.Required, defaultValue = f.Type is "password" or "user" ? "" : f.DefaultValue }) }));
            }
            case ShareKinds.Language:
            {
                if (languages.Export(local) is not { } bytes || JsonNode.Parse(bytes)?.AsObject() is not { } file) throw Gone();
                if (file["texts"] is JsonObject texts) foreach (var empty in texts.Where(t => t.Value?.ToString() is not { Length: > 0 }).Select(t => t.Key).ToList()) texts.Remove(empty);
                return Done(file["name"]?.ToString() ?? local, "", "", [], file);
            }
            case ShareKinds.View: return await ViewOutAsync(local, names, gone, Done, Gone, ct);
            case ShareKinds.Message:
            {
                var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Kind == MessageTexts.Kind, ct) ?? throw Gone();
                return Done(t.Name, t.Hint, "", [], JsonNode.Parse(t.Json)!.AsObject());
            }
            case ShareKinds.Network:
                return Done("Netzwerkerkennung", "", "", [], Json(new { kinds = NetworkDeviceKinds.All.Where(k => k.Own).Select(k => new { k.Label, k.Symbol, k.Color, k.Active }), ports = await ScanPorts.LoadAsync(db, ct) }));
            default: throw new ShareException("Diese Art lässt sich nicht teilen.");
        }
    }

    private async Task<ShareDraft> ViewOutAsync(string local, PortableNames names, List<string> gone, Func<string, string, string, IEnumerable<string>, JsonObject, ShareDraft> done, Func<ShareException> missing, CancellationToken ct)
    {
        if (local.Split('|', 4) is not [var owner, var area, var scope, var name] || Id(owner) != userAccess.UserId || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userAccess.UserId, ct) is not { } user) throw missing();
        if (area == Columns)
        {
            var own = JsonNode.Parse(user.DeviceColumnsJson ?? "null") ?? throw missing();
            return done(Texts.Say(Views[Columns]), "", "", [], new JsonObject { ["area"] = Columns, ["columns"] = Scrub(own, names, gone) });
        }
        var view = DeviceViews.Parse(ViewsOf(user, area)).Find(v => v.Name == name && v.Scope == scope) ?? throw missing();
        return done(view.Name, Texts.Say(Views[area]), "", [], new JsonObject { ["area"] = area, ["scope"] = view.Scope, ["color"] = view.Color, ["state"] = Scrub(JsonNode.Parse(view.State.GetRawText()), names, gone) });
    }

    /// <summary>Nimmt aus einem Filter alles heraus, was einen Kunden, ein Gerät oder eine Person nennt. Eigene Felder stehen danach mit Namen da.</summary>
    private static JsonNode? Scrub(JsonNode? node, PortableNames names, List<string> gone)
    {
        var secret = names.Private();
        JsonNode? Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: return new JsonObject(o.Select(p => (Key: Text(p.Key), Value: Walk(p.Value))).Where(p => p.Key is not null && p.Value is not null).Select(p => KeyValuePair.Create(p.Key!, p.Value)));
                case JsonArray a: return new JsonArray([.. a.Select(Walk).Where(x => x is not null)]);
                case JsonValue v when v.TryGetValue(out string? s): return Text(s) is { } text ? JsonValue.Create(text) : null;
                default: return n?.DeepClone();
            }
        }
        string? Text(string s)
        {
            if (s.StartsWith("cf:", StringComparison.Ordinal)) return names.Of("field", s[3..]) is { } field ? "cf:@" + field : null;
            if (names.Of("field", s) is { } plain) return "cf:@" + plain;
            if (!secret.Contains(s.Trim()) && !names.IsPrivateId(s)) return s;
            gone.Add("Namen von Kunden, Geräten oder Personen im Filter");
            return null;
        }
        return Walk(node);
    }

    [GeneratedRegex(@"^(https?://)?([^/\s]+)(/.*)?$", RegexOptions.IgnoreCase)] private static partial Regex Address();
    /// <summary>Eine Adresse wird zum Beispiel, was dahinter steht, fällt weg. Texte ohne Punkt oder Doppelpunkt sind keine Adresse, zum Beispiel der Name eines Dienstes.</summary>
    internal static string? Example(string text)
        => Address().Match(text.Trim()) is { Success: true } m && (m.Groups[1].Length > 0 || m.Groups[2].Value.AsSpan().IndexOfAny(".:") >= 0) ? m.Groups[1].Value + (IsAddress(m.Groups[2].Value) ? "192.0.2.1" : "beispiel.example") : null;
    private static bool IsAddress(string host) => System.Net.IPAddress.TryParse(host, out _);
}
