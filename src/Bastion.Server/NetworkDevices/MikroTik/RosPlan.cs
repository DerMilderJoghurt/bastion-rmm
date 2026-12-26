using System.Text.RegularExpressions;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Was jemand an einem Bereich ändern will.</summary>
/// <param name="Verb">add, set, remove, enable, disable oder move.</param>
/// <param name="Ids">Einträge am Router, z. B. *1A. Beim Anlegen leer.</param>
/// <param name="Values">Nur die geänderten Werte, leer = zurücksetzen.</param>
/// <param name="Seen">Was dort vorher stand, als der Benutzer das Formular öffnete.</param>
/// <param name="Before">Vor diesen Eintrag, null = ans Ende.</param>
public sealed record RosEdit(string Area, string Verb, IReadOnlyList<string>? Ids = null, IReadOnlyDictionary<string, string>? Values = null, IReadOnlyDictionary<string, string>? Seen = null, string? Before = null);

/// <param name="What">In Worten für Protokoll und Sicherung. Ohne Kennwörter.</param>
/// <param name="Prepare">Läuft, bevor die Frist beginnt. Darf <c>$n</c> setzen, die Nummer eines neuen Eintrags.</param>
/// <param name="Undo">Nimmt es zurück. null = nur mit der vollständigen Sicherung.</param>
/// <param name="Finish">Läuft erst, wenn der Router danach noch erreichbar ist.</param>
/// <param name="Safe">Damit sperrt sich niemand aus.</param>
public sealed record RosPlan(string What, string Do, string? Undo = null, string? Finish = null, string? Prepare = null, bool Safe = false, bool MayDrop = false, int Seconds = 40, bool Lines = false);

/// <summary>
/// Übersetzt Änderungen in Befehle für RouterOS (ab 0.83.0). Jede Änderung bekommt eine Rücknahme dazu, die der Router selbst als Zeitplan bereithält:
/// Kann Bastion sich danach nicht mehr anmelden, nimmt er sie nach <see cref="Minutes"/> Minuten zurück. Den „Safe Mode“ von RouterOS gibt es nur in der Konsole und in WinBox.
/// </summary>
public static partial class RosPlans
{
    public const string Guard = "bastion-undo", Backup = "bastion-undo.backup";
    public const int Minutes = 5, MaxIds = 500, MaxValue = 60_000;
    private const string Mine = "[find name=\"" + Guard + "\"]";

    [GeneratedRegex(@"^\*[0-9A-Fa-f]{1,12}$")] private static partial Regex IdPattern();

    /// <summary>Abgefragt heißt es true und false, eingestellt yes und no.</summary>
    private static string Plain(string? value) => value switch { null => "", "true" => "yes", "false" => "no", _ => value };

