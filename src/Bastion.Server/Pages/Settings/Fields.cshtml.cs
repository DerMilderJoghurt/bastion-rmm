using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Verwaltung der eigenen Felder (ab 0.29.0).</summary>
[RequirePermission(Permissions.CustomFieldsManageView, global: true, Change = Permissions.CustomFieldsManageEdit)]
[HandlerPermission(Permissions.CustomFieldsManageDelete, "Delete", "DeleteCategory")]
[HandlerPermission(Permissions.CustomFieldsScripts, "TestScript")]
public sealed class FieldsModel(BastionDbContext db, AuditLog audit, UserAccess users, CustomFieldService service, FieldScripts runner, AssignmentStore assignments, AgentConnectionTracker tracker) : PageModel
{
    /// <summary>Alles, was die Seite zum Zeichnen braucht. Nach jeder Änderung schickt der Server es neu.</summary>
    public object Data { get; private set; } = new();

    public async Task OnGetAsync(CancellationToken ct) => Data = await LoadAsync(ct);

    private async Task<object> LoadAsync(CancellationToken ct)
    {
        var fields = await CustomFieldService.OrderedAsync(db, ct);
        var counts = await db.CustomFieldValues.GroupBy(v => v.FieldId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var rules = await RuleUsageAsync(ct);
        var names = fields.Any(f => f.Field.Type == "user") ? await CustomFieldService.UsersAsync(db, ct) : null;
        var access = await users.GetAsync(ct);
        var words = fields.Any(f => f.Field.OnlyJson is not null) ? await AssignmentWords.LoadAsync(db, ct) : null;
        return new
        {
            categories = (await db.CustomFieldCategories.AsNoTracking().OrderBy(c => c.Position).ThenBy(c => c.Name).ToListAsync(ct)).Select(c => new { id = c.Id, name = c.Name }),
            fields = fields.Select(x =>
            {
                var f = x.Field;
                return new
                {
                    id = f.Id, categoryId = f.CategoryId, techName = f.TechName, name = f.Name, type = f.Type, targets = f.Targets, targetText = CustomFieldRules.TargetText(f), only = FieldReach.Of(f).Select(e => new { kind = e.Kind, id = e.Id, tag = e.Tag, name = words!.NameOf(e) }), mask = f.Mask, description = f.Description,
                    options = f.Options.Select(o => new { name = o, color = CustomFieldRules.ColorOf(f, o) }), multiple = f.Multiple, inheritTo = f.InheritTo, inheritText = CustomFieldRules.HeirText(f), required = f.Required, defaultValue = f.DefaultValue,
                    defaultText = f.DefaultValue.Length == 0 ? "" : CustomFieldRules.Display(f, f.DefaultValue, names), scripts = f.ScriptWindows.Length + f.ScriptUnix.Length > 0,
                    // Der Text der Skripte geht nur an den, der sie ändern darf.
                    scriptWindows = access.HasGlobal(Permissions.CustomFieldsScripts) ? f.ScriptWindows : "", scriptUnix = access.HasGlobal(Permissions.CustomFieldsScripts) ? f.ScriptUnix : "",
                    values = counts.GetValueOrDefault(f.Id), rules = rules.GetValueOrDefault(f.Id)?.Select(r => r.Rule).Distinct().Count() ?? 0,
                };
            }),
            users = (await CustomFieldService.UsersAsync(db, ct)).OrderBy(u => u.Value, StringComparer.CurrentCultureIgnoreCase).Select(u => new { id = u.Key, name = u.Value }),
            canScripts = access.HasGlobal(Permissions.CustomFieldsScripts),
        };
    }

    /// <summary>
    /// Wo ein Feld einen eigenen Wert hat (ab 0.36.0): Kunden, Standorte und Geräte, die der Benutzer sehen darf.
    /// Passwörter erscheinen nur als Punkte.
    /// </summary>
    public async Task<IActionResult> OnGetUsageAsync(Guid id, CancellationToken ct)
    {
        var field = await db.CustomFields.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct);
        if (field is null) return NotFound();
        var access = await users.GetAsync(ct);
        var values = await db.CustomFieldValues.AsNoTracking().Where(v => v.FieldId == id).ToListAsync(ct);
        var targets = new Dictionary<Guid, FieldTarget>();
        foreach (var scope in values.GroupBy(v => v.Scope))
            foreach (var target in await FieldTarget.LoadAsync(db, access, scope.Key, [.. scope.Select(v => v.TargetId)], ct)) targets[target.Id] = target;
        var names = field.Type == "user" ? await CustomFieldService.UsersAsync(db, ct) : null;
        string Show(string v) => CustomFieldRules.Display(field, v, names);
        var outside = await OutsideAsync(field, values, ct);
        var rows = values.Where(v => targets.ContainsKey(v.TargetId)).Select(v =>
        {
            var t = targets[v.TargetId];
            return new
            {
                scope = t.Scope, label = CustomFieldRules.Targets.First(x => x.Key == t.Kind).One, name = t.Name, context = t.Scope switch { "customer" => "", "site" => t.Customer, _ => t.Customer.Length == 0 ? "nicht zugeordnet" : $"{t.Customer}{(t.Site.Length > 0 ? " · " + t.Site : "")}" },
                href = t.Kind == "network" ? $"/network-devices/{t.Id}" : t.Scope == "device" ? $"/devices/{t.Id}" : $"/{t.Scope}s/{t.Id}", value = Show(v.Value), updated = v.UpdatedUtc, by = v.UpdatedBy, scripted = v.Scripted,
                // Ziel ausgeschaltet oder nicht unter „Nur bei“: Der Wert ist noch da, zählt aber nicht.
                off = !CustomFieldRules.SettableAt(field, t.Kind) ? "Zählt nicht, Ziel ist aus" : outside.Contains(v.TargetId) ? "Zählt nicht, nicht unter „Nur bei“" : null,
            };
        }).ToList();
        return new JsonResult(new { field = field.Name, total = values.Count, hidden = values.Count - rows.Count, rows });
    }

