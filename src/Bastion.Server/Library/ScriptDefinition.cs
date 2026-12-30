using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bastion.Server.CustomFields;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Library;

/// <summary>Was das Skript wissen muss.</summary>
/// <param name="Name">Technischer Name, im Skript die Variable.</param>
/// <param name="Type">Siehe <see cref="ScriptTypes"/>.</param>
/// <param name="Default">Vorgabe, bei Kennwörtern verschlüsselt.</param>
/// <param name="Field">Technischer Name eines eigenen Felds. Hat es einen Wert, gilt er vor der Vorgabe.</param>
public sealed record ScriptInput([property: AsIs] string Name, [property: AsIs] string Label, string Type, [property: AsIs] string Default = "", bool Required = false, [property: AsIs] string Field = "", [property: AsIs] string Hint = "")
{
    /// <summary>Nur bei „choice“.</summary>
    public IReadOnlyList<string> Options { get; init; } = [];
}

/// <summary>Wert aus der Ausgabe des Skripts.</summary>
/// <param name="Name">Name im JSON, mit Punkten auch darin: „speicher.frei“.</param>
/// <param name="Empty">„Wenn leer“.</param>
/// <param name="Field">Technischer Name des eigenen Felds am Gerät. Leer = nur im Ergebnis zeigen.</param>
public sealed record ScriptOutput([property: AsIs] string Name, [property: AsIs] string Label, string Type, [property: AsIs] string Empty = "", [property: AsIs] string Field = "");

/// <summary>Feld der Eingabemaske. Jedes gehört zu genau einer Eingabe.</summary>
/// <param name="Input">Technischer Name der Eingabe.</param>
/// <param name="Kind">auto, slider oder long (mehrzeilig). „auto“ richtet sich nach dem Typ der Eingabe.</param>
/// <param name="Half">Halbe Breite.</param>
public sealed record MaskField([property: AsIs] string Input, [property: AsIs] string Label = "", [property: AsIs] string Hint = "", string Kind = "auto", bool Half = false, double? Min = null, double? Max = null);

/// <summary>Baustein der Ergebnisanzeige.</summary>
/// <param name="Kind">Siehe <see cref="ScriptRules.ViewKinds"/>.</param>
/// <param name="From">Wert aus dem Ergebnis, auch mit Punkten. Leer bei Status, Satz, Überschrift und Trennlinie.</param>
public sealed record ViewPart(string Kind, [property: AsIs] string From = "", [property: AsIs] string Title = "", [property: AsIs] string Unit = "", [property: AsIs] string Text = "", double? Max = null, double? Warn = null, double? Bad = null)
{
    /// <summary>Spalten einer Tabelle oder Zeilen einer Werteliste: Name im Ergebnis und Überschrift. Leer = alle.</summary>
    public IReadOnlyList<ViewColumn> Columns { get; init; } = [];
}

public sealed record ViewColumn([property: AsIs] string Key, [property: AsIs] string Title = "", [property: AsIs] string Unit = "");

/// <summary>Selbstheilung: Meldet das Skript als Check einen Fehler, startet ein zweites.</summary>
/// <param name="Script">Skript aus der Bibliothek, null = <paramref name="Code"/>.</param>
/// <param name="On">bad oder warn (Warnung und Fehler).</param>
/// <param name="Max">Höchstens so oft in <paramref name="Hours"/> Stunden.</param>
/// <param name="Recheck">Minuten bis zur nächsten Prüfung.</param>
/// <param name="AlarmNow">Alarm sofort statt erst, wenn die Heilung nicht hilft.</param>
public sealed record ScriptHeal(bool Enabled = false, Guid? Script = null, string Shell = ScriptShells.PowerShell, [property: AsIs] string Code = "", string On = "bad", int Max = 2, int Hours = 24, int Recheck = 2, bool AlarmNow = false);

