using System.Text.Json.Nodes;

namespace Bastion.Server.Firewalls;

/// <summary>Was jemand an einem Bereich ändern will.</summary>
/// <param name="Verb">add, set, remove, enable, disable oder move.</param>
/// <param name="Values">Nur die geänderten Werte.</param>
/// <param name="Seen">Was dort stand, als der Benutzer das Formular öffnete.</param>
/// <param name="Before">Vor diesen Eintrag, null = ans Ende.</param>
public sealed record OpnEdit(string Area, string Verb, IReadOnlyList<string>? Ids = null, IReadOnlyDictionary<string, string>? Values = null, IReadOnlyDictionary<string, string>? Seen = null, string? Before = null);

/// <summary>Ein Eintrag einer Vorlage. Gibt es ihn schon, wird er geändert, sonst angelegt.</summary>
public sealed record OpnItem(string Area, IReadOnlyDictionary<string, string> Values);

/// <summary>Auftrag an den Agent: Schritte zum Speichern, danach Aufrufe, die es in Kraft setzen.</summary>
/// <param name="What">In Worten für Protokoll und Verlauf. Ohne Kennwörter.</param>
/// <param name="Area">Bereich, den es betrifft, bei einer Vorlage alle mit Leerzeichen getrennt. Danach liest Bastion sie sofort neu.</param>
/// <param name="Config">Ganze config.xml, gepackt, statt einzelner Schritte.</param>
public sealed record OpnOrder(string What, JsonArray Steps, JsonArray Apply, string? Area = null, string? Config = null);

/// <summary>Übersetzt Änderungen in Schritte für den Agent (ab 0.85.0). Geprüft werden die Werte von der OPNsense selbst, hier nur, ob sie zum Bereich gehören.</summary>
public static class OpnPlans
{
    public const int MaxIds = 200, MaxValue = 200_000, MaxItems = 200;
    public const string LegacyFilter = "filter", LegacyNat = "nat", LegacyOutbound = "outbound";
    private const string Unknown = "Diesen Bereich kennt Bastion nicht.", Gone = "Den Eintrag gibt es an der Firewall nicht mehr. Bitte neu laden.";

