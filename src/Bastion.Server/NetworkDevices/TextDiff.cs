namespace Bastion.Server.NetworkDevices;

/// <param name="Kind">+ neu, - weg, leer = unverändert, @ = hier fehlen unveränderte Zeilen.</param>
public sealed record DiffLine(string Kind, string Text);

/// <summary>Vergleicht zwei Stände Zeile für Zeile.</summary>
public static class TextDiff
{
    private const int Around = 2, Most = 20_000;

    /// <param name="before">null = es gibt nichts davor, dann steht der ganze Text da.</param>
    /// <param name="heading">Erkennt Überschriften. Die nächste davor bleibt bei jeder Änderung stehen.</param>
    public static IReadOnlyList<DiffLine> Of(List<string>? before, List<string> now, Func<string, bool> heading)
    {
        if (before is null) return [.. now.Take(Most).Select(t => new DiffLine("", t))];
        var all = Compare(before, now);
        // Nur die Änderungen, dazu die Überschrift und die Zeilen daneben.
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Kind.Length == 0) continue;
            for (var j = Math.Max(0, i - Around); j <= Math.Min(all.Count - 1, i + Around); j++) keep[j] = true;
            for (var j = i; j >= 0; j--) if (all[j].Kind != "-" && heading(all[j].Text)) { keep[j] = true; break; }
        }
        var result = new List<DiffLine>();
        for (var i = 0; i < all.Count && result.Count < Most; i++)
        {
            if (keep[i]) result.Add(all[i]);
            else if (result.Count > 0 && result[^1].Kind != "@") result.Add(new("@", ""));
        }
        if (result.Count > 0 && result[^1].Kind == "@") result.RemoveAt(result.Count - 1);
        return result;
    }

    private static List<DiffLine> Compare(List<string> a, List<string> b)
    {
        int start = 0, endA = a.Count, endB = b.Count;
        while (start < endA && start < endB && a[start] == b[start]) start++;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        var result = a.Take(start).Select(t => new DiffLine("", t)).ToList();
        int n = endA - start, m = endB - start;
        // Bei sehr langen Exporten mit Änderungen von vorn bis hinten reicht alt gegen neu.
        if ((long)n * m > 25_000_000)
        {
            result.AddRange(a.Skip(start).Take(n).Select(t => new DiffLine("-", t)));
            result.AddRange(b.Skip(start).Take(m).Select(t => new DiffLine("+", t)));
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
        result.AddRange(a.Skip(endA).Select(t => new DiffLine("", t)));
        return result;
    }
}