/// <summary>Was in einer Fassung steht.</summary>
public sealed record ScriptDefinition
{
    /// <summary>powershell, cmd oder bash.</summary>
    public string Shell { get; init; } = ScriptShells.PowerShell;
    public string Edition { get; init; } = ScriptSetupDto.Five;
    public int Bits { get; init; } = 64;
    public int Seconds { get; init; } = 300;
    /// <summary>Als angemeldeter Benutzer statt als SYSTEM.</summary>
    public bool User { get; init; }
    /// <summary>windows, linux, macos.</summary>
    public IReadOnlyList<string> Platforms { get; init; } = ["windows"];
    /// <summary>Rückgabewerte. Jeder andere zählt als Fehler.</summary>
    public int Ok { get; init; }
    public int Warning { get; init; } = 2;
    public int Bad { get; init; } = 1;
    [AsIs] public string Script { get; init; } = "";
    public IReadOnlyList<ScriptInput> Inputs { get; init; } = [];
    public IReadOnlyList<ScriptOutput> Outputs { get; init; } = [];
    public IReadOnlyList<MaskField> Mask { get; init; } = [];
    public IReadOnlyList<ViewPart> View { get; init; } = [];
    public ScriptHeal Heal { get; init; } = new();

    /// <summary>Fassung für Linux und macOS. Nur Bausteine haben sie, siehe <see cref="Blocks.BlockCatalog"/>.</summary>
    [JsonIgnore] public ScriptDefinition? Unix { get; init; }
    /// <summary>Eingaben, die nur der Server füllt.</summary>
    [JsonIgnore] public IReadOnlyList<ScriptInput> System { get; init; } = [];
    /// <summary>Die Fassung für dieses Betriebssystem.</summary>
    public ScriptDefinition For(string? platform) => platform != "windows" && Unix is { } unix ? unix : this;

    [JsonIgnore] public string Language => Shell switch { ScriptShells.Bash => "Bash", ScriptShells.Cmd => "CMD", _ => (Edition == ScriptSetupDto.Seven ? "PowerShell 7" : "PowerShell 5.1") + (Bits == 32 ? " (32 Bit)" : "") };
    [JsonIgnore] public bool HasSecrets => Inputs.Any(i => i.Type == ScriptTypes.Password);

    public static ScriptDefinition Parse(string? json)
    {
        try { return JsonSerializer.Deserialize<ScriptDefinition>(json ?? "{}", JsonSerializerOptions.Web) ?? new(); }
        catch (JsonException) { return new(); }
    }
    /// <summary>Für Oberfläche und API: Vorgaben von Kennwörtern als ***.</summary>
    public ScriptDefinition Shown() => HasSecrets ? this with { Inputs = [.. Inputs.Select(i => i.Type == ScriptTypes.Password && i.Default.Length > 0 ? i with { Default = ScriptMask.Stars } : i)] } : this;
    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}

/// <summary>Typen von Ein- und Rückgaben.</summary>
public static class ScriptTypes
{
    public const string Text = "text", Number = "number", Date = "date", Bool = "bool", Choice = "choice", Password = "password";
    public static readonly IReadOnlyDictionary<string, string> Inputs = new Dictionary<string, string> { [Text] = "Text", [Number] = "Zahl", [Date] = "Datum", [Bool] = "Ja/Nein", [Choice] = "Auswahl", [Password] = "Kennwort" };
    public static readonly IReadOnlyDictionary<string, string> Outputs = new Dictionary<string, string> { [Text] = "Text", [Number] = "Zahl", [Date] = "Datum", [Bool] = "Ja/Nein" };

