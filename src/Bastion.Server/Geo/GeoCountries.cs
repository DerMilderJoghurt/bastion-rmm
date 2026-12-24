using System.Globalization;

namespace Bastion.Server.Geo;

/// <summary>Länder nach ihrem Kürzel (ISO 3166), mit deutschem Namen.</summary>
public static class GeoCountries
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase);

    static GeoCountries()
    {
        var ui = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
            {
                RegionInfo region;
                try { region = new RegionInfo(culture.Name); }
                catch (ArgumentException) { continue; }
                if (region.TwoLetterISORegionName is not { Length: 2 } code || !char.IsAsciiLetterUpper(code[0])) continue;
                Names.TryAdd(code, region.DisplayName);
                foreach (var name in new[] { code, region.ThreeLetterISORegionName, region.DisplayName, region.EnglishName, region.NativeName }) if (name.Length > 1) Codes.TryAdd(name, code);
            }
        }
        finally { CultureInfo.CurrentUICulture = ui; }
        // Autokennzeichen vor der Postleitzahl: „D-30159“, „A-1010“.
        foreach (var (sign, code) in new[] { ("D", "DE"), ("A", "AT"), ("F", "FR"), ("I", "IT"), ("L", "LU"), ("FL", "LI"), ("BRD", "DE"), ("England", "GB"), ("Holland", "NL"), ("USA", "US"), ("UK", "GB") }) Codes[sign] = code;
    }

    public static string Name(string? code) => code is { Length: 2 } ? Names.GetValueOrDefault(code, code) : "";
    /// <summary>„Deutschland“, „Germany“, „DEU“, „D“ → „DE“.</summary>
    public static string? Code(string? text) => text?.Trim() is { Length: > 0 } t ? Codes.GetValueOrDefault(t) : null;
}
