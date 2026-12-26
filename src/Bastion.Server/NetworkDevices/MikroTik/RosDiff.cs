using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Server.NetworkDevices.MikroTik;

/// <summary>Vergleicht zwei Exporte Zeile für Zeile.</summary>
public static partial class RosDiff
{
    /// <param name="Kind">+ neu, - weg, leer = unverändert, @ = hier fehlen unveränderte Zeilen.</param>
    public sealed record Line(string Kind, string Text);

    private const int Around = 2, Most = 20_000;

    /// <param name="before">null = es gibt nichts davor, dann steht der ganze Text da.</param>
    public static IReadOnlyList<Line> Of(string? before, string now)
    {
        var b = Rows(now);
        if (before is null) return [.. b.Take(Most).Select(t => new Line("", t))];
        var a = Rows(before);
        var all = Compare(a, b);
        // Nur die Änderungen, dazu der Pfad des Menüs und die Zeilen daneben.
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Kind.Length == 0) continue;
            for (var j = Math.Max(0, i - Around); j <= Math.Min(all.Count - 1, i + Around); j++) keep[j] = true;
            for (var j = i; j >= 0; j--) if (all[j].Kind != "-" && all[j].Text.StartsWith('/')) { keep[j] = true; break; }
        }
        var result = new List<Line>();
        for (var i = 0; i < all.Count && result.Count < Most; i++)
        {
            if (keep[i]) result.Add(all[i]);
            else if (result.Count > 0 && result[^1].Kind != "@") result.Add(new("@", ""));
        }
        if (result.Count > 0 && result[^1].Kind == "@") result.RemoveAt(result.Count - 1);
        return result;
    }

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

    private static List<Line> Compare(List<string> a, List<string> b)
    {
        int start = 0, endA = a.Count, endB = b.Count;
        while (start < endA && start < endB && a[start] == b[start]) start++;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        var result = a.Take(start).Select(t => new Line("", t)).ToList();
        int n = endA - start, m = endB - start;
        // Bei sehr langen Exporten mit Änderungen von vorn bis hinten reicht alt gegen neu.
        if ((long)n * m > 25_000_000)
        {
            result.AddRange(a.Skip(start).Take(n).Select(t => new Line("-", t)));
            result.AddRange(b.Skip(start).Take(m).Select(t => new Line("+", t)));
        }
        else
        {
            var length = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--) for (var j = m - 1; j >= 0; j--) length[i, j] = a[start + i] == b[start + j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
            for (int i = 0, j = 0; i < n || j < m;)
            {
                if (i < n && j < m && a[start + i] == b[start + j]) { result.Add(new("", a[start + i])); i++; j++; }
                else if (i < n && (j == m || length[i + 1, j] >= length[i, j + 1])) result.Add(new("-", a[start + i++]));
                else result.Add(new("+", b[start + j++]));
            }
        }
        result.AddRange(a.Skip(endA).Select(t => new Line("", t)));
        return result;
    }
}
