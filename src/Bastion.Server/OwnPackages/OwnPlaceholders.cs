using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.CustomFields;
using Bastion.Shared.Contracts;

namespace Bastion.Server.OwnPackages;

/// <summary>Stück einer Parameterzeile für die Vorschau.</summary>
/// <param name="Kind">text, value, secret oder missing.</param>
public sealed record OwnArgPart(string Text, string Kind);

/// <summary>Ergebnis des Ausfüllens.</summary>
/// <param name="Text">Fertige Zeile, nur der Paketordner steht noch als Platzhalter drin. null = so geht es nicht.</param>
/// <param name="Missing">Felder ohne Wert, mit ihrem Namen, sonst mit dem Platzhalter.</param>
/// <param name="Problem">Wert, der sich so nicht einsetzen lässt.</param>
public sealed record OwnFilled(string? Text, IReadOnlyList<string> Secrets, IReadOnlyList<string> Missing, string? Problem, IReadOnlyList<OwnArgPart> Parts);

/// <summary>
/// Platzhalter in den Parametern eigener Pakete: {{Paketordner}} und {{technischer_name}} eines eigenen Felds. Fehlt ein Wert, startet nichts.
/// Der Agent startet das Installationsprogramm ohne cmd und ohne PowerShell, deshalb darf ein Wert nur nicht aus seinem Parameter ausbrechen.
/// </summary>
public static partial class OwnPlaceholders
{
    public const int MaxLength = 4000;
    [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_.-]{1,100})\s*\}\}")] private static partial Regex Holder();
    private static readonly string FolderName = OwnPackaging.Folder.Trim('{', '}');

    /// <summary>Technische Namen der Felder in diesen Zeilen, ohne den Paketordner.</summary>
    public static IReadOnlyList<string> Names(params string?[] lines)
        => [.. lines.SelectMany(l => Holder().Matches(l ?? "").Select(m => m.Groups[1].Value)).Where(n => !n.Equals(FolderName, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static bool UsesFolder(string? line) => Holder().Matches(line ?? "").Any(m => m.Groups[1].Value.Equals(FolderName, StringComparison.OrdinalIgnoreCase));

    public static string? Problem(string? line)
        => line is null ? null : line.Length > MaxLength ? $"Die Parameter dürfen höchstens {MaxLength} Zeichen haben."
            : line.Any(char.IsControl) ? "Die Parameter müssen in einer Zeile stehen."
            : line.Count(c => c == '"') % 2 != 0 ? "In den Parametern fehlt ein Anführungszeichen."
            : Holder().Replace(line, "") is var rest && (rest.Contains("{{", StringComparison.Ordinal) || rest.Contains("}}", StringComparison.Ordinal)) ? "Ein Platzhalter ist unvollständig. Er steht zwischen zwei geschweiften Klammern auf jeder Seite, zum Beispiel {{Paketordner}}." : null;

    public static OwnFilled Fill(string line, IReadOnlyDictionary<string, DeviceFieldValue> values)
    {
        StringBuilder text = new();
        List<OwnArgPart> parts = [];
        List<string> secrets = [], missing = [];
        string? problem = null;
        var (at, quoted) = (0, false);
        foreach (Match m in Holder().Matches(line))
        {
            Plain(line[at..m.Index]);
            at = m.Index + m.Length;
            var name = m.Groups[1].Value;
            if (name.Equals(FolderName, StringComparison.OrdinalIgnoreCase))
            {
                text.Append(OwnPackaging.Folder);
                parts.Add(new(OwnPackaging.Folder, "folder"));
                continue;
            }
            var field = values.GetValueOrDefault(name);
            if (field?.Value is not { Length: > 0 } value)
            {
                missing.Add(field?.Field.Name ?? $"{{{{{name}}}}}");
                parts.Add(new("fehlt", "missing"));
                continue;
            }
            if (value.Contains('"') || value.Any(char.IsControl)) problem ??= $"Der Wert im Feld „{field.Field.Name}“ enthält ein Anführungszeichen oder einen Zeilenumbruch. Das geht in Parametern nicht.";
            else if (!quoted && value.Any(char.IsWhiteSpace)) problem ??= $"Der Wert im Feld „{field.Field.Name}“ enthält ein Leerzeichen. Setz den Platzhalter in den Parametern in Anführungszeichen.";
            // Vor einem Anführungszeichen hebt ein Backslash es auf. Doppelt steht er für sich selbst.
            if (at < line.Length && line[at] == '"' && value.EndsWith('\\')) value += new string('\\', value.Length - value.TrimEnd('\\').Length);
            if (field.Secret) secrets.Add(field.Value);
            text.Append(value);
            parts.Add(field.Secret ? new("••••••••••••", "secret") : new(value, "value"));
        }
        Plain(line[at..]);
        return new(missing.Count > 0 || problem is not null ? null : text.ToString(), [.. secrets.Distinct()], [.. missing.Distinct()], problem, parts);

        void Plain(string piece)
        {
            if (piece.Length == 0) return;
            if (piece.Count(c => c == '"') % 2 != 0) quoted = !quoted;
            text.Append(piece);
            parts.Add(new(piece, "text"));
        }
    }
}