    /// <summary>Welche Regeln ein Feld im Filter verwenden, mit dem Wert, nach dem sie suchen.</summary>
    private async Task<Dictionary<Guid, List<(string Rule, string Value)>>> RuleUsageAsync(CancellationToken ct, IReadOnlySet<Guid>? rules = null)
    {
        var result = new Dictionary<Guid, List<(string, string)>>();
        foreach (var r in await db.AssignmentRules.AsNoTracking().Where(r => rules == null ? r.PilotOf == null : rules.Contains(r.Id) || r.PilotOf != null && rules.Contains(r.PilotOf.Value)).ToListAsync(ct))
            foreach (var node in AssignmentBranches.Of(r).Nodes.Where(n => n.Field == "custom"))
                if (Guid.TryParse(node.Key, out var id))
                    (result.TryGetValue(id, out var l) ? l : result[id] = []).Add((r.Name, node.Value ?? ""));
        return result;
    }

    /// <summary>Eingaben des Fensters „Feld bearbeiten“.</summary>
    public sealed class FieldInput
    {
        public Guid? Id { get; set; }
        public Guid? CategoryId { get; set; }
        public string? TechName { get; set; }
        public string? Name { get; set; }
        public string? Type { get; set; }
        public List<string> Targets { get; set; } = [];
        public string? Mask { get; set; }
        /// <summary>„Nur bei“ als JSON-Liste, leer = überall.</summary>
        public string? Only { get; set; }
        /// <summary>JSON-Liste von <see cref="CustomFieldRules.OptionInput"/>.</summary>
        public string? Options { get; set; }
        public bool Multiple { get; set; }
        public bool Required { get; set; }
        public List<string> InheritTo { get; set; } = [];
        public string? DefaultValue { get; set; }
        public string? Description { get; set; }
        public string? ScriptWindows { get; set; }
        public string? ScriptUnix { get; set; }
        /// <summary>Der Benutzer hat die Rückfragen gesehen und zugestimmt.</summary>
        public bool Confirmed { get; set; }
    }

    private JsonResult Fail(string message) => new(new { error = message });
    private async Task<JsonResult> DoneAsync(string message, CancellationToken ct) => new(new { message, data = await LoadAsync(ct) });

