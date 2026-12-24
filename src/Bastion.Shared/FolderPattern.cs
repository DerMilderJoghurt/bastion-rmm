using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Shared;

/// <summary>
/// Ein Ordner, den der Schwachstellen-Scan ignoriert (ab 0.70.1): ein ganzer Pfad, ein Pfad mit Platzhaltern (C:\Users\*\Downloads) oder nur ein
/// Name (node_modules), der dann überall gilt. Unterordner gehören immer dazu.
/// </summary>
public sealed class FolderPattern
{
    public const int MaxLength = 300;
    private readonly Regex _exact, _inside;

    public string Text { get; }

    /// <param name="ignoreCase">Windows und Mac unterscheiden Groß- und Kleinschreibung nicht, Linux schon.</param>
    public FolderPattern(string text, bool ignoreCase)
    {
        Text = text;
        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : 0);
        var body = IsPath(text) ? Body(text) : @"(?:.*[\\/])?" + Body(text);
        _exact = new Regex($@"\A{body}\z", options, TimeSpan.FromSeconds(1));
        // „C:\“ endet schon mit dem Schrägstrich.
        _inside = new Regex(text[^1] is '\\' or '/' ? $@"\A{body}" : $@"\A{body}[\\/]", options, TimeSpan.FromSeconds(1));
    }

    private static string Body(string text)
    {
        var regex = new StringBuilder();
        foreach (var c in text)
            regex.Append(c switch { '*' => @"[^\\/]*", '?' => @"[^\\/]", '\\' or '/' => @"[\\/]", _ => Regex.Escape(c.ToString()) });
        return regex.ToString();
    }

    private static bool IsPath(string text) => text.Contains('\\') || text.Contains('/');

    /// <summary>Ist genau dieser Ordner gemeint? Für die Suche, die von oben nach unten geht.</summary>
    public bool IsFolder(string folder) => _exact.IsMatch(folder.Length > 3 ? folder.TrimEnd('\\', '/') : folder);

    /// <summary>Liegt die Datei in diesem Ordner oder darunter?</summary>
    public bool Contains(string file) => _inside.IsMatch(file);

    /// <summary>Prüft eine Eingabe und bringt sie in die Form, die gespeichert wird.</summary>
    /// <param name="error">Warum der Eintrag nicht geht.</param>
    /// <param name="warning">Der Eintrag geht, trifft aber sehr viel.</param>
    public static string? Read(string? text, out string? error, out string? warning)
    {
        (error, warning) = (null, null);
        text = (text ?? "").Trim().Trim('"', '„', '“').Trim();
        if (text.Length == 0) { error = "Bitte einen Ordner angeben."; return null; }
        if (text.Length > MaxLength) { error = $"Der Eintrag ist zu lang (höchstens {MaxLength} Zeichen)."; return null; }
        if (text.Any(char.IsControl) || text.IndexOfAny(['<', '>', '|', '"']) >= 0) { error = "Diese Zeichen kommen in Ordnernamen nicht vor: < > | \""; return null; }
        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal)) { error = "Netzwerkordner durchsucht der Scan ohnehin nicht."; return null; }
        if (text.Contains('%') || text[0] is '~' or '$') { error = @"Abkürzungen wie %USERPROFILE% oder ~ gehen nicht. Nimm stattdessen einen Platzhalter, zum Beispiel C:\Users\*\Downloads."; return null; }
        var windows = text.Length >= 2 && text[1] == ':' && (char.IsAsciiLetter(text[0]) || text[0] is '*' or '?');
        if (windows)
        {
            text = text.Replace('/', '\\');
            if (text.Length == 2) text += "\\";
            if (text[2] != '\\') { error = @"Nach dem Laufwerk fehlt der Schrägstrich, zum Beispiel C:\Ordner."; return null; }
            text = char.ToUpperInvariant(text[0]) + ":\\" + string.Join('\\', text[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        else if (text[0] == '/') text = "/" + string.Join('/', text.Split('/', StringSplitOptions.RemoveEmptyEntries));
        else if (IsPath(text.TrimEnd('\\', '/'))) { error = @"Bitte den ganzen Pfad angeben, zum Beispiel C:\Daten\Archiv oder /srv/archiv, oder nur einen Ordnernamen wie node_modules."; return null; }
        else text = text.TrimEnd('\\', '/');
        if (text.IndexOf(':', windows ? 2 : 0) >= 0 && (windows || text[0] != '/')) { error = "Ein Doppelpunkt geht nur beim Laufwerk."; return null; }
        var parts = text.Split('\\', '/').Skip(windows || text[0] == '/' ? 1 : 0).Where(p => p.Length > 0).ToList();
        if (parts.Any(p => p is "." or "..")) { error = "Bitte den Pfad ohne . und .. angeben."; return null; }
        if (parts.Count == 0) { warning = $"„{text}“ ist das ganze Laufwerk. Dann verschwinden alle Funde darauf, die zu keinem installierten Programm gehören, auch gefährliche."; return text; }
        if (parts.All(p => p.All(c => c is '*' or '?')))
        {
            if (!windows && text[0] != '/') { error = "Nur Platzhalter würden jeden Ordner treffen."; return null; }
            warning = $"„{text}“ trifft fast alles auf dem Laufwerk.";
        }
        else if (parts.Count == 1 && Wide.Contains(parts[0])) warning = $"„{text}“ umfasst sehr viele Programme. Meist reicht ein Unterordner.";
        return text;
    }

    private static readonly HashSet<string> Wide = new(StringComparer.OrdinalIgnoreCase) { "Windows", "Users", "Benutzer", "Program Files", "Program Files (x86)", "Programme", "ProgramData", "AppData", "Applications", "Library", "usr", "opt", "home", "var", "srv", "bin" };
}