    /// <summary>Vereinheitlicht einen Wert: Zahlen mit Punkt, Datum als 2026-12-31, Ja/Nein als true und false.</summary>
    /// <returns>Den Wert oder das Problem in Worten.</returns>
    public static (string Value, string? Problem) Clean(string type, string label, string? raw, IReadOnlyList<string>? options = null)
    {
        var text = CleanText.Of(raw ?? "")!;
        if (type == Password) return text.Length > ScriptRules.MaxValue ? ("", $"„{label}“ darf höchstens {ScriptRules.MaxValue} Zeichen haben.") : (text, null);
        text = text.ReplaceLineEndings("\n").Trim();
        if (text.Length == 0) return ("", null);
        if (text.Length > ScriptRules.MaxValue) return ("", $"„{label}“ darf höchstens {ScriptRules.MaxValue} Zeichen haben.");
        switch (type)
        {
            case Number: return CustomFieldRules.TryNumber(text, out var n) ? (n.ToString(CultureInfo.InvariantCulture), null) : ("", $"„{label}“ erwartet eine Zahl.");
            case Date:
                if (CustomFieldRules.TryDate(text, out var d)) return (d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null);
                return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? (at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null) : ("", $"„{label}“ erwartet ein Datum.");
            case Bool: return text.ToLowerInvariant() switch { "true" or "ja" or "1" or "yes" or "on" or "$true" => ("true", null), "false" or "nein" or "0" or "no" or "off" or "$false" => ("false", null), _ => ("", $"„{label}“ erwartet Ja oder Nein.") };
            case Choice: return (options ?? []).FirstOrDefault(o => o.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } o ? (o, null) : ("", $"„{text}“ steht nicht in der Auswahl von „{label}“.");
            default: return (text, null);
        }
    }

    /// <summary>So steht der Wert in der Oberfläche.</summary>
    public static string Show(string type, string value) => type switch
    {
        Password => value.Length == 0 ? "" : ScriptMask.Stars,
        Bool => value == "true" ? "Ja" : value == "false" ? "Nein" : value,
        Date when CustomFieldRules.TryDate(value, out var d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        Number when CustomFieldRules.TryNumber(value, out var n) => n.ToString(CultureInfo.GetCultureInfo("de-DE")),
        _ => value,
    };
}

/// <summary>Regeln für ein Skript, gleich für Oberfläche, API und Import.</summary>
public static partial class ScriptRules
{
    public const int MaxName = 100, MaxDescription = 1000, MaxItems = 40, MaxValue = Blocks.BlockCatalog.MaxValue, MaxLabel = 100, MaxParts = 40;
    public static readonly IReadOnlyList<string> AllPlatforms = ["windows", "linux", "macos"];
    public static readonly IReadOnlyDictionary<string, string> ViewKinds = new Dictionary<string, string>
    {
        ["status"] = "Status", ["text"] = "Satz", ["big"] = "Großer Wert", ["list"] = "Werteliste", ["table"] = "Tabelle", ["bar"] = "Balken", ["heat"] = "Heatmap", ["note"] = "Hinweis", ["head"] = "Überschrift", ["line"] = "Trennlinie",
    };

    [GeneratedRegex(@"^[\p{L}\p{N}_][\p{L}\p{N}_\-]{0,63}(\.[\p{L}\p{N}_][\p{L}\p{N}_\-]{0,63}){0,4}\z")] private static partial Regex OutputPattern();
    public static bool ValidOutput(string? name) => name is not null && OutputPattern().IsMatch(name);

