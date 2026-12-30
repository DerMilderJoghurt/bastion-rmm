using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Wert einer Eingabe, so wie ihn der Agent bekommt.</summary>
/// <param name="Type">text, number, date, bool, choice oder password.</param>
/// <param name="Value">Zahlen mit Punkt, Datum als 2026-12-31, Ja/Nein als true und false.</param>
public sealed record ScriptValueDto(string Name, string Type, string Value);

/// <summary>Wie ein Skript aus der Bibliothek läuft (ab Agent 0.106.0). Steht als JSON unter <see cref="Key"/> im Auftrag <see cref="AgentActions.ScriptRun"/>.</summary>
/// <param name="Edition">Nur bei PowerShell: „5“ = Windows PowerShell 5.1, „7“ = PowerShell 7.</param>
/// <param name="Bits">64 oder 32, zählt nur bei PowerShell unter Windows.</param>
/// <param name="User">Mit den Rechten des angemeldeten Benutzers statt als SYSTEM oder root.</param>
/// <param name="Return">Variablen, deren Wert nach dem Lauf zurückkommen soll (ab Agent 0.108.0). Ältere übergehen das.</param>
/// <param name="All">Beim Test: alle Variablen, die das Skript selbst gesetzt hat.</param>
public sealed record ScriptSetupDto(string Edition = ScriptSetupDto.Five, int Bits = 64, bool User = false, IReadOnlyList<ScriptValueDto>? Values = null, IReadOnlyList<string>? Return = null, bool All = false)
{
    public const string Key = "setup", Five = "5", Seven = "7";
    /// <summary>So lang darf ein Skript mit diesen Angaben sein. Es reist in Stücken.</summary>
    public const int MaxScript = 100_000, Part = 30_000;

    /// <summary>Ohne eine dieser Angaben kann das Skript auch ein älterer Agent ausführen.</summary>
    public static bool Plain(string shell, string script, ScriptSetupDto setup)
        => (shell != ScriptShells.PowerShell || setup is { Edition: Five, Bits: 64 }) && !setup.User && !setup.Wants && setup.Values is not { Count: > 0 } && script.Length <= ScriptResultDto.MaxScript;

    /// <summary>Soll der Agent nach dem Lauf Variablen lesen?</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Wants => All || Return is { Count: > 0 };

    public static ScriptSetupDto? Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<ScriptSetupDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Zerlegt einen Text in Stücke, die unter Windows in eine Umgebungsvariable passen.</summary>
    public static IEnumerable<string> Parts(string text)
    {
        for (var at = 0; at < text.Length;)
        {
            var length = Math.Min(Part, text.Length - at);
            if (at + length < text.Length && char.IsHighSurrogate(text[at + length - 1])) length--;
            yield return text.Substring(at, length);
            at += length;
        }
    }
}

/// <summary>Variable, die ein Skript gesetzt hat.</summary>
/// <param name="Type">text, number, bool, date, list, object, null oder secret. Zu „secret“ kommt nie ein Wert mit, „object“ nennt nur eine Beschreibung.</param>
/// <param name="Items">Nur bei „list“.</param>
public sealed record ScriptVariableDto(string Name, string Type, string Value, IReadOnlyList<string>? Items = null)
{
    public const string Text = "text", Number = "number", Bool = "bool", Date = "date", List = "list", Object = "object", Null = "null", Secret = "secret";
    public const int MaxCount = 300, MaxItems = 200, MaxValue = 16_000;
}

/// <summary>Namen von Eingaben und Rückgaben.</summary>
public static partial class ScriptNames
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}\\z")] private static partial Regex Pattern();

    /// <summary>Damit ließe sich ändern, wie das Skript startet, oder PowerShell nimmt sie nicht an.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "PATHEXT", "HOME", "USER", "LOGNAME", "SHELL", "IFS", "ENV", "BASH_ENV", "BASHOPTS", "SHELLOPTS", "PS4", "PROMPT_COMMAND", "COMSPEC", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "PSMODULEPATH", "USERPROFILE",
        "ARGS", "INPUT", "HOST", "ERROR", "TRUE", "FALSE", "NULL", "PID", "PWD", "MATCHES", "THIS", "PSITEM", "PSCMDLET", "PSBOUNDPARAMETERS", "MYINVOCATION", "EXECUTIONCONTEXT", "LASTEXITCODE", "PROFILE", "PSHOME", "PSVERSIONTABLE", "FOREACH", "SWITCH", "SENDER", "EVENT", "STACKTRACE", "UID", "EUID", "PPID",
    };

    public static bool Valid(string? name)
        => name is not null && Pattern().IsMatch(name) && !Reserved.Contains(name) && !name.StartsWith("BASTION", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("LD_", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("DYLD_", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Macht Kennwörter in Ausgaben unkenntlich, soweit sie sich erkennen lassen. Der Agent tut das vor dem Senden, der Server vor dem Speichern noch einmal.</summary>
public static class ScriptMask
{
    public const string Stars = "***";
    /// <summary>Kürzeres kommt in jedem Text vor, die Ausgabe wäre danach unlesbar.</summary>
    private const int Shortest = 3;

    public static IReadOnlyList<string> Secrets(ScriptSetupDto? setup) => [.. (setup?.Values ?? []).Where(v => v.Type == "password").Select(v => v.Value)];

    public static string Apply(string? text, IReadOnlyCollection<string> secrets)
    {
        if (string.IsNullOrEmpty(text) || secrets.Count == 0) return text ?? "";
        // Das längste zuerst, sonst bliebe von einem Kennwort, das ein anderes enthält, der Rest stehen.
        foreach (var form in secrets.Where(s => s.Length >= Shortest).SelectMany(Forms).Where(f => f.Length >= Shortest).Distinct(StringComparer.Ordinal).OrderByDescending(f => f.Length))
            text = text.Replace(form, Stars, StringComparison.Ordinal);
        return text;
    }

    /// <summary>So steht ein Kennwort gewöhnlich in einer Ausgabe: wörtlich, in JSON, in einer Adresse und als Base64.</summary>
    private static IEnumerable<string> Forms(string secret)
    {
        yield return secret;
        yield return JsonSerializer.Serialize(secret)[1..^1];
        yield return secret.Replace("\\", "\\\\").Replace("\"", "\\\"");
        yield return Uri.EscapeDataString(secret);
        yield return Convert.ToBase64String(Encoding.UTF8.GetBytes(secret));
        yield return Convert.ToBase64String(Encoding.Unicode.GetBytes(secret));
    }
}