    /// <summary>Speichert ein Feld. Betrifft es vorhandene Werte, kommen erst Rückfragen zurück.</summary>
    public async Task<IActionResult> OnPostSaveAsync([FromForm] FieldInput input, CancellationToken ct)
    {
        var name = Validation.Clean(input.Name, 100);
        var tech = Validation.Clean(input.TechName, 64);
        if (name.Length == 0) return Fail("Bitte einen Anzeigenamen angeben.");
        if (!CustomFieldRules.ValidTechName(tech)) return Fail("Der technische Name beginnt mit einem Buchstaben und enthält nur Buchstaben, Ziffern, _ oder -.");
        CustomFieldEntity? field;
        if (input.Id is { } existing)
        {
            field = await db.CustomFields.FirstOrDefaultAsync(f => f.Id == existing, ct);
            if (field is null) return Fail("Das Feld gibt es nicht mehr.");
        }
        else
        {
            if (input.Type is null || !CustomFieldRules.Types.ContainsKey(input.Type)) return Fail("Bitte einen Typ wählen.");
            field = new CustomFieldEntity { Id = Guid.CreateVersion7(), Type = input.Type, CreatedUtc = DateTimeOffset.UtcNow };
        }
        var targets = CustomFieldRules.Targets.Where(t => input.Targets.Contains(t.Key)).Select(t => t.Key).ToList();
        if (targets.Count == 0) return Fail("Bitte mindestens ein Ziel einschalten.");
        // Ist alles Gewählte inzwischen gelöscht, gölte das Feld sonst plötzlich überall.
        var wanted = AssignmentException.Parse(input.Only);
        var only = await assignments.CleanAsync(wanted, "", ct);
        if (wanted.Count > 0 && only.Count == 0) return Fail("Unter „Nur bei“ gibt es nichts davon mehr. Bitte neu wählen oder die Liste leeren.");
        var onlyJson = AssignmentException.Serialize([.. only.Select(e => new AssignmentException(e.Id, Kind: e.Kind, Tag: e.Tag))]);
        if (input.Id is { } own && (await RuleUsageAsync(ct, only.Where(e => e.Kind == "rule").Select(e => e.Id).ToHashSet())).TryGetValue(own, out var ring))
            return Fail($"Die Zuweisung „{ring[0].Rule}“ filtert selbst nach diesem Feld und kann darum nicht unter „Nur bei“ stehen.");
        if (input.CategoryId is { } cat && !await db.CustomFieldCategories.AnyAsync(c => c.Id == cat, ct)) return Fail("Die Kategorie gibt es nicht mehr.");
        if (await db.CustomFields.AnyAsync(f => f.Id != field.Id && f.TechName.ToLower() == tech.ToLower(), ct)) return Fail($"Den technischen Namen „{tech}“ hat schon ein anderes Feld.");
        List<CustomFieldRules.OptionInput> options;
        try { options = field.Type == "list" ? CustomFieldRules.ParseOptions(input.Options) : []; }
        catch (ArgumentException e) { return Fail(e.Message); }
        if (field.Type == "list" && options.Count == 0) return Fail("Eine Auswahlliste braucht mindestens einen Eintrag.");
        var mask = field.Type == "text" ? (input.Mask ?? "").Trim() : "";
        if (mask.Length > 300) mask = mask[..300];
        if (CustomFieldRules.CheckMask(mask) is { } maskError) return Fail(maskError);

        // Skripte laufen mit vollen Rechten auf den Geräten. Ohne das eigene Recht bleiben sie, wie sie sind.
        var canScripts = (await users.GetAsync(ct)).HasGlobal(Permissions.CustomFieldsScripts);
        var (windows, unix) = (field.ScriptWindows, field.ScriptUnix);
        if (canScripts)
        {
            var allowed = FieldScripts.Allowed(field.Type);
            windows = allowed && (targets.Contains("server") || targets.Contains("client")) ? Script(input.ScriptWindows) : "";
            unix = allowed && (targets.Contains("mac") || targets.Contains("linux") || targets.Contains(CustomFieldRules.AgentNetwork)) ? Script(input.ScriptUnix) : "";
            if (windows.Length > CustomFieldRules.MaxScript || unix.Length > CustomFieldRules.MaxScript) return Fail($"Ein Skript hat höchstens {Numbers.De(CustomFieldRules.MaxScript)} Zeichen.");
        }

        // Was passiert mit vorhandenen Werten?
        var values = input.Id is null ? [] : await db.CustomFieldValues.Where(v => v.FieldId == field.Id).ToListAsync(ct);
        var renamed = options.Where(o => o.Old is not null && o.Old != o.Name && field.Options.Contains(o.Old)).ToDictionary(o => o.Old!, o => o.Name!);
        var removed = field.Options.Where(o => options.All(x => x.Old != o) && !renamed.ContainsValue(o) && options.All(x => x.Name != o)).ToHashSet();
        var multiple = field.Type == "list" && input.Multiple;
        if (field.Multiple && !multiple && values.Count(v => v.Value.Contains('\n')) is > 0 and var several) return Fail($"„Mehrere Werte gleichzeitig“ lässt sich nicht ausschalten: {Times(several)} stehen mehrere Werte.");
        if (!input.Confirmed && input.Id is not null)
        {
            var questions = new List<string>();
            foreach (var gone in CustomFieldRules.Targets.Where(t => field.Targets.Contains(t.Key) && !targets.Contains(t.Key)))
            {
                var here = await CountAsync(values, gone.Key, ct);
                if (here > 0) questions.Add($"„{gone.Label}“ ist ausgeschaltet, dort {(here == 1 ? "steht noch 1 Wert" : $"stehen noch {here} Werte")}. Sie werden ausgeblendet und zählen nicht mehr, bleiben aber gespeichert.");
            }
            var kept = values.Where(v => v.Scope == "device" ? targets.Exists(t => t is not ("site" or "customer")) : targets.Contains(v.Scope)).ToList();
            var newly = (await OutsideAsync(new() { Id = field.Id, OnlyJson = onlyJson }, kept, ct)).Except(await OutsideAsync(field, kept, ct)).Count();
            if (newly > 0) questions.Add($"„Nur bei“ schließt {(newly == 1 ? "1 Stelle aus, an der schon ein Wert steht. Er wird" : $"{newly} Stellen aus, an denen schon ein Wert steht. Sie werden")} ausgeblendet und {(newly == 1 ? "zählt" : "zählen")} nicht mehr, {(newly == 1 ? "bleibt" : "bleiben")} aber gespeichert.");
            int With(string option) => values.Count(v => CustomFieldRules.Items(field, v.Value).Contains(option));
            foreach (var option in removed)
                if (With(option) is > 0 and var n) questions.Add($"Der Eintrag „{option}“ fällt weg. {Times(n)} ist er eingetragen und wird dort entfernt.");
            foreach (var (old, now) in renamed)
                if (With(old) is > 0 and var n) questions.Add($"„{old}“ heißt künftig „{now}“. {Times(n)} wird der Eintrag mit umbenannt.");
            var touched = removed.Concat(renamed.Keys).ToList();
            if (touched.Count > 0 && (await RuleUsageAsync(ct)).GetValueOrDefault(field.Id)?.Where(r => touched.Any(o => AssignmentFilter.SplitValues(r.Value).Contains(o, StringComparer.OrdinalIgnoreCase) || r.Value.Equals(o, StringComparison.OrdinalIgnoreCase))).Select(r => r.Rule).Distinct().ToList() is { Count: > 0 } rules)
                questions.Add($"{(rules.Count == 1 ? "Die Zuweisung" : "Die Zuweisungen")} {string.Join(", ", rules.Take(5).Select(r => $"„{r}“"))} {(rules.Count == 1 ? "filtert" : "filtern")} nach dem alten Namen. Bitte dort anpassen.");
            if (questions.Count > 0) return new JsonResult(new { questions });
        }

        var before = $"{field.Name} [{field.TechName}], Ziel {CustomFieldRules.TargetText(field)}{OnlyText(field)}, Standard: {field.DefaultValue}";
        var scripts = new List<string>();
        if (windows != field.ScriptWindows) scripts.Add(windows.Length == 0 ? "PowerShell-Skript entfernt" : "PowerShell-Skript geändert");
        if (unix != field.ScriptUnix) scripts.Add(unix.Length == 0 ? "Shell-Skript entfernt" : "Shell-Skript geändert");
        var moved = input.Id is null || field.CategoryId != input.CategoryId;
        (field.Name, field.TechName, field.CategoryId, field.Targets, field.Mask) = (name, tech, input.CategoryId, targets, mask);
        field.OnlyJson = onlyJson;
        field.InheritTo = [.. CustomFieldRules.Heirs.Select(h => h.Key).Where(k => input.InheritTo.Contains(k) && CustomFieldRules.Inherits(new() { Targets = targets, InheritTo = [k] }, k))];
        (field.ScriptWindows, field.ScriptUnix, field.Required) = (windows, unix, input.Required);
        // Umbenannte und entfernte Einträge in vorhandenen Werten nachziehen.
        if (renamed.Count + removed.Count > 0)
            foreach (var v in values)
            {
                var items = CustomFieldRules.Items(field, v.Value);
                var next = string.Join('\n', items.Where(i => !removed.Contains(i)).Select(i => renamed.GetValueOrDefault(i, i)));
                if (next == v.Value) continue;
                if (items.Any(removed.Contains))
                    db.CustomFieldChanges.Add(new() { FieldId = field.Id, TargetId = v.TargetId, AtUtc = DateTimeOffset.UtcNow, By = users.UserName, Before = CustomFieldRules.Display(field, v.Value), After = next.Length == 0 ? null : next.Replace("\n", ", ") });
                if (next.Length == 0) db.CustomFieldValues.Remove(v); else v.Value = next;
            }
        field.Multiple = multiple;
        field.Options = [.. options.Select(o => o.Name!)];
        field.OptionColors = [.. options.Select(o => o.Color ?? "")];
        try { field.DefaultValue = field.Type == "password" ? "" : await service.NormalizeAsync(field, input.DefaultValue, ct); }
        catch (ArgumentException e) { return Fail("Standardwert: " + e.Message); }
        field.Description = Validation.Clean(input.Description, 500);
        // Neu oder in einer anderen Kategorie: ans Ende.
        if (moved) field.Position = (await db.CustomFields.Where(f => f.CategoryId == field.CategoryId && f.Id != field.Id).MaxAsync(f => (int?)f.Position, ct) ?? -1) + 1;
        if (input.Id is null) db.CustomFields.Add(field);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(input.Id is null ? "customfield.create" : "customfield.update", field,
            string.Join(". ", scripts.Prepend(input.Id is null ? $"{CustomFieldRules.Types[field.Type]}, Ziel {CustomFieldRules.TargetText(field)}{OnlyText(field)}, Standard: {field.DefaultValue}" : $"vorher: {before}")), ct);
        return await DoneAsync(input.Id is null ? $"„{field.Name}“ angelegt." : $"„{field.Name}“ gespeichert.", ct);

        static string OnlyText(CustomFieldEntity f) => FieldReach.Of(f).Count is > 0 and var n ? $", nur bei {n} {(n == 1 ? "Auswahl" : "Auswahlen")}" + Heirs(f) : Heirs(f);
        static string Heirs(CustomFieldEntity f) => f.InheritTo.Count == 0 ? "" : $", vererbt an {CustomFieldRules.HeirText(f)}";
        static string Script(string? text) => (text ?? "").Replace("\0", "").ReplaceLineEndings("\n").Trim();
        static string Times(int n) => n == 1 ? "An 1 Stelle" : $"An {n} Stellen";
    }

