namespace Bastion.Shared.Contracts;

/// <summary>Versionsnummern vergleichen, wie Programme sie schreiben: „1.2.3“, „24.08“, „1.2 (345)“.</summary>
public static class LooseVersion
{
    /// <summary>true, wenn candidate sicher neuer ist. Lässt sich eine der beiden nicht lesen, gilt sie nicht als neuer.</summary>
    public static bool IsNewer(string? candidate, string? installed) => Parts(candidate) is { } a && Parts(installed) is { } b && Compare(a, b) > 0;

    /// <summary>Lassen sich beide Versionen lesen, also auch „aktuell“ sicher sagen?</summary>
    public static bool Comparable(string? a, string? b) => Parts(a) is not null && Parts(b) is not null;

    private static int Compare(long[] a, long[] b)
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var c = (i < a.Length ? a[i] : 0).CompareTo(i < b.Length ? b[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    /// <summary>Nur reine Zahlenversionen, ein „v“ davor ist erlaubt. „1.2b3“ ergibt null, ein falscher Treffer wäre schlimmer als keiner.</summary>
    private static long[]? Parts(string? version)
    {
        var text = version?.Trim().TrimStart('v', 'V').Split(' ')[0];
        if (string.IsNullOrEmpty(text)) return null;
        var parts = text.Split('.', '-', '_');
        var numbers = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out numbers[i])) return null;
        return numbers;
    }
}
