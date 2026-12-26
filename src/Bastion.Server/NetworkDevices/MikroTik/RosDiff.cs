using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Vergleicht zwei Exporte Zeile für Zeile.</summary>
public static partial class RosDiff
{
    /// <param name="before">null = es gibt nichts davor, dann steht der ganze Text da.</param>
    public static IReadOnlyList<DiffLine> Of(string? before, string now) => TextDiff.Of(before is null ? null : Rows(before), Rows(now), text => text.StartsWith('/'));

    /// <summary>Ein Eintrag je Zeile: Umbrochene Zeilen (\ am Ende) gehören zusammen. Die Kopfzeilen mit der Uhrzeit zählen nicht.</summary>
    private static List<string> Rows(string text)
    {
        var rows = new List<string>();
        var open = false;
        foreach (var line in RosBackups.Body(text).Split('\n'))
        {
            if (open) rows[^1] = rows[^1] + line.TrimStart(); else rows.Add(line);
            open = line.EndsWith('\\');
            if (open) rows[^1] = rows[^1][..^1];
        }
        return [.. rows.Select(r => NonAscii().Replace(r, m => Encoding.UTF8.GetString(Convert.FromHexString(m.Value.Replace("\\", "")))))];
    }

    /// <summary>Umlaute stehen im Export als „\C3\A4“.</summary>
    [GeneratedRegex(@"(?:\\[89A-F][0-9A-F])+")]
    private static partial Regex NonAscii();
}
