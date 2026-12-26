using System.Text.RegularExpressions;

namespace Bastion.Server.NetworkDevices;

/// <summary>Platzhalter wie {{name}} in Vorlagen. Was Bastion nicht selbst weiß, fragt es beim Anwenden.</summary>
public static partial class Placeholders
{
    [GeneratedRegex(@"\{\{\s*([\p{L}\p{N}_ .()-]{1,60}?)\s*\}\}")]
    private static partial Regex Holder();

    /// <summary>Platzhalter, deren Wert der Benutzer angeben muss.</summary>
    public static IReadOnlyList<string> Asked(string text, IReadOnlyCollection<string> known) => [.. Holder().Matches(text).Select(m => m.Groups[1].Value).Where(n => !known.Contains(n, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    public static string Fill(string text, Func<string, string?> value) => Holder().Replace(text, m => value(m.Groups[1].Value) ?? "");

    public static string? Get(IReadOnlyDictionary<string, string>? values, string name) => values?.FirstOrDefault(v => v.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>Der erste Platzhalter ohne Wert.</summary>
    public static string? Missing(string text, IReadOnlyCollection<string> known, IReadOnlyDictionary<string, string>? values) => Asked(text, known).FirstOrDefault(n => string.IsNullOrWhiteSpace(Get(values, n)));
}