    /// <summary>Prüft die Eingaben gegen die Einträge, wie sie gerade am Router stehen.</summary>
    public static (RosPlan? Plan, string? Error) For(RosArea area, RosEdit edit, IReadOnlyList<Dictionary<string, string>> rows)
    {
        var ids = (edit.Ids ?? []).Distinct().ToList();
        if (ids.Count > MaxIds || ids.Any(i => !IdPattern().IsMatch(i)) || edit.Before is { } before && !IdPattern().IsMatch(before)) return (null, "Die Angaben sind unvollständig.");
        var mine = ids.Select(i => rows.FirstOrDefault(r => Same(r.Get(".id"), i))).ToList();
        if (edit.Verb != "add" && (mine.Count == 0 || mine.Contains(null))) return (null, "Den Eintrag gibt es am Router nicht mehr. Bitte neu laden.");
        if (mine.Any(r => area.Fixed(r!))) return (null, "Diesen Eintrag hat der Router selbst angelegt, er lässt sich nicht ändern.");
        var values = edit.Values ?? new Dictionary<string, string>();
        var fields = area.Fields.Where(f => f.Edit).ToDictionary(f => f.Key);
        foreach (var (key, value) in values)
        {
            if (!fields.TryGetValue(key, out var field) || field.OnlyNew && edit.Verb != "add") return (null, "Diesen Wert kann Bastion hier nicht ändern.");
            if (value.Length > MaxValue || field.Kind != "long" && value.Any(char.IsControl)) return (null, $"„{field.Label}“ enthält Zeichen, die der Router nicht annimmt.");
            if (value.Length == 0 && (field.Required || edit.Verb == "set" && !CanEmpty(area.Path, key))) return (null, $"„{field.Label}“ fehlt.");
        }
        var many = ids.Count == 1 ? $"„{Name(area, mine[0]!)}“" : $"{ids.Count} Einträge";
        var path = area.Path;
        string Each(Func<string, string> of) => string.Join("; ", ids.Select(of));
        string Off(bool disabled) => $"/{path} set {string.Join(',', ids)} disabled={(disabled ? "yes" : "no")}";
        switch (edit.Verb)
        {
            case "add" when area.Add:
                if (area.Fields.FirstOrDefault(f => f.Required && values.GetValueOrDefault(f.Key) is not { Length: > 0 }) is { } missing) return (null, $"„{missing.Label}“ fehlt.");
                var given = values.Where(v => v.Value.Length > 0).ToList();
                var name = Name(area, given.Where(v => fields[v.Key].Kind != "secret").ToDictionary(v => v.Key, v => v.Value));
                if (edit.Before is { } next) given.Add(new("place-before", next));
                var add = (List<KeyValuePair<string, string>> all) => $":local n [{RosCommand.Line(path, "add", all)}]";
                // Erst ausgeschaltet anlegen, dann die Frist stellen, dann einschalten: So wirkt nie etwas ohne Rücknahme.
                return (area.Toggle && !area.Harmless ? new($"{area.Label}: „{name}“ angelegt", $"/{path} set $n disabled=no", $"/{path} remove $n", null, add([.. given, new("disabled", "yes")]))
                    : new($"{area.Label}: „{name}“ angelegt", ":put $n", $"/{path} remove $n", null, add(given), area.Harmless), null);
            case "set" when area.Change:
                if (ids.Count != 1 || values.Count == 0) return (null, "Es ist nichts geändert.");
                var row = mine[0]!;
                if (edit.Seen is { } seen && values.Keys.FirstOrDefault(k => fields[k].Kind != "secret" && seen.TryGetValue(k, out var was) && Plain(was) != Plain(row.Get(k))) is { } other)
                    return (null, $"„{fields[other].Label}“ wurde inzwischen am Router geändert und steht jetzt auf „{row.Get(other)}“. Bitte neu laden.");
                var changed = values.Where(v => fields[v.Key].Kind == "secret" ? v.Value.Length > 0 : Plain(v.Value) != Plain(row.Get(v.Key))).ToDictionary(v => v.Key, v => v.Value);
                if (changed.Count == 0) return (null, "Es ist nichts geändert.");
                var what = $"{area.Label}: {many} geändert, " + string.Join(", ", changed.Select(c => fields[c.Key].Kind is "secret" or "long" ? fields[c.Key].Label : $"{fields[c.Key].Label}: {Show(Plain(row.Get(c.Key)))} → {Show(c.Value)}"));
                // Alte Kennwörter kennt Bastion nicht, die bringt nur die vollständige Sicherung zurück.
                var hidden = changed.Keys.Any(k => fields[k].Kind == "secret");
                return (new(what, Set(path, ids[0], changed), hidden ? null : Set(path, ids[0], changed.Keys.ToDictionary(k => k, k => Plain(row.Get(k)))), Safe: area.Harmless), null);
            case "enable" or "disable" when area.Toggle:
                var on = edit.Verb == "enable";
                // Was schon so steht, bleibt draußen. Sonst stellte die Rücknahme auch das um.
                ids = [.. ids.Where((_, i) => mine[i]!.On("disabled") == on)];
                if (ids.Count == 0) return (null, on ? "Ist schon eingeschaltet." : "Ist schon ausgeschaltet.");
                if (ids.Count > 1) many = $"{ids.Count} Einträge";
                return (new($"{area.Label}: {many} {(on ? "eingeschaltet" : "ausgeschaltet")}", Off(!on), Off(on), Safe: area.Harmless), null);
            case "remove" when area.Remove:
                var remove = $"/{path} remove {string.Join(',', ids)}";
                if (area.Harmless) return (new($"{area.Label}: {many} gelöscht", remove, Safe: true), null);
                // Ausgeschaltet wirkt ein Eintrag wie gelöscht, behält aber seinen Platz. Endgültig weg ist er erst nach der Bestätigung.
                if (area.Toggle) return (new($"{area.Label}: {many} gelöscht", Off(true), Each(i => $"/{path} set {i} disabled={(rows.First(r => Same(r.Get(".id"), i)).On("disabled") ? "yes" : "no")}"), remove), null);
                return (new($"{area.Label}: {many} gelöscht", remove, string.Join("; ", mine.Select(r => RosCommand.Line(path, "add", r!.Where(v => v.Value.Length > 0 && fields.ContainsKey(v.Key)).Select(v => KeyValuePair.Create(v.Key, Plain(v.Value))))))), null);
            case "move" when area.Move:
                if (ids.Count != 1) return (null, "Bitte nur einen Eintrag verschieben.");
                var order = rows.Select(r => r.Get(".id")!).ToList();
                var at = order.FindIndex(i => Same(i, ids[0]));
                string Move(string? to) => $"/{path} move {ids[0]}" + (to is null ? "" : $" destination={to}");
                if (Same(edit.Before, ids[0]) || Same(edit.Before, order.ElementAtOrDefault(at + 1)) || edit.Before is null && at == order.Count - 1) return (null, "Der Eintrag steht schon dort.");
                return (new($"{area.Label}: {many} verschoben", Move(edit.Before), Move(order.ElementAtOrDefault(at + 1)), Safe: area.Harmless), null);
            default: return (null, "Das kann Bastion an diesem Bereich nicht ändern.");
        }
    }

