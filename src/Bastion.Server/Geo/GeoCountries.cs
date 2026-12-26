using System.Collections.Concurrent;
using System.Globalization;

namespace Bastion.Server.Geo;

/// <summary>Länder nach ihrem Kürzel (ISO 3166). Gespeichert wird der deutsche Name, angezeigt der in der eingestellten Sprache.</summary>
public static class GeoCountries
{
    /// <param name="Value">Deutscher Name, so steht er in der Datenbank.</param>
    public sealed record Choice(string Code, string Value, string Text);

    public const string Default = "Deutschland";

    // Alle Einträge aus ISO 3166-1, dazu der Kosovo.
    private static readonly string[] All = ("AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ "
        + "DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ "
        + "LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW "
        + "SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS XK YE YT ZA ZM ZW").Split(' ');

    private static readonly Dictionary<string, string> Codes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> Spoken = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, IReadOnlyList<Choice>> Choices = new(StringComparer.OrdinalIgnoreCase);

    static GeoCountries()
    {
        foreach (var locale in new[] { "de-DE", "en-US" }) foreach (var (code, name) in In(locale)) { Codes.TryAdd(code, code); Codes.TryAdd(name, code); }
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            RegionInfo region;
            try { region = new RegionInfo(culture.Name); }
            catch (ArgumentException) { continue; }
            if (region.TwoLetterISORegionName is not { Length: 2 } code || !In("de-DE").ContainsKey(code)) continue;
            foreach (var name in new[] { region.ThreeLetterISORegionName, region.DisplayName, region.EnglishName, region.NativeName }) if (name.Length > 1) Codes.TryAdd(name, code);
        }
        // Autokennzeichen vor der Postleitzahl: „D-30159“, „A-1010“.
        foreach (var (sign, code) in new[] { ("D", "DE"), ("A", "AT"), ("F", "FR"), ("I", "IT"), ("L", "LU"), ("FL", "LI"), ("BRD", "DE"), ("England", "GB"), ("Holland", "NL"), ("USA", "US"), ("UK", "GB") }) Codes.TryAdd(sign, code);
    }

    /// <summary>Kürzel und Name in einer Sprache.</summary>
    private static Dictionary<string, string> In(string locale) => Spoken.GetOrAdd(locale, static locale =>
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(locale);
            return All.ToDictionary(c => c, NameNow, StringComparer.OrdinalIgnoreCase);
        }
        catch (CultureNotFoundException) { return All.ToDictionary(c => c, c => c, StringComparer.OrdinalIgnoreCase); }
        finally { CultureInfo.CurrentUICulture = before; }
    });

    /// <summary>.NET nennt Länder nur in ihrer eigenen Sprache, Kulturen dagegen in jeder: „Unbekannte Sprache (Dänemark)“.</summary>
    private static string NameNow(string code)
    {
        var text = new CultureInfo("und-" + code).DisplayName;
        var (from, to) = (text.IndexOf('('), text.LastIndexOf(')'));
        return from >= 0 && to > from + 1 ? text[(from + 1)..to].Replace('[', '(').Replace(']', ')') : code;
    }

    public static string Name(string? code) => code is { Length: 2 } ? In("de-DE").GetValueOrDefault(code, code) : "";
    /// <summary>Ist das ein Kürzel aus der Liste?</summary>
    public static bool Known(string code) => In("de-DE").ContainsKey(code);
    /// <summary>„Deutschland“, „Germany“, „DEU“, „D“ → „DE“.</summary>
    public static string? Code(string? text) => text?.Trim() is { Length: > 0 } t ? Codes.GetValueOrDefault(t) : null;

    /// <summary>Eingegebenes Land so, wie es gespeichert wird. Was kein bekanntes Land ist, bleibt, wie es war.</summary>
    public static string Clean(string? text) => Code(text) is { } code ? Name(code) : Customers.Validation.Clean(text, 100);
    /// <summary>Gespeichertes Land in der Sprache des Benutzers.</summary>
    public static string Local(string? text) => Code(text) is { } code ? In(Languages.Texts.Current.Language.Locale)[code] : text ?? "";

    /// <summary>Alle Länder für eine Auswahlliste in der Sprache des Benutzers.</summary>
    public static IReadOnlyList<Choice> List() => Choices.GetOrAdd(Languages.Texts.Current.Language.Locale, static locale =>
        [.. In(locale).Select(c => new Choice(c.Key, Name(c.Key), c.Value)).OrderBy(c => c.Text, StringComparer.Create(CultureInfo.GetCultureInfo(locale), true))]);
}