    /// <summary>Ziele mit Wert, die nicht unter „Nur bei“ fallen.</summary>
    private async Task<HashSet<Guid>> OutsideAsync(CustomFieldEntity field, List<CustomFieldValueEntity> values, CancellationToken ct)
    {
        HashSet<Guid> outside = [];
        if (field.OnlyJson is null) return outside;
        foreach (var scope in values.GroupBy(v => v.Scope))
        {
            var ids = scope.Select(v => v.TargetId).ToList();
            var reach = await FieldReach.LoadAsync(db, [field], scope.Key, ids, ct);
            outside.UnionWith(ids.Where(id => !reach.Covers(field, id)));
        }
        return outside;
    }

    /// <summary>Was unter „Nur bei“ zur Wahl steht.</summary>
    public async Task<IActionResult> OnGetPlacesAsync(CancellationToken ct)
        => new JsonResult(await Assignments.ExceptionsModel.ItemsAsync(db, await users.GetAsync(ct), customerTags: true, ct), AssignmentState.Options);

    /// <summary>Wie viele Geräte, Standorte und Kunden das Feld mit diesen Zielen und diesem „Nur bei“ bekämen.</summary>
    public async Task<IActionResult> OnPostReachAsync([FromForm] FieldInput input, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var field = new CustomFieldEntity { Id = Guid.NewGuid(), Targets = input.Targets, OnlyJson = AssignmentException.Serialize(AssignmentException.Parse(input.Only)) };
        List<string> parts = [];
        foreach (var (scope, kinds) in new[] { ("device", CustomFieldRules.Targets.Where(t => t.Device).ToList()), ("site", CustomFieldRules.Targets.Where(t => t.Key == "site").ToList()), ("customer", CustomFieldRules.Targets.Where(t => t.Key == "customer").ToList()) })
        {
            if (!kinds.Exists(k => input.Targets.Contains(k.Key))) continue;
            var reach = await FieldReach.LoadAsync(db, [field], scope, null, ct);
            var n = (await FieldTarget.LoadAsync(db, access, scope, null, ct)).Count(t => CustomFieldRules.SettableAt(field, t.Kind) && reach.Covers(field, t.Id));
            parts.Add($"{Numbers.De(n)} {(scope, n) switch { ("device", 1) => "Gerät", ("device", _) => "Geräte", ("site", 1) => "Standort", ("site", _) => "Standorte", (_, 1) => "Kunde", _ => "Kunden" }}");
        }
        return new JsonResult(new { text = parts.Count == 0 ? "" : string.Join(", ", parts) });
    }