    /// <summary>Einstellungen ohne Einträge, etwa DNS oder Name.</summary>
    public static (RosPlan? Plan, string? Error) For(RosForm form, IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, string> now)
    {
        var fields = form.Fields.Where(f => f.Edit).ToDictionary(f => f.Key);
        if (values.FirstOrDefault(v => !fields.ContainsKey(v.Key) || v.Value.Length > MaxValue || v.Value.Any(char.IsControl)) is { Key: { } } wrong) return (null, $"„{fields.GetValueOrDefault(wrong.Key)?.Label ?? wrong.Key}“ enthält Zeichen, die der Router nicht annimmt.");
        var changed = values.Where(v => Plain(v.Value) != Plain(now.Get(v.Key))).ToDictionary(v => v.Key, v => v.Value);
        if (changed.Count == 0) return (null, "Es ist nichts geändert.");
        if (changed.FirstOrDefault(c => c.Value.Length == 0 && (fields[c.Key].Required || !CanEmpty(form.Path, c.Key))) is { Key: { } } empty) return (null, $"„{fields[empty.Key].Label}“ fehlt.");
        return (new($"{form.Label} geändert, " + string.Join(", ", changed.Select(c => $"{fields[c.Key].Label}: {Show(Plain(now.Get(c.Key)))} → {Show(c.Value)}")), Set(form.Path, null, changed), Set(form.Path, null, changed.Keys.ToDictionary(k => k, k => Plain(now.Get(k)))), Safe: form.Harmless), null);
    }

    // Womit sich ein Wert zurücksetzen lässt, unterscheidet RouterOS je Feld: !name, name="" oder ein eigenes Wort. Ausprobiert an 6.49 und 7.25.
    private static readonly HashSet<string> Bang =
        ["protocol", "src-address", "dst-address", "src-port", "dst-port", "in-interface", "out-interface", "in-interface-list", "out-interface-list", "src-address-list", "dst-address-list", "connection-state", "connection-mark", "packet-mark", "to-addresses", "to-ports",
            "distance", "check-gateway", "time", "local-address", "remote-address"];
    private static readonly Dictionary<string, string> Words = new()
    {
        ["next-pool"] = "none", ["parent"] = "none", ["max-limit"] = "0/0", ["limit-at"] = "0/0", ["priority"] = "8/8", ["ip dhcp-server address-pool"] = "static-only", ["ip hotspot address-pool"] = "none", ["ip dhcp-server lease server"] = "all", ["ip hotspot user server"] = "all",
        ["limit-uptime"] = "0", ["limit-bytes-total"] = "0", ["certificate"] = "none", ["persistent-keepalive"] = "0", ["endpoint-port"] = "0", ["interval"] = "0", ["address-list-timeout"] = "none-dynamic", ["jump-target"] = "", ["from-pool"] = "",
    };
    /// <summary>Felder, die immer einen Wert haben.</summary>
    private static readonly HashSet<string> Always =
        ["mtu", "l2mtu", "protocol-mode", "vlan-filtering", "pvid", "igmp-snooping", "frame-types", "hw", "block-access", "lease-time", "authoritative", "add-default-route", "use-peer-dns", "default-route-distance", "type", "ttl", "log", "service", "listen-port", "port", "tls-version",
            "action", "auto-negotiation", "poe-out", "poe-priority", "mode", "advertise", "enabled", "allow-remote-requests", "cache-size", "time-zone-name", "time-zone-autodetect", "ddns-enabled", "channel", "lacp-rate", "transmit-hash-policy", "passthrough"];

