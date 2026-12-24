using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Server.Geo;

/// <summary>Ein Ort auf der Karte.</summary>
/// <param name="Place">„München“, bei Postleitzahlen ohne die Zahl.</param>
/// <param name="Country">ISO-Kürzel, null = nicht bekannt.</param>
/// <param name="How">manual, address oder ip.</param>
public sealed record GeoPoint(double Lat, double Lon, string Place, string? Country, string How);

/// <summary>Ein Treffer der Ortssuche.</summary>
public sealed record GeoHit(string Label, string Sub, double Lat, double Lon, string Place, string? Country);

public readonly record struct PostalRow(string Zip, string Place, string Region, float Lat, float Lon);

/// <summary>Postleitzahlen eines Landes aus GeoNames.</summary>
public sealed partial class PostalCodes(string country, PostalRow[] rows)
{
    private readonly ILookup<string, PostalRow> _byZip = rows.ToLookup(r => Key(r.Zip));
    public string Country => country;
    public int Count => rows.Length;

    /// <summary>Tabulatorgetrennt: Land, Postleitzahl, Ort, Region, …, Breite, Länge, Genauigkeit.</summary>
    public static PostalCodes Read(string country, TextReader reader)
    {
        List<PostalRow> rows = [];
        // Orte und Regionen wiederholen sich tausendfach.
        Dictionary<string, string> texts = [];
        string One(string t) { if (texts.TryGetValue(t, out var known)) return known; texts[t] = t; return t; }
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split('\t');
            if (f.Length < 11 || f[1].Length is 0 or > 20 || !float.TryParse(f[9], CultureInfo.InvariantCulture, out var lat) || !float.TryParse(f[10], CultureInfo.InvariantCulture, out var lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) continue;
            rows.Add(new(f[1].Trim(), One(f[2].Trim()), One(f[3].Trim()), lat, lon));
        }
        return new(country, [.. rows]);
    }

    private static string Key(string zip) => zip.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>Zum Vergleichen: ohne Groß- und Kleinschreibung, Akzente und Satzzeichen, „ü“ und „ue“ gleich.</summary>
    internal static string Fold(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant().Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal).Replace("ü", "ue", StringComparison.Ordinal).Replace("ß", "ss", StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c)) b.Append(c); else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && b.Length > 0 && b[^1] != ' ') b.Append(' ');
        return b.ToString().Trim();
    }

    [GeneratedRegex(@"(?<![\p{L}\d])(?:(?<c>\p{L}{1,2})[- ])?(?<z>\d{3} ?\d{2}|\d{4,6})(?!\d)")]
    private static partial Regex Zips();

    /// <summary>Alles in einem Text, was eine Postleitzahl sein kann, mit dem Länderkürzel davor, wenn dort eines steht.</summary>
    internal static IEnumerable<(string Zip, string? Country)> Candidates(string text)
        => Zips().Matches(text).Select(m => (Key(m.Groups["z"].Value), GeoCountries.Code(m.Groups["c"].Value)));

    /// <param name="text">Die ganze Adresse. Steht der Ort neben der Postleitzahl, zählt die Zahl sicher.</param>
    /// <param name="sure">Das Land steht fest, dann reicht die Zahl allein.</param>
    public GeoPoint? ByZip(string zip, string text, bool sure)
    {
        var found = _byZip[zip].ToList();
        if (found.Count == 0) return null;
        var address = " " + Fold(text) + " ";
        var named = found.Where(r => address.Contains(" " + Fold(r.Place) + " ", StringComparison.Ordinal)).ToList();
        if (named.Count == 0 && !sure) return null;
        var use = named.Count > 0 ? named : found;
        // Eine Zahl kann für mehrere Orte stehen. Ihre Mitte liegt nah genug.
        return new(Math.Round(use.Average(r => r.Lat), 4), Math.Round(use.Average(r => r.Lon), 4), use[0].Place, country, "address");
    }

    /// <summary>Mitte aller Postleitzahlen eines Orts, wenn die Adresse nur seinen Namen nennt.</summary>
    public GeoPoint? ByName(string place)
    {
        if (Fold(place) is not { Length: > 1 } name) return null;
        var found = rows.Where(r => Fold(r.Place) == name).ToList();
        if (found.Count == 0) return null;
        // Neustadt gibt es oft. Dann lieber kein Ort als der falsche.
        if (found.Max(r => r.Lat) - found.Min(r => r.Lat) > 0.6 || found.Max(r => r.Lon) - found.Min(r => r.Lon) > 0.9) return null;
        return new(Math.Round(found.Average(r => r.Lat), 4), Math.Round(found.Average(r => r.Lon), 4), found[0].Place, country, "address");
    }

    /// <summary>Für die Suche: Die Zahl fängt so an, oder jedes Wort steht im Ort oder in der Region.</summary>
    public IEnumerable<PostalRow> Search(string query)
    {
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var zip = words.FirstOrDefault(w => char.IsDigit(w[0]));
        var rest = words.Where(w => w != zip).ToArray();
        return rows.Where(r => (zip is null || Key(r.Zip).StartsWith(zip, StringComparison.OrdinalIgnoreCase)) && (rest.Length == 0 || Fold(r.Place) is var p && rest.All(w => p.Contains(w, StringComparison.Ordinal))))
            .OrderBy(r => zip is null && !Fold(r.Place).StartsWith(rest[0], StringComparison.Ordinal)).ThenBy(r => r.Place.Length).ThenBy(r => r.Zip, StringComparer.Ordinal);
    }

    public (PostalRow Row, double Km)? Near(double lat, double lon)
    {
        if (rows.Length == 0) return null;
        var best = rows.MinBy(r => Rough(r.Lat, r.Lon, lat, lon));
        return (best, Km(best.Lat, best.Lon, lat, lon));
    }

    private static double Rough(double a, double b, double lat, double lon) { var x = (b - lon) * Math.Cos(lat * Math.PI / 180); return (a - lat) * (a - lat) + x * x; }
    public static double Km(double aLat, double aLon, double bLat, double bLon)
    {
        static double Rad(double d) => d * Math.PI / 180;
        var h = Math.Pow(Math.Sin(Rad(bLat - aLat) / 2), 2) + Math.Cos(Rad(aLat)) * Math.Cos(Rad(bLat)) * Math.Pow(Math.Sin(Rad(bLon - aLon) / 2), 2);
        return 12742 * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }
}