    /// <summary>Wie viele Werte stehen an Geräten dieser Art, an Standorten oder Kunden?</summary>
    private async Task<int> CountAsync(List<CustomFieldValueEntity> values, string target, CancellationToken ct)
    {
        if (target is "site" or "customer") return values.Count(v => v.Scope == target);
        var ids = values.Where(v => v.Scope == "device").Select(v => v.TargetId).ToList();
        if (ids.Count == 0) return 0;
        if (target == "network") return await db.NetworkDevices.CountAsync(d => ids.Contains(d.Id), ct);
        return (await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new AgentEntity { OsPlatform = a.OsPlatform, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride }).ToListAsync(ct))
            .Count(a => CustomFieldRules.KindOf(a) == target);
    }

    public sealed record OrderField(Guid Id, Guid? Category);
    public sealed record OrderRequest(IReadOnlyList<Guid>? Categories, IReadOnlyList<OrderField>? Fields);

    /// <summary>Reihenfolge nach dem Ziehen. Ein Feld kann dabei in eine andere Kategorie wandern.</summary>
    public async Task<IActionResult> OnPostOrderAsync([FromBody] OrderRequest request, CancellationToken ct)
    {
        var categories = await db.CustomFieldCategories.ToDictionaryAsync(c => c.Id, ct);
        if (request.Categories is { } order)
            for (var i = 0; i < order.Count; i++)
                if (categories.TryGetValue(order[i], out var c)) c.Position = i;
        var moved = new List<string>();
        if (request.Fields is { } list)
        {
            var fields = await db.CustomFields.ToDictionaryAsync(f => f.Id, ct);
            for (var i = 0; i < list.Count; i++)
            {
                if (!fields.TryGetValue(list[i].Id, out var f)) continue;
                var to = list[i].Category is { } c && categories.ContainsKey(c) ? c : (Guid?)null;
                if (f.CategoryId != to) moved.Add($"„{f.Name}“ nach „{(to is { } id ? categories[id].Name : "Ohne Kategorie")}“");
                (f.CategoryId, f.Position) = (to, i);
            }
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.category", "Eigene Felder", moved.Count > 0 ? string.Join(", ", moved) : "Reihenfolge geändert", ct);
        return await DoneAsync("", ct);
    }

    public async Task<IActionResult> OnPostCategoryAsync(Guid? id, string? name, CancellationToken ct)
    {
        var clean = Validation.Clean(name, 100);
        if (clean.Length == 0) return Fail("Bitte einen Namen für die Kategorie angeben.");
        if (await db.CustomFieldCategories.AnyAsync(c => c.Id != id && c.Name.ToLower() == clean.ToLower(), ct)) return Fail($"Eine Kategorie „{clean}“ gibt es schon.");
        var detail = "angelegt";
        if (id is { } existing)
        {
            if (await db.CustomFieldCategories.FirstOrDefaultAsync(c => c.Id == existing, ct) is not { } cat) return Fail("Die Kategorie gibt es nicht mehr.");
            detail = $"umbenannt, vorher: {cat.Name}";
            cat.Name = clean;
        }
        else db.CustomFieldCategories.Add(new CustomFieldCategoryEntity { Id = Guid.CreateVersion7(), Name = clean, Position = (await db.CustomFieldCategories.MaxAsync(c => (int?)c.Position, ct) ?? -1) + 1, CreatedUtc = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.category", clean, detail, ct);
        return await DoneAsync($"Kategorie „{clean}“ {(id is null ? "angelegt" : "gespeichert")}.", ct);
    }

    public async Task<IActionResult> OnPostDeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        if (await db.CustomFieldCategories.FirstOrDefaultAsync(c => c.Id == id, ct) is not { } cat) return await DoneAsync("", ct);
        db.CustomFieldCategories.Remove(cat);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.category", cat.Name, "gelöscht, Felder ohne Kategorie", ct);
        return await DoneAsync($"Kategorie „{cat.Name}“ gelöscht.", ct);
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken ct)
    {
        if (await db.CustomFields.FirstOrDefaultAsync(f => f.Id == id, ct) is not { } field) return await DoneAsync("", ct);
        if ((await RuleUsageAsync(ct)).TryGetValue(id, out var rules))
            return Fail($"„{field.Name}“ wird noch in {string.Join(", ", rules.Select(r => r.Rule).Distinct().Take(5).Select(r => $"„{r}“"))} verwendet. Erst dort entfernen.");
        db.CustomFields.Remove(field);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("customfield.delete", field, ct: ct);
        return await DoneAsync($"„{field.Name}“ gelöscht.", ct);
    }

    /// <summary>Geräte, auf denen sich ein Skript gerade testen lässt.</summary>
    public async Task<IActionResult> OnGetTestDevicesAsync(bool windows, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        if (!access.HasGlobal(Permissions.CustomFieldsScripts)) return Forbid();
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => (a.OsPlatform == "windows") == windows)
            .OrderBy(a => a.Hostname).Select(a => new { a.Id, a.Hostname, a.AgentVersion, Customer = a.Site!.Customer!.Name }).ToListAsync(ct);
        var ready = agents.Where(a => tracker.ConnectionIdOf(a.Id) is not null && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.FieldScriptsMinVersion)).ToList();
        return new JsonResult(new { devices = ready.Take(1000).Select(a => new { id = a.Id, name = a.Hostname, customer = a.Customer }), version = AgentFeatures.FieldScriptsMinVersion });
    }

    /// <summary>Führt ein noch nicht gespeichertes Skript einmal auf einem Gerät aus und prüft seine Ausgabe gegen das Feld.</summary>
    public async Task<IActionResult> OnPostTestScriptAsync(Guid device, string? script, [FromForm] FieldInput input, CancellationToken ct)
    {
        var access = await users.GetAsync(ct);
        var agent = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).FirstOrDefaultAsync(a => a.Id == device, ct);
        if (!access.HasGlobal(Permissions.CustomFieldsScripts))
        {
            await audit.WriteAsync("access.denied", agent is null ? "Eigene Felder" : agent, "Skript eines eigenen Felds", ct, "Recht fehlt");
            return Fail("Dafür fehlt dir das Recht.");
        }
        var text = (script ?? "").Replace("\0", "").Trim();
        if (agent is null) return Fail("Das Gerät gibt es nicht mehr.");
        if (text.Length is 0 or > CustomFieldRules.MaxScript) return Fail("Bitte ein Skript eingeben.");
        if (input.Type is null || !CustomFieldRules.Types.ContainsKey(input.Type) || !FieldScripts.Allowed(input.Type)) return Fail("Dieser Typ lässt sich nicht per Skript füllen.");
        if (CustomFieldRules.CheckMask(input.Mask ?? "") is { } maskError) return Fail(maskError);
        var field = new CustomFieldEntity { Name = Validation.Clean(input.Name, 100), Type = input.Type, Mask = input.Type == "text" ? input.Mask ?? "" : "", Multiple = input.Multiple };
        try { if (field.Type == "list") field.Options = [.. CustomFieldRules.ParseOptions(input.Options).Select(o => o.Name!)]; }
        catch (ArgumentException e) { return Fail(e.Message); }
        var result = await runner.TestAsync(agent.Id, text, ct);
        // Der Text des Skripts gehört nicht ins Protokoll, er kann Zugangsdaten enthalten.
        await audit.WriteAsync("customfield.script.test", agent, $"Eigenes Feld „{field.Name}“", ct, result.Error);
        string? value = null, problem = result.Error;
        if (problem is null)
            try { value = CustomFieldRules.Normalize(field, result.Output); }
            catch (ArgumentException e) { problem = e.Message; }
        return new JsonResult(new { ok = problem is null, output = result.Output, milliseconds = result.Milliseconds, problem, value = value is null ? null : CustomFieldRules.Display(field, value) });
    }
}
