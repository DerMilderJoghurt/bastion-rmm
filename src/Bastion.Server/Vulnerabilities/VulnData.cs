using System.Globalization;
using System.Text;

namespace Bastion.Server.Vulnerabilities;

/// <summary>CVE-Nummern als Zahl: Jahr mal zehn Millionen plus laufende Nummer. Das spart in Tabellen mit Millionen Zeilen viel Platz.</summary>
public static class CveId
{
    private const long Year = 10_000_000;

    public static long? Parse(string? id)
    {
        if (id is null || id.Length is < 13 or > 16 || !id.StartsWith("CVE-", StringComparison.OrdinalIgnoreCase) || id[8] != '-') return null;
        return int.TryParse(id.AsSpan(4, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) && long.TryParse(id.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? year * Year + number : null;
    }

    /// <summary>Bereiche für eine angefangene Nummer wie „CVE-2025-80“, auch ohne „CVE-“. null, wenn der Text keine ist.</summary>
    public static IReadOnlyList<(long From, long To)>? Range(string? text)
    {
        text = text?.Trim() ?? "";
        var named = text.StartsWith("CVE-", StringComparison.OrdinalIgnoreCase);
        if (named) text = text[4..];
        if (text.Length is < 5 or > 12 || text[4] != '-' || !int.TryParse(text.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < 1999 or > 2100) return null;
        var digits = text[5..];
        if (digits.Length == 0) return named ? [(year * Year, (year + 1) * Year)] : null;
        if (!digits.All(char.IsAsciiDigit)) return null;
        // Nummern sind mindestens vierstellig, mit Nullen davor nur bis dahin.
        var number = long.Parse(digits, CultureInfo.InvariantCulture);
        var list = new List<(long, long)>();
        long step = 1;
        for (var length = digits.Length; length <= 7; length++, step *= 10)
            if (length == 4 || length > 4 && digits[0] != '0') list.Add((year * Year + number * step, year * Year + (number + 1) * step));
        return list;
    }

    /// <summary>„EUVD-2026-1234“ als Zahl, nach demselben Muster.</summary>
    public static long? ParseEuvd(string? id)
        => id?.Trim().Split('-') is [var name, { Length: 4 } y, { Length: >= 1 and <= 7 } n] && name.Equals("EUVD", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? year * Year + number : null;

    public static string EuvdText(long id) => string.Create(CultureInfo.InvariantCulture, $"EUVD-{id / Year}-{id % Year}");

    public static string Text(long id) => string.Create(CultureInfo.InvariantCulture, $"CVE-{id / Year}-{id % Year:0000}");
}

internal sealed record CveRow(long Id, float? Score, string? Vector, string? Text, DateTimeOffset? Published, DateTimeOffset? Modified, short Rank)
{
    public short Severity => Severities.Of(Score);
}

internal sealed record RangeRow(long Cve, string Vendor, string Product, string? From, bool FromExclusive, string? To, bool ToInclusive, string? Note = null, short Platforms = 0, string? Needs = null);

internal sealed record EpssRow(long Cve, float Score, float Percentile);

internal sealed record ExploitedRow(long Cve, DateOnly Added, DateOnly? Due, bool Ransomware);

/// <summary>Ein Eintrag einer Quelle. <see cref="Withdrawn"/>: zurückgezogen, bisherige Angaben entfallen.</summary>
internal sealed record VulnItem(CveRow Cve, IReadOnlyList<RangeRow> Ranges, bool Withdrawn = false);

public static class Severities
{
    public const short Critical = 4, High = 3, Medium = 2, Low = 1, None = 0;
    public static short Of(float? score) => score switch { >= 9 => Critical, >= 7 => High, >= 4 => Medium, > 0 => Low, _ => None };
    public static string Label(short severity) => severity switch { Critical => "Kritisch", High => "Hoch", Medium => "Mittel", Low => "Niedrig", _ => "Ohne Bewertung" };
}

public static class VulnNames
{
    public const short Windows = 1, Mac = 2, Linux = 4, Other = 8;

    /// <summary>„Notepad++“ → notepad++, „Firefox ESR“ → firefox_esr, „7-zip“ → 7_zip.</summary>
    public static string Key(string? text)
    {
        var b = new StringBuilder();
        foreach (var c in (text ?? "").ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '+' or '.') b.Append(c);
            else if (c != '\\' && b.Length > 0 && b[^1] != '_') b.Append('_');
            if (b.Length >= 120) break;
        }
        return b.ToString().Trim('_', '.');
    }

    /// <summary>Client und Server haben oft dieselbe Build-Nummer, aber nicht dieselben Lücken.</summary>
    public static string WindowsBuild(string build, bool server) => $"win:{build}:{(server ? "s" : "c")}";

    /// <summary>10.0.26100.7462 → 26100, 6.3.9600.1 → 9600. 10.1.… ist das Windows SDK.</summary>
    public static string? BuildOf(string? version)
        => version?.Split('.') is { Length: 4 } p && (p[0] == "10" && p[1] == "0" || p[0] == "6") && p.All(x => x.Length is > 0 and < 7 && x.All(char.IsAsciiDigit)) ? p[2] : null;

    internal static string? Clip(string? text, int max) => text is null || text.Length <= max ? text : text[..max].TrimEnd() + " …";
}