    private static bool CanEmpty(string path, string key) => !Always.Contains(key) || Words.ContainsKey($"{path} {key}");

    /// <summary>Setzt alles in einem Befehl, sonst prüft der Router Zwischenstände, die er nicht annimmt (Zielport ohne Protokoll).</summary>
    internal static string Set(string path, string? id, IReadOnlyDictionary<string, string> values) => $"/{path} set{(id is null ? "" : " " + id)}"
        + string.Concat(values.Select(v => v.Value.Length == 0 && Bang.Contains(v.Key) && path != "ip service" ? " !" + v.Key : $" {v.Key}={Ros.Quote(v.Value.Length > 0 ? v.Value : Words.GetValueOrDefault($"{path} {v.Key}") ?? Words.GetValueOrDefault(v.Key) ?? "")}"));

    /// <summary>Mehrere Zeilen, wie man sie in der Konsole eintippt oder aus einem Export kopiert. Über SSH liefe sonst jede Zeile für sich.</summary>
    public static string Script(string lines) => $":local f [:parse {Ros.Quote(lines.Replace("\r", "").Trim())}]; $f";

    /// <summary>Der ganze Auftrag: Frist stellen und ändern. Gibt „id=“ und die Nummer eines neuen Eintrags aus.</summary>
    public static RosCommand Apply(RosPlan plan)
    {
        var start = (plan.Prepare is null ? "" : plan.Prepare + "; :put (\"id=\" . $n); ");
        if (plan.Safe) return new(start + plan.Do, plan.Seconds, plan.MayDrop, plan.Lines);
        // $n steht nur in diesem Lauf fest, im Zeitplan muss die Nummer selbst stehen.
        var undo = plan.Undo is { } u ? Ros.Quote(Later(u)).Replace("\\$n", "\" . $n . \"") : Ros.Quote(Later(null));
        var save = plan.Undo is null ? $"/system backup save name={Guard} dont-encrypt=yes; " : "";
        return new($"/system scheduler remove {Mine}; {start}{save}:local u ({undo}); /system scheduler add name={Guard} interval={Minutes}m on-event=$u comment=\"Bastion RMM\"; {plan.Do}", plan.Seconds, plan.MayDrop, plan.Lines);
    }

    private static string Later(string? undo) => undo is null
        ? $":log warning \"Bastion RMM: nicht mehr erreichbar, Sicherung wird geladen\"; /system backup load name={Guard} password=\"\""
        : $"/system scheduler remove {Mine}; :do {{{undo}}} on-error={{}}; :log warning \"Bastion RMM: nicht mehr erreichbar, Aenderung zurueckgenommen\"";

    /// <summary>Gleich zurücknehmen, weil die Änderung mittendrin scheiterte.</summary>
    /// <remarks>Startet den Zeitplan von Hand: Darin steht auch die Nummer eines neuen Eintrags.</remarks>
    public static RosCommand Cancel(RosPlan plan) => plan.Undo is null
        ? new($"/system scheduler remove {Mine}; {Clean}", 20)
        : new($":local u \"\"; :foreach i in={Mine.Replace("[find", "[/system scheduler find")} do={{:set u [/system scheduler get $i on-event]}}; :if ([:len $u] > 0) do={{:local f [:parse $u]; $f}}", 20);

    private const string Clean = ":do {/file remove [find name=\"" + Backup + "\"]} on-error={}";

    /// <summary>Bestätigt die Änderung über eine neue Anmeldung. Antwortet „kept“ oder „gone“, wenn der Router sie schon zurückgenommen hat.</summary>
    public static RosCommand Confirm(string? finish) => new($":if ([:len [/system scheduler find name=\"{Guard}\"]] = 0) do={{:put gone}} else={{/system scheduler remove {Mine}; {(finish is null ? "" : finish + "; ")}:put kept}}; {Clean}", 30);

    public static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Woran man einen Eintrag erkennt.</summary>
    public static string Name(RosArea area, IReadOnlyDictionary<string, string> row)
    {
        var text = row.Get("comment") ?? row.Get("name") ?? string.Join(' ', area.Fields.Where(f => f.Show && f.Kind is not ("bytes" or "secret")).Select(f => row.Get(f.Key)).OfType<string>().Take(4));
        return text.Length > 80 ? text[..80] + "…" : text.Length == 0 ? row.Get(".id") ?? "?" : text;
    }

    private static string Show(string? value) => string.IsNullOrEmpty(value) ? "leer" : value.Length > 60 ? $"„{value[..60]}…“" : $"„{value}“";
}
