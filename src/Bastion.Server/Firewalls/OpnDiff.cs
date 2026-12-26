using System.Text.RegularExpressions;
using Bastion.Server.NetworkDevices;

namespace Bastion.Server.Firewalls;

/// <summary>Vergleicht zwei Stände der config.xml Zeile für Zeile.</summary>
public static partial class OpnDiff
{
    /// <param name="before">null = es gibt nichts davor, dann steht der ganze Text da.</param>
    public static IReadOnlyList<DiffLine> Of(string? before, string now) => TextDiff.Of(before is null ? null : Rows(before), Rows(now), Heading().IsMatch);

    /// <summary>Wer zuletzt wann gespeichert hat, steht bei jedem Stand anders da und zählt nicht als Änderung.</summary>
    private static List<string> Rows(string text) => [.. Revision().Replace(text, "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0)];

    [GeneratedRegex(@"^[ \t]*<revision\b.*?</revision>[ \t]*\r?\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Revision();
    /// <summary>Beginn eines Abschnitts in den ersten beiden Ebenen.</summary>
    [GeneratedRegex(@"^(?: {2}| {4})<[^/>]+>$")]
    private static partial Regex Heading();
}