    private static string Line(string? text, int max) => new string((CleanText.Of(text ?? "") ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim() is var t && t.Length > max ? t[..max] : t;

    /// <summary>Räumt eine Fassung auf und prüft sie. Vorgaben für Kennwörter müssen vorher verschlüsselt sein.</summary>
    /// <param name="strict">false beim Import: Was nicht passt, fällt weg, statt alles abzulehnen.</param>
    public static (ScriptDefinition? Clean, string? Problem) Check(ScriptDefinition d, bool strict = true)
    {
        var script = (CleanText.Of(d.Script ?? "") ?? "").ReplaceLineEndings("\n").TrimEnd();
        if (script.Trim().Length == 0) return (null, "Das Skript ist leer.");
        if (script.Length > ScriptSetupDto.MaxScript) return (null, $"Ein Skript darf höchstens {ScriptSetupDto.MaxScript} Zeichen haben.");
        if (d.Shell is not (ScriptShells.PowerShell or ScriptShells.Cmd or ScriptShells.Bash)) return (null, "Als Sprache geht PowerShell, CMD oder Bash.");
        if (d.Edition is not (ScriptSetupDto.Five or ScriptSetupDto.Seven)) return (null, "Es gibt Windows PowerShell 5.1 und PowerShell 7.");
        if (d.Bits is not (32 or 64)) return (null, "Es gibt 32 und 64 Bit.");
        if (d.Seconds is < 1 or > ScriptResultDto.MaxSeconds) return (null, $"Die Höchstdauer muss zwischen 1 und {ScriptResultDto.MaxSeconds} Sekunden liegen.");
        var platforms = AllPlatforms.Where((d.Platforms ?? []).Contains).ToList();
        var fits = platforms.Where(p => Fits(d, p)).ToList();
        if (fits.Count == 0 || strict && fits.Count != platforms.Count)
        {
            if (strict) return (null, platforms.Count == 0 ? "Wähle mindestens ein Betriebssystem." : d.Shell == ScriptShells.Bash ? "Bash läuft nur unter Linux und macOS." : d.Shell == ScriptShells.Cmd ? "CMD läuft nur unter Windows."
                : "Unter Linux und macOS gibt es nur PowerShell 7 in 64 Bit.");
            fits = d.Shell == ScriptShells.Bash ? ["linux", "macos"] : ["windows"];
        }
        if (new[] { d.Ok, d.Warning, d.Bad }.Distinct().Count() != 3) return (null, "Die Rückgabewerte für OK, Warnung und Fehler müssen verschieden sein.");

        List<ScriptInput> inputs = [];
        foreach (var i in (d.Inputs ?? []).Where(i => i is not null))
        {
            var name = (i.Name ?? "").Trim().TrimStart('$');
            if (!ScriptNames.Valid(name)) { if (strict) return (null, $"„{name}“ geht nicht als technischer Name einer Eingabe. Erlaubt sind Buchstaben ohne Umlaute, Ziffern und „_“, nicht am Anfang eine Ziffer. Namen wie PATH sind vergeben."); continue; }
            if (inputs.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { if (strict) return (null, $"Die Eingabe „{name}“ gibt es doppelt."); continue; }
            var type = ScriptTypes.Inputs.ContainsKey(i.Type ?? "") ? i.Type! : ScriptTypes.Text;
            var label = Line(i.Label, MaxLabel) is { Length: > 0 } l ? l : name;
            List<string> options = type != ScriptTypes.Choice ? [] : [.. (i.Options ?? []).Select(o => Line(o, MaxLabel)).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(100)];
            if (type == ScriptTypes.Choice && options.Count == 0) { if (strict) return (null, $"„{label}“ braucht mindestens einen Eintrag zur Auswahl."); type = ScriptTypes.Text; }
            var value = i.Default ?? "";
            if (type != ScriptTypes.Password)
            {
                (value, var problem) = ScriptTypes.Clean(type, label, value, options);
                if (problem is not null && strict) return (null, problem);
            }
            inputs.Add(new(name, label, type, value, i.Required, Line(i.Field, 64), Line(i.Hint, 300)) { Options = options });
        }
        List<ScriptOutput> outputs = [];
        foreach (var o in (d.Outputs ?? []).Where(o => o is not null))
        {
            var name = (o.Name ?? "").Trim();
            if (!ValidOutput(name)) { if (strict) return (null, $"„{name}“ geht nicht als technischer Name einer Rückgabe. Erlaubt sind Buchstaben, Ziffern, „_“ und „-“, dazwischen Punkte."); continue; }
            if (outputs.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { if (strict) return (null, $"Die Rückgabe „{name}“ gibt es doppelt."); continue; }
            outputs.Add(new(name, Line(o.Label, MaxLabel) is { Length: > 0 } l ? l : name, ScriptTypes.Outputs.ContainsKey(o.Type ?? "") ? o.Type! : ScriptTypes.Text, Line(o.Empty, 200), Line(o.Field, 64)));
        }
        if (inputs.Count > MaxItems || outputs.Count > MaxItems) return (null, $"Mehr als {MaxItems} Eingaben oder Rückgaben gehen nicht.");

        List<MaskField> mask = [];
        foreach (var f in (d.Mask ?? []).Where(f => f is not null))
        {
            if (inputs.FirstOrDefault(i => i.Name.Equals((f.Input ?? "").Trim().TrimStart('$'), StringComparison.OrdinalIgnoreCase)) is not { } input)
            {
                if (strict) return (null, $"Das Feld „{(string.IsNullOrWhiteSpace(f.Label) ? f.Input : f.Label)}“ in der Eingabemaske gehört zu keiner Eingabe. Wähle eine aus oder entferne das Feld.");
                continue;
            }
            if (mask.Any(m => m.Input == input.Name)) { if (strict) return (null, $"In der Eingabemaske steht „{input.Label}“ doppelt."); continue; }
            var kind = f.Kind is "slider" && input.Type == ScriptTypes.Number || f.Kind is "long" && input.Type == ScriptTypes.Text ? f.Kind : "auto";
            mask.Add(new(input.Name, Line(f.Label, MaxLabel), Line(f.Hint, 300), kind, f.Half, f.Min, f.Max));
        }
        List<ViewPart> view = [.. (d.View ?? []).Where(p => p is not null && ViewKinds.ContainsKey(p.Kind ?? "")).Take(MaxParts).Select(p => new ViewPart(p.Kind, Line(p.From, 200), Line(p.Title, MaxLabel), Line(p.Unit, 20), Line(p.Text, 500), p.Max, p.Warn, p.Bad)
        {
            Columns = [.. (p.Columns ?? []).Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Key)).Take(30).Select(c => new ViewColumn(Line(c.Key, 100), Line(c.Title, MaxLabel), Line(c.Unit, 20)))],
        })];
        if (strict && view.FirstOrDefault(p => p.From.Length == 0 && p.Kind is "big" or "bar") is { } open) return (null, $"In der Anzeige fehlt bei „{ViewKinds[open.Kind]}“ der Wert, den es zeigen soll.");

        var heal = d.Heal ?? new();
        var code = (CleanText.Of(heal.Code ?? "") ?? "").ReplaceLineEndings("\n").TrimEnd();
        if (heal.Enabled && heal.Script is null && code.Trim().Length == 0) return (null, "Für die Selbstheilung fehlt noch das Skript.");
        if (code.Length > ScriptResultDto.MaxScript) return (null, $"Ein Skript darf höchstens {ScriptResultDto.MaxScript} Zeichen haben.");
        if (heal.Max is < 1 or > 100 || heal.Hours is < 1 or > 720 || heal.Recheck is < 1 or > 1440) return (null, "Die Angaben zur Selbstheilung gehen so nicht: 1- bis 100-mal, in 1 bis 720 Stunden, neu prüfen nach 1 bis 1440 Minuten.");
        heal = heal with { Code = code, On = heal.On == "warn" ? "warn" : "bad", Shell = heal.Shell is ScriptShells.Bash or ScriptShells.Cmd ? heal.Shell : ScriptShells.PowerShell };
        return (d with { Script = script, Platforms = fits, Inputs = inputs, Outputs = outputs, Mask = mask, View = view, Heal = heal }, null);
    }

    /// <summary>Passt die Sprache zum Betriebssystem?</summary>
    public static bool Fits(ScriptDefinition d, string? platform) => platform switch
    {
        "windows" => d.Shell != ScriptShells.Bash,
        "linux" or "macos" => d.Shell == ScriptShells.Bash || d is { Shell: ScriptShells.PowerShell, Edition: ScriptSetupDto.Seven, Bits: 64 },
        _ => false,
    };
    /// <summary>Läuft das Skript auf diesem Betriebssystem?</summary>
    public static bool Runs(ScriptDefinition d, string? platform) => d.Platforms.Contains(platform) && Fits(d.For(platform), platform);
}
