using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Errors;

/// <summary>
/// Macht Zugangsdaten unkenntlich, bevor ein Fehler gespeichert wird (ab 0.98.0). Strenger als <see cref="LogSecrets"/> beim Server-Protokoll: Dieses Protokoll soll man
/// kopieren und weitergeben können, deshalb verschwindet lieber einmal zu viel.
/// </summary>
public static partial class ErrorSecrets
{
    public const string Hidden = "••••••";

    // „X-Bastion-Agent-Secret: …“, „Kennwort: …“
    [GeneratedRegex("""((?:password|passwort|kennwort|passwd|pwd|secret|token|api[-_ ]?key|access[-_]?key|authorization|cookie|community)["']?\s*[:=]\s*["']?)[^\s"',;]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Named();
    // Keys von Bastion, GitHub und Telegram
    [GeneratedRegex(@"\b(?:bst_|bsa_|bsr_|gh[pousr]_|github_pat_)[\w-]{6,}|\bbot\d{5,}:[\w-]{10,}")] private static partial Regex Known();
    // Hinter dem Fragezeichen einer Adresse steht oft ein Token.
    [GeneratedRegex(@"(\b[a-z][a-z0-9+.\-]*://[^\s?""'<>]*\?)[^\s""'<>)]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Query();
    // Lange Folgen aus Buchstaben und Ziffern sind fast immer Schlüssel oder Prüfsummen.
    [GeneratedRegex(@"(?<![\w.`<-])(?=[A-Za-z_+=-]*\d)(?=[\d_+=-]*[A-Za-z])[A-Za-z0-9_+=-]{32,}(?![\w.`>(])")] private static partial Regex Long();

    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = new StringBuilder(text.Length);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (result.Length > 0) result.Append('\n');
            // Aufrufe aus dem Programm („   at Bastion.Server…“) enthalten nur Namen.
            result.Append(line.StartsWith("   at ", StringComparison.Ordinal) ? line : One(line));
        }
        return result.ToString();
    }

    private static string One(string line)
    {
        line = Query().Replace(line, "$1" + Hidden);
        line = LogSecrets.Mask(line).Replace(LogSecrets.Hidden, Hidden, StringComparison.Ordinal);
        line = Named().Replace(line, "$1" + Hidden);
        line = Known().Replace(line, Hidden);
        return Long().Replace(line, m => Guid.TryParse(m.Value, out _) ? m.Value : Hidden);
    }

    /// <summary>Kürzt so, dass kein halbes Zeichen übrig bleibt, und lässt weg, was die Datenbank ablehnt.</summary>
    public static string Clip(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = text.Contains('\0') ? text.Replace("\0", "", StringComparison.Ordinal) : text;
        if (clean.Length > max) clean = clean[..(max - 1)] + "…";
        // Einzelne Hälften von Zeichen werden zum Ersatzzeichen, sonst scheitert das Speichern.
        return clean.Any(char.IsSurrogate) ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(clean)) : clean;
    }
}