    private static readonly System.Text.RegularExpressions.Regex Secret = new("(privkey|psk|passw|secret|^key$|private.?key)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    public static bool IsSecret(string field) => Secret.IsMatch(field);

    public static (OpnOrder? Order, string? Error) For(OpnEdit edit, OpnState state)
    {
        var ids = (edit.Ids ?? []).Distinct().ToList();
        if (ids.Count > MaxIds) return (null, $"Höchstens {MaxIds} Einträge auf einmal.");
        if (edit.Area == OpnCatalog.Legacy) return Legacy(edit, ids, state);
        if (OpnCatalog.Find(edit.Area) is not { } area) return (null, Unknown);
        if (state.Part(area.Source) is not { Fields: { } fields }) return (null, "Diesen Bereich gibt es an dieser Firewall nicht.");
        var rows = state.Rows(area);
        var mine = ids.Select(i => rows.FirstOrDefault(r => r.GetValueOrDefault(".id") == i)).ToList();
        if (edit.Verb != "add" && (mine.Count == 0 || mine.Contains(null))) return (null, Gone);
        var values = edit.Values ?? new Dictionary<string, string>();
        if (Check(area, fields, values) is { } bad) return (null, bad);
        var many = ids.Count == 1 ? $"„{Name(area, mine[0]!)}“" : $"{ids.Count} Einträge";
        var steps = new JsonArray();
        string what;
        switch (edit.Verb)
        {
            case "add" when !area.Look:
                var all = values.Where(v => v.Value != (fields.GetValueOrDefault(v.Key)?.Default ?? "")).ToDictionary(v => v.Key, v => v.Value);
                if (edit.Before is { } next && area.Order is { } by)
                {
                    if (rows.FirstOrDefault(r => r.GetValueOrDefault(".id") == next) is null) return (null, Gone);
                    var (place, shifts) = Reorder(rows, null, next, by);
                    foreach (var (id, number) in shifts) steps.Add(Save(area, id, new Dictionary<string, string> { [by] = number.ToString() }));
                    all[by] = place.ToString();
                }
                steps.Add(Save(area, null, all));
                what = $"{area.Label}: „{Name(area, all)}“ angelegt";
                break;
            case "set" when !area.Look:
                if (ids.Count != 1) return (null, "Bitte nur einen Eintrag ändern.");
                var row = mine[0]!;
                var changed = values.Where(v => IsSecret(v.Key) ? v.Value.Length > 0 : v.Value != row.GetValueOrDefault(v.Key, "")).ToDictionary(v => v.Key, v => v.Value);
                if (changed.Count == 0) return (null, "Es ist nichts geändert.");
                steps.Add(Save(area, ids[0], changed, edit.Seen?.Where(s => changed.ContainsKey(s.Key) && !IsSecret(s.Key)).ToDictionary(s => s.Key, s => s.Value)));
                what = $"{area.Label}: {many} geändert, " + string.Join(", ", changed.Select(c => Change(area, fields, c.Key, row.GetValueOrDefault(c.Key), c.Value)));
                break;
            case "enable" or "disable" when area.Toggle:
                var on = edit.Verb == "enable";
                ids = [.. ids.Where((_, i) => IsOn(mine[i]!) != on)];
                if (ids.Count == 0) return (null, on ? "Ist schon eingeschaltet." : "Ist schon ausgeschaltet.");
                if (ids.Count > 1) many = $"{ids.Count} Einträge";
                foreach (var id in ids) steps.Add(Save(area, id, new Dictionary<string, string> { ["enabled"] = on ? "1" : "0" }));
                what = $"{area.Label}: {many} {(on ? "eingeschaltet" : "ausgeschaltet")}";
                break;
            case "remove" when !area.Look:
                foreach (var id in ids) steps.Add(Call(new(area.Controller, area.Verbs.Del), id));
                what = $"{area.Label}: {many} gelöscht";
                break;
            case "move" when area.Order is { } order:
                if (ids.Count != 1) return (null, "Bitte nur einen Eintrag verschieben.");
                if (edit.Before is { } target && !rows.Any(r => r.GetValueOrDefault(".id") == target)) return (null, Gone);
                if (edit.Before is { } to && rows.First(r => r.GetValueOrDefault(".id") == to).GetValueOrDefault("prio_group") != mine[0]!.GetValueOrDefault("prio_group"))
                    return (null, "Das geht nur innerhalb derselben Gruppe. Regeln für mehrere Schnittstellen gelten immer vor denen einer einzelnen.");
                var (seat, others) = Reorder(rows, ids[0], edit.Before, order);
                foreach (var (id, number) in others.Append((ids[0], seat))) steps.Add(Save(area, id, new Dictionary<string, string> { [order] = number.ToString() }));
                if (steps.Count > MaxIds) return (null, "Dafür müssten zu viele Einträge eine neue Nummer bekommen.");
                what = $"{area.Label}: {many} verschoben";
                break;
            default: return (null, "Das kann Bastion an diesem Bereich nicht ändern.");
        }
        return (new(what, steps, Applies(area.Apply), area.Key), null);
    }

    public static (OpnOrder? Order, string? Error) ForForm(string key, IReadOnlyDictionary<string, string> values, OpnState state)
    {
        if (OpnCatalog.FindForm(key) is not { } form) return (null, Unknown);
        if (state.Part(key) is not { Fields: { } fields, Rows: [var now, ..] }) return (null, "Diesen Bereich gibt es an dieser Firewall nicht.");
        if (Check(null, fields, values) is { } bad) return (null, bad);
        var changed = values.Where(v => v.Value != now.GetValueOrDefault(v.Key, "")).ToDictionary(v => v.Key, v => v.Value);
        if (changed.Count == 0) return (null, "Es ist nichts geändert.");
        var step = new JsonObject { ["do"] = "settings", ["controller"] = OpnCatalog.ControllerClass(form.Controller), ["form"] = form.Form, ["values"] = Values(changed.ToDictionary(c => form.Prefix + c.Key, c => c.Value)) };
        return (new($"{form.Label} geändert, " + string.Join(", ", changed.Select(c => $"{OpnCatalog.Label(key, c.Key)}: {Show(Text(fields, c.Key, now.GetValueOrDefault(c.Key)))} → {Show(Text(fields, c.Key, c.Value))}")), new JsonArray(step), Applies(form.Apply), key), null);
    }

    /// <summary>Alle Einträge einer Vorlage auf einmal: Lehnt die Firewall einen ab, gilt keiner.</summary>
    public static (OpnOrder? Order, string? Error) ForItems(string name, IReadOnlyList<OpnItem> items, OpnState state)
    {
        if (items.Count is 0 or > MaxItems) return (null, items.Count == 0 ? "Die Vorlage enthält keine Einträge." : $"Höchstens {MaxItems} Einträge je Vorlage.");
        var steps = new JsonArray();
        var apply = new List<OpnCall>();
        foreach (var item in items)
        {
            if (OpnCatalog.Find(item.Area) is not { Look: false } area) return (null, Unknown);
            if (state.Part(area.Source) is not { Fields: { } fields }) return (null, $"„{area.Label}“ gibt es an dieser Firewall nicht" + (area.Since.Length > 0 ? $", dafür braucht sie mindestens Version {area.Since}." : "."));
            // Was eine ältere Version nicht kennt, lässt der Agent weg und meldet es.
            var values = item.Values.Where(v => fields.ContainsKey(v.Key) || area.Virtual?.Contains(v.Key) == true || v.Key is "enabled" or "disabled").ToDictionary(v => v.Key, v => v.Value);
            if (Check(area, fields, values) is { } bad) return (null, bad);
            // Woran ein Eintrag erkannt wird, darf zum Teil leer sein, etwa die Domäne bei DNS über TLS. Sonst legte jedes Anwenden ihn noch einmal an.
            string[] by = [.. area.Match?.Split(' ').Where(f => fields.ContainsKey(f) || values.ContainsKey(f)) ?? []];
            var known = by.Any(f => values.GetValueOrDefault(f) is { Length: > 0 });
            if (known) foreach (var f in by) values.TryAdd(f, fields.GetValueOrDefault(f)?.Default ?? "");
            var step = Save(area, null, values);
            if (known) step["match"] = new JsonArray([.. by.Select(f => (JsonNode)f)]);
            steps.Add(step);
            foreach (var call in area.Apply) if (!apply.Contains(call)) apply.Add(call);
        }
        return (new($"Vorlage „{name}“ angewendet", steps, Applies(apply), string.Join(' ', items.Select(i => i.Area).Distinct())), null);
    }

    /// <summary>Macht aus einem Eintrag einen für eine Vorlage. Kennwörter werden zu Platzhaltern, Verweise auf andere Einträge fallen weg: Ihre Kennungen gelten nur auf dieser Firewall.</summary>
    public static OpnItem ToItem(OpnArea area, IReadOnlyDictionary<string, string> row, IReadOnlyDictionary<string, OpnField> fields)
    {
        var values = new Dictionary<string, string>();
        foreach (var (key, field) in fields)
        {
            if (OpnCatalog.IsInner(key) || row.GetValueOrDefault(key) is not { } value) continue;
            if (IsSecret(key)) { if (value.Length > 0) values[key] = $"{{{{{Holder(area, key, row)}}}}}"; }
            else if (value.Length > 0 && value.Split(',').All(v => Guid.TryParse(v, out _))) continue;
            else if (value != (field.Default ?? "") || area.Match?.Split(' ').Contains(key) == true) values[key] = value;
        }
        return new(area.Key, values);
    }

    /// <summary>Name eines Platzhalters. Der Eintrag steht dabei, sonst bekämen zwei Gegenstellen denselben Schlüssel.</summary>
    private static string Holder(OpnArea area, string key, IReadOnlyDictionary<string, string> row)
    {
        var text = $"{OpnCatalog.Label(area.Key, key)} {Name(area, row)}";
        text = string.Concat(text.Where(c => char.IsLetterOrDigit(c) || "_ .()-".Contains(c)));
        return (text.Length > 60 ? text[..60] : text).Trim();
    }

    private static (OpnOrder?, string?) Legacy(OpnEdit edit, List<string> ids, OpnState state)
    {
        var rows = LegacyRows(state).Where(r => ids.Contains(r.GetValueOrDefault(".id", ""))).ToList();
        if (ids.Count == 0 || rows.Count != ids.Count) return (null, Gone);
        if (edit.Verb is not ("enable" or "disable" or "remove")) return (null, "Alte Regeln lassen sich hier nur schalten und löschen.");
        var name = rows.Count == 1 ? $"„{rows[0].GetValueOrDefault("descr") switch { { Length: > 0 } d => d, _ => $"{rows[0].GetValueOrDefault("interface")} {rows[0].GetValueOrDefault("source")} → {rows[0].GetValueOrDefault("destination")}" }}“" : $"{rows.Count} Einträge";
        var steps = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["do"] = "legacy", ["list"] = r["list"], ["id"] = r[".id"], ["verb"] = edit.Verb })]);
        return (new($"Alte Regeln: {name} {edit.Verb switch { "enable" => "eingeschaltet", "disable" => "ausgeschaltet", _ => "gelöscht" }}", steps, Applies([new(@"Firewall\Filter", "apply")]), OpnCatalog.Legacy), null);
    }

    public static IEnumerable<Dictionary<string, string>> LegacyRows(OpnState state) => new[] { LegacyFilter, LegacyNat, LegacyOutbound }.SelectMany(l => state.Part("legacy-" + l)?.Rows ?? []);

    // ---- Bausteine ----
    private static string? Check(OpnArea? area, IReadOnlyDictionary<string, OpnField> fields, IReadOnlyDictionary<string, string> values)
    {
        foreach (var (key, value) in values)
        {
            if (!fields.ContainsKey(key) && area?.Virtual?.Contains(key) != true && !(key is "enabled" or "disabled" && (fields.ContainsKey("enabled") || fields.ContainsKey("disabled")))) return "Diesen Wert kann Bastion hier nicht ändern.";
            if (value.Length > MaxValue || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return $"„{OpnCatalog.Label(area?.Key ?? "", key)}“ enthält Zeichen, die die Firewall nicht annimmt.";
        }
        return null;
    }

    private static JsonObject Save(OpnArea area, string? id, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string>? seen = null)
    {
        var step = new JsonObject
        {
            ["do"] = "save", ["controller"] = OpnCatalog.ControllerClass(area.Controller), ["model"] = new JsonArray([.. area.Model.Select(m => (JsonNode)OpnCatalog.Class(m))]), ["path"] = area.Path, ["form"] = area.Form,
            ["set"] = area.Verbs.Set, ["add"] = area.Verbs.Add, ["values"] = Values(values),
        };
        if (id is not null) step["id"] = id;
        if (seen is { Count: > 0 }) step["seen"] = Values(seen);
        if (area.Keep is { } keep) step["keep"] = new JsonArray([.. keep.Select(k => (JsonNode)k)]);
        if (area.Virtual is { } extra) step["extra"] = new JsonArray([.. extra.Select(k => (JsonNode)k)]);
        if (area.Virtual?.Contains("network") == true) { step["network"] = true; step["keep"] = new JsonArray("interface"); }
        return step;
    }

    private static JsonObject Call(OpnCall call, params string[] args) => new() { ["do"] = "call", ["controller"] = OpnCatalog.ControllerClass(call.Controller), ["action"] = call.Action, ["args"] = new JsonArray([.. args.Select(a => (JsonNode)a)]), ["method"] = "POST" };
    private static JsonArray Applies(IEnumerable<OpnCall> calls) => new([.. calls.Select(c => (JsonNode)Call(c))]);
    private static JsonObject Values(IReadOnlyDictionary<string, string> values) => new(values.Select(v => KeyValuePair.Create(v.Key, (JsonNode?)v.Value.Replace("\r", ""))));

    /// <summary>Neue Nummer für einen Eintrag vor <paramref name="before"/>. Passt keine mehr dazwischen, rücken die folgenden auf.</summary>
    internal static (long Place, List<(string Id, long Number)> Shifts) Reorder(IReadOnlyList<Dictionary<string, string>> rows, string? id, string? before, string field)
    {
        const int Step = 100;
        var anchor = rows.FirstOrDefault(r => r.GetValueOrDefault(".id") == (before ?? id));
        var group = rows.Where(r => r.GetValueOrDefault("prio_group") == anchor?.GetValueOrDefault("prio_group") && r.GetValueOrDefault(".id") != id).Select(r => (Id: r[".id"], Number: OpnState.Number(r.GetValueOrDefault(field)))).ToList();
        var at = before is null ? group.Count : group.FindIndex(r => r.Id == before);
        var previous = at > 0 ? group[at - 1].Number : 0;
        if (at == group.Count) return (previous + Step, []);
        if (group[at].Number - previous >= 2) return (previous + (group[at].Number - previous) / 2, []);
        var (place, shifts, last) = (previous + 1, new List<(string, long)>(), previous + 1);
        foreach (var r in group.Skip(at))
        {
            if (r.Number > last) break;
            last += 10;
            shifts.Add((r.Id, last));
        }
        return (place, shifts);
    }

    public static bool IsOn(IReadOnlyDictionary<string, string> row) => row.TryGetValue("enabled", out var on) ? on == "1" : row.GetValueOrDefault("disabled") != "1";

    /// <summary>Woran man einen Eintrag erkennt.</summary>
    public static string Name(OpnArea area, IReadOnlyDictionary<string, string> row)
    {
        var text = new[] { "description", "descr", "name", "ifname", "tag" }.Select(k => row.GetValueOrDefault(k)).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
            ?? string.Join(' ', area.Columns.Where(c => !IsSecret(c)).Select(c => row.GetValueOrDefault("%" + c) ?? row.GetValueOrDefault(c)).Where(t => !string.IsNullOrEmpty(t)).Take(4));
        text = text.ReplaceLineEndings(" ");
        return text.Length > 80 ? text[..80] + "…" : text.Length == 0 ? row.GetValueOrDefault(".id") ?? "?" : text;
    }

    private static string Change(OpnArea area, IReadOnlyDictionary<string, OpnField> fields, string key, string? old, string now)
        => IsSecret(key) ? OpnCatalog.Label(area.Key, key) : $"{OpnCatalog.Label(area.Key, key)}: {Show(Text(fields, key, old))} → {Show(Text(fields, key, now))}";

    /// <summary>Der Wert so, wie ihn die Auswahl nennt. Verweise auf andere Einträge sind sonst nur Kennungen.</summary>
    private static string? Text(IReadOnlyDictionary<string, OpnField> fields, string key, string? value)
        => value is not { Length: > 0 } || fields.GetValueOrDefault(key) is not { } field ? value
            : field.Type == "Boolean" ? value == "1" ? "Ja" : "Nein"
            : field.Options is not { } options ? value : string.Join(", ", (field.Many ? value.Split(',') : [value]).Select(v => options.FirstOrDefault(o => o.Length > 1 && o[0] == v)?[1] is { Length: > 0 } text ? text : v));

    private static string Show(string? value) => string.IsNullOrEmpty(value) ? "leer" : value.ReplaceLineEndings(", ") is var t && t.Length > 60 ? $"„{t[..60]}…“" : $"„{t}“";
}
