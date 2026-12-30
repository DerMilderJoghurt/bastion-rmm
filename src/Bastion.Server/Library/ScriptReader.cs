using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Library;

/// <summary>Skriptdatei, wie sie jemand hineinzieht oder wie sie auf GitHub liegt, samt allem, was sich daraus lesen lässt.</summary>
/// <param name="Sure">false = die Sprache ist nur vermutet.</param>
/// <param name="Meta">Die Datei bringt Angaben für Bastion mit.</param>
public sealed record ReadScript(string Name, string Description, ScriptDefinition Definition, bool Sure, string Author = "", string Note = "")
{
    public ScriptMeta? Meta { get; init; }
}

/// <summary>Angaben für Bastion am Anfang einer geteilten Datei.</summary>
public sealed record ScriptMeta(Guid Key, string Name, string Description, string Category, string Author, string License, bool Checks, bool Jobs, ScriptDefinition Definition)
{
    /// <summary>Fehlt in Dateien von vor der 0.113.0, dann gilt der Einsatz „Job“ auch hier.</summary>
    public bool? Workflows { get; init; }
}

/// <summary>Erkennt Sprache, Name, Beschreibung und Eingaben einer Skriptdatei.</summary>
public static partial class ScriptReader
{
    public static readonly IReadOnlyDictionary<string, string> Extensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".ps1"] = ScriptShells.PowerShell, [".sh"] = ScriptShells.Bash, [".bash"] = ScriptShells.Bash, [".cmd"] = ScriptShells.Cmd, [".bat"] = ScriptShells.Cmd,
    };
    private const string Begin = "bastion-script-begin", End = "bastion-script-end";

    public static string ExtensionOf(string shell) => shell switch { ScriptShells.Bash => ".sh", ScriptShells.Cmd => ".cmd", _ => ".ps1" };

    [GeneratedRegex(@"\$[A-Za-z_][\w:]*\s*=|\b(?:Get|Set|New|Remove|Write|Start|Stop|Test|Import|Invoke)-[A-Z]\w+|^\s*param\s*\(|\[(?:string|int|switch|cmdletbinding)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex PowerShellHint();
    [GeneratedRegex(@"^\s*(?:@echo\s+off|rem\s|setlocal|goto\s|::)|%\w+%|%~", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex CmdHint();
    [GeneratedRegex(@"^\s*(?:fi|done|esac)\s*$|\$\(|\becho\s|\bif\s+\[|\bapt(?:-get)?\s|\bsystemctl\s|\$\{", RegexOptions.Multiline)] private static partial Regex BashHint();
    [GeneratedRegex(@"^\s*#requires\s+.*(?:-Version\s+[67]|-PSEdition\s+Core)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex NeedsSeven();
    [GeneratedRegex(@"\?\?=?|ForEach-Object\s+-Parallel|\?\.\w", RegexOptions.IgnoreCase)] private static partial Regex LooksSeven();

    /// <summary>Text einer Datei, auch in UTF-16 oder der alten Windows-Kodierung. null = das ist keine Textdatei.</summary>
    public static string? Decode(byte[] data)
    {
        Encoding encoding = data is [0xFF, 0xFE, ..] ? Encoding.Unicode : data is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode : new UTF8Encoding(false, true);
        string text;
        try { text = encoding.GetString(data); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(data); }
        text = text.TrimStart('\uFEFF');
        return text.Contains('\0') ? null : text.ReplaceLineEndings("\n");
    }

    /// <returns>Sprache, Fassung von PowerShell und ob das sicher ist.</returns>
    public static (string Shell, string Edition, bool Sure) Language(string file, string text)
    {
        var first = text.Split('\n', 2)[0];
        var seven = NeedsSeven().IsMatch(text) || first.StartsWith("#!", StringComparison.Ordinal) && first.Contains("pwsh", StringComparison.Ordinal) ? ScriptSetupDto.Seven : LooksSeven().IsMatch(text) ? ScriptSetupDto.Seven : ScriptSetupDto.Five;
        if (Extensions.TryGetValue(Path.GetExtension(file ?? ""), out var known)) return (known, seven, true);
        if (first.StartsWith("#!", StringComparison.Ordinal))
        {
            if (first.Contains("pwsh", StringComparison.Ordinal)) return (ScriptShells.PowerShell, ScriptSetupDto.Seven, true);
            if (first.Contains("sh", StringComparison.Ordinal)) return (ScriptShells.Bash, seven, true);
        }
        var (ps, cmd, bash) = (PowerShellHint().Count(text), CmdHint().Count(text), BashHint().Count(text));
        return (cmd > ps && cmd > bash ? ScriptShells.Cmd : bash > ps ? ScriptShells.Bash : ScriptShells.PowerShell, seven, false);
    }

    /// <param name="shell">Von Hand gewählte Sprache, null = erkennen.</param>
    public static ReadScript Read(string file, string text, string? shell = null)
    {
        text = (CleanText.Of(text) ?? "").ReplaceLineEndings("\n").TrimStart('\uFEFF');
        var (meta, body) = Meta(text);
        if (meta is not null) return new(meta.Name, meta.Description, meta.Definition with { Script = body }, true, meta.Author) { Meta = meta };
        var (language, edition, sure) = Language(file, text);
        if (shell is not null) (language, sure) = (shell, true);
        var help = Help(language, text);
        var d = new ScriptDefinition
        {
            Shell = language, Edition = language == ScriptShells.PowerShell ? edition : ScriptSetupDto.Five, Script = text.TrimEnd(), Inputs = Inputs(language, text, help.Parameters),
            Platforms = language == ScriptShells.Bash ? ["linux", "macos"] : ["windows"],
        };
        return new(help.Name is { Length: > 0 } n ? n : NameOf(file), help.Text, d, sure, help.Author);
    }

    /// <summary>„check-drive-space.ps1“ wird zu „Check drive space“.</summary>
    public static string NameOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension((file ?? "").Replace('\\', '/').Split('/')[^1]).Replace('_', ' ').Replace('-', ' ').Trim();
        name = Regex.Replace(name, @"\s+", " ");
        if (name.Length == 0) return "Neues Skript";
        name = char.ToUpperInvariant(name[0]) + name[1..];
        return name.Length > ScriptRules.MaxName ? name[..ScriptRules.MaxName] : name;
    }

    // ---- Kopf ----
    [GeneratedRegex(@"<#(.*?)#>", RegexOptions.Singleline)] private static partial Regex Block();
    [GeneratedRegex(@"^[ \t#]*\.([A-Z]+)[ \t]*([^\n]*)\n(.*?)(?=^[ \t#]*\.[A-Z]{4,}|\z)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline)] private static partial Regex Section();
    [GeneratedRegex(@"^(name|titel|title|beschreibung|description|autor|author)\s*:\s*(.+)$", RegexOptions.IgnoreCase)] private static partial Regex Pair();

    private static (string Name, string Text, string Author, Dictionary<string, string> Parameters) Help(string shell, string text)
    {
        var (name, about, author) = ("", "", "");
        Dictionary<string, string> parameters = new(StringComparer.OrdinalIgnoreCase);
        if (shell == ScriptShells.PowerShell && Block().Match(text) is { Success: true } block && block.Index < 4000 && Section().IsMatch(block.Groups[1].Value + "\n"))
        {
            string synopsis = "", description = "";
            foreach (Match s in Section().Matches(block.Groups[1].Value + "\n"))
            {
                var value = Join(s.Groups[3].Value);
                switch (s.Groups[1].Value.ToUpperInvariant())
                {
                    case "SYNOPSIS": synopsis = value; break;
                    case "DESCRIPTION": description = value; break;
                    case "PARAMETER": parameters[s.Groups[2].Value.Trim()] = value; break;
                    case "NOTES":
                        if (Regex.Match(s.Groups[3].Value, @"^\s*(?:Author|Autor)\s*:\s*([^|\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline) is { Success: true } a) author = a.Groups[1].Value.Trim();
                        break;
                }
            }
            about = description.Length > 0 ? description : synopsis;
        }
        else
        {
            // Zusammenhängende Kommentare am Anfang.
            List<string> lines = [];
            foreach (var raw in text.Split('\n').Take(40))
            {
                var line = raw.Trim();
                if (line.Length == 0 && lines.Count == 0 || line.StartsWith("#!", StringComparison.Ordinal) || line.StartsWith("@echo", StringComparison.OrdinalIgnoreCase) || line.StartsWith("#requires", StringComparison.OrdinalIgnoreCase)) continue;
                var comment = shell == ScriptShells.Cmd ? line.StartsWith("::", StringComparison.Ordinal) ? line[2..] : line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ? line[4..] : null : line.StartsWith('#') ? line.TrimStart('#') : null;
                if (comment is null) break;
                comment = comment.Trim(' ', '\t', '=', '-', '*', '#');
                if (Pair().Match(comment) is { Success: true } p)
                {
                    var value = p.Groups[2].Value.Trim();
                    switch (p.Groups[1].Value.ToLowerInvariant()) { case "name" or "titel" or "title": name = value; break; case "autor" or "author": author = value; break; default: about = value; break; }
                }
                else if (comment.Length > 0) lines.Add(comment);
            }
            if (about.Length == 0) about = string.Join(" ", lines.Take(6));
        }
        static string Clip(string t, int max) => t.Length > max ? t[..(max - 1)] + "…" : t;
        return (Clip(name, ScriptRules.MaxName), Clip(about, ScriptRules.MaxDescription), Clip(author, 100), parameters);
    }

    private static string Join(string text) => string.Join(" ", text.Split('\n').Select(l => l.Trim().TrimStart('#').Trim()).Where(l => l.Length > 0));

    // ---- Eingaben ----
    [GeneratedRegex(@"kennwort|passwor[dt]|secret|token|api_?key|geheim", RegexOptions.IgnoreCase)] private static partial Regex SecretName();
    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*):?([-?])([^{}]*)\}")] private static partial Regex BashInput();
    [GeneratedRegex(@"%([A-Za-z_][A-Za-z0-9_]*)%")] private static partial Regex CmdInput();
    private static readonly HashSet<string> CmdKnown = new(StringComparer.OrdinalIgnoreCase)
    {
        "PATH", "TEMP", "TMP", "WINDIR", "SYSTEMROOT", "SYSTEMDRIVE", "USERPROFILE", "USERNAME", "USERDOMAIN", "COMPUTERNAME", "PROGRAMFILES", "PROGRAMDATA", "ALLUSERSPROFILE", "PUBLIC", "APPDATA", "LOCALAPPDATA", "COMSPEC", "CD", "DATE",
        "TIME", "RANDOM", "ERRORLEVEL", "HOMEDRIVE", "HOMEPATH", "LOGONSERVER", "OS", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "PATHEXT", "CMDCMDLINE", "PROGRAMW6432", "SESSIONNAME",
    };

    /// <summary>„Aus dem Skript lesen“: der param-Block, in Bash <c>${NAME:-Vorgabe}</c> und <c>${NAME:?}</c>, in CMD <c>%NAME%</c>.</summary>
    public static IReadOnlyList<ScriptInput> Inputs(string shell, string text, IReadOnlyDictionary<string, string>? hints = null)
    {
        hints ??= Help(shell, text).Parameters;
        List<ScriptInput> found = [];
        void Add(ScriptInput i)
        {
            if (found.Count >= ScriptRules.MaxItems || !ScriptNames.Valid(i.Name) || found.Exists(f => f.Name.Equals(i.Name, StringComparison.OrdinalIgnoreCase))) return;
            if (i.Type == ScriptTypes.Text && SecretName().IsMatch(i.Name)) i = i with { Type = ScriptTypes.Password, Default = "" };
            found.Add(i with { Hint = hints.GetValueOrDefault(i.Name) is { } h ? h.Length > 300 ? h[..299] + "…" : h : "" });
        }
        if (shell == ScriptShells.Bash)
        {
            foreach (Match m in BashInput().Matches(Uncomment(text)))
            {
                var value = m.Groups[2].Value == "-" ? m.Groups[3].Value.Trim('"', '\'') : "";
                if (value.Contains('$') || value.Contains('`')) value = "";
                Add(new(m.Groups[1].Value, m.Groups[1].Value, decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out _) ? ScriptTypes.Number : ScriptTypes.Text, value, m.Groups[2].Value == "?"));
            }
            return found;
        }
        if (shell == ScriptShells.Cmd)
        {
            var own = Regex.Matches(text, @"\bset\s+(?:/[ap]\s+)?""?([A-Za-z_][A-Za-z0-9_]*)\s*=", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in CmdInput().Matches(text)) if (!own.Contains(m.Groups[1].Value) && !CmdKnown.Contains(m.Groups[1].Value)) Add(new(m.Groups[1].Value, m.Groups[1].Value, ScriptTypes.Text));
            return found;
        }
        foreach (var part in ParamBlock(text)) if (Parameter(part) is { } input) Add(input);
        return found;
    }

    private static string Uncomment(string text) => string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));

    /// <summary>Teile des param-Blocks am Anfang eines PowerShell-Skripts, an den Kommas getrennt und ohne Kommentare.</summary>
    internal static List<string> ParamBlock(string text)
    {
        var at = 0;
        // Vor param stehen höchstens Kommentare, using und Attribute wie [CmdletBinding()].
        while (at < text.Length)
        {
            if (char.IsWhiteSpace(text[at])) { at++; continue; }
            if (Skip(text, ref at)) continue;
            if (text[at] == '[') { var depth = 0; do { if (Skip(text, ref at)) continue; depth += text[at] == '[' ? 1 : text[at] == ']' ? -1 : 0; at++; } while (at < text.Length && depth > 0); continue; }
            if (string.Compare(text, at, "using ", 0, 6, StringComparison.OrdinalIgnoreCase) == 0) { at = text.IndexOf('\n', at) is var n && n < 0 ? text.Length : n; continue; }
            break;
        }
        if (at + 5 > text.Length || string.Compare(text, at, "param", 0, 5, StringComparison.OrdinalIgnoreCase) != 0) return [];
        at += 5;
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        if (at >= text.Length || text[at] != '(') return [];
        at++;
        List<string> parts = [];
        var (level, part) = (0, new StringBuilder());
        while (at < text.Length)
        {
            var before = at;
            var quoted = text[at] is '\'' or '"';
            if (Skip(text, ref at)) { if (quoted) part.Append(text, before, at - before); continue; }
            var c = text[at++];
            if (c is '(' or '[' or '{') level++;
            else if (c is ')' or ']' or '}') { if (level == 0) { parts.Add(part.ToString()); return [.. parts.Select(p => p.Trim()).Where(p => p.Length > 0)]; } level--; }
            if (c == ',' && level == 0) { parts.Add(part.ToString()); part.Clear(); }
            else part.Append(c);
        }
        return [];
    }

    /// <summary>Überspringt einen Kommentar oder eine Zeichenkette.</summary>
    private static bool Skip(string text, ref int at)
    {
        if (text[at] == '<' && at + 1 < text.Length && text[at + 1] == '#') { at = text.IndexOf("#>", at, StringComparison.Ordinal) is var e && e < 0 ? text.Length : e + 2; return true; }
        if (text[at] == '#') { at = text.IndexOf('\n', at) is var e && e < 0 ? text.Length : e; return true; }
        if (text[at] is not ('\'' or '"')) return false;
        var quote = text[at++];
        while (at < text.Length)
        {
            if (quote == '"' && text[at] == '`') { at += 2; continue; }
            if (text[at] == quote) { if (at + 1 < text.Length && text[at + 1] == quote) { at += 2; continue; } at++; break; }
            at++;
        }
        at = Math.Min(at, text.Length);
        return true;
    }

    [GeneratedRegex(@"^(.*?)\$([A-Za-z_]\w*)\s*(?:=\s*(.*))?$", RegexOptions.Singleline)] private static partial Regex ParameterPattern();
    [GeneratedRegex(@"\[\s*([\w.\[\]]+)\s*\]")] private static partial Regex TypePattern();
    [GeneratedRegex(@"ValidateSet\s*\(([^)]*)\)", RegexOptions.IgnoreCase)] private static partial Regex SetPattern();
    [GeneratedRegex(@"'((?:[^']|'')*)'|""([^""$`]*)""")] private static partial Regex Quoted();

    private static ScriptInput? Parameter(string part)
    {
        if (ParameterPattern().Match(part) is not { Success: true } m) return null;
        var (before, name, value) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Trim());
        var types = TypePattern().Matches(before).Select(t => t.Groups[1].Value.ToLowerInvariant().Replace("system.", "")).ToList();
        List<string> options = SetPattern().Match(before) is { Success: true } set ? [.. Quoted().Matches(set.Groups[1].Value).Select(q => q.Groups[1].Success ? q.Groups[1].Value.Replace("''", "'") : q.Groups[2].Value)] : [];
        var type = options.Count > 0 ? ScriptTypes.Choice : types.Any(t => t is "int" or "int32" or "int64" or "long" or "double" or "decimal" or "float" or "single" or "uint32" or "uint16" or "byte") ? ScriptTypes.Number
            : types.Any(t => t is "switch" or "bool" or "boolean") ? ScriptTypes.Bool : types.Any(t => t is "datetime") ? ScriptTypes.Date : types.Any(t => t is "securestring" or "security.securestring") ? ScriptTypes.Password : ScriptTypes.Text;
        var plain = Quoted().Match(value) is { Success: true } q && q.Length == value.Length ? q.Groups[1].Success ? q.Groups[1].Value.Replace("''", "'") : q.Groups[2].Value
            : value.Equals("$true", StringComparison.OrdinalIgnoreCase) ? "true" : value.Equals("$false", StringComparison.OrdinalIgnoreCase) ? "false" : Regex.IsMatch(value, @"^-?\d+(\.\d+)?$") ? value : "";
        if (ScriptTypes.Clean(type, name, plain, options) is not { Problem: null } clean) clean = ("", null);
        return new(name, name, type, type == ScriptTypes.Password ? "" : clean.Value, Regex.IsMatch(before, @"\bMandatory\b(?!\s*=\s*\$false)", RegexOptions.IgnoreCase)) { Options = options };
    }

    // ---- Angaben für Bastion ----
    private static readonly JsonSerializerOptions MetaJson = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Datei zum Teilen: Angaben für Bastion als Kommentar, darunter das Skript.</summary>
    public static string Write(ScriptMeta meta)
    {
        var prefix = meta.Definition.Shell == ScriptShells.Cmd ? "rem " : "# ";
        var script = meta.Definition.Script;
        var json = JsonSerializer.Serialize(meta with { Definition = meta.Definition with { Script = "" } }, MetaJson);
        var head = string.Join('\n', new[] { Begin }.Concat(json.Split('\n').Select(l => l.TrimEnd('\r'))).Append(End).Select(l => prefix + l));
        if (!script.StartsWith("#!", StringComparison.Ordinal)) return head + "\n" + script + "\n";
        var lines = script.Split('\n', 2);
        return lines[0] + "\n" + head + "\n" + (lines.Length > 1 ? lines[1] : "") + "\n";
    }

    private static (ScriptMeta? Meta, string Body) Meta(string text)
    {
        var lines = text.Split('\n');
        static string Bare(string l) => l.TrimStart() is var t && t.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ? t[4..] : t.StartsWith('#') ? t[1..] : t;
        var from = Array.FindIndex(lines, 0, Math.Min(3, lines.Length), l => Bare(l).Trim() == Begin);
        var to = from < 0 ? -1 : Array.FindIndex(lines, from, l => Bare(l).Trim() == End);
        if (to < 0) return (null, text);
        try
        {
            if (JsonSerializer.Deserialize<ScriptMeta>(string.Join('\n', lines[(from + 1)..to].Select(Bare)), JsonSerializerOptions.Web) is not { Name.Length: > 0, Definition: not null } meta || meta.Key == Guid.Empty) return (null, text);
            return (meta with { Description = meta.Description ?? "", Category = meta.Category ?? "", Author = meta.Author ?? "", License = meta.License ?? "" }, string.Join('\n', lines[..from].Concat(lines[(to + 1)..])));
        }
        catch (JsonException) { return (null, text); }
    }
}
