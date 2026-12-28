using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Bastion.Server.Languages;

/// <summary>Sprache und Schreibweise von Datum und Zeit für die laufende Anfrage (ab 0.73.0).</summary>
public sealed record Speech(Language Language, DateStyle Dates);

/// <summary>Übersetzt, was der Server auf Deutsch zusammensetzt, erst beim Ausgeben. Gespeichert wird immer Deutsch.</summary>
public static partial class Texts
{
    private static readonly AsyncLocal<Speech?> Ambient = new();
    internal static readonly Speech Plain = new(Language.German, DateStyle.German);

    /// <summary>Gilt für alles, was die laufende Anfrage ausgibt. Außerhalb einer Anfrage ist es Deutsch.</summary>
    public static Speech Current { get => Ambient.Value ?? Plain; set => Ambient.Value = value; }

    /// <summary>Tag, auf Wunsch mit Uhrzeit, so wie der Server ihn überall schreibt.</summary>
    [GeneratedRegex(@"(?<![\d.])(?<d>[0-3]\d)\.(?<m>[01]\d)\.(?:(?<y>20\d\d|19\d\d|\d\d)(?!\.?\d))?(?<t>(?<gap>,? | um )(?<h>[0-2]\d):(?<min>[0-5]\d)(?<s>:[0-5]\d)?)?(?![\d])")]
    private static partial Regex Day();

    // Zahlen schreibt der Server deutsch. Versionen wie „10.240“ sehen genauso aus, deshalb zählt nur, wohinter ein Wort, eine Einheit oder nichts mehr kommt. Gleiche Regeln in language.js.
    [GeneratedRegex(@"(?<![\p{L}\d.,/:\-])\d{1,3}(?:\.\d{3}){1,2}(?=,\d+ ?(?:[KMGT]?B\b|%)|\s\p{L}|\s?%)")] private static partial Regex Thousands();
    [GeneratedRegex(@"(?<![\p{L}\d,/:\-])((?:\d{1,3}(?:\u0001\d{3})+|\d+)),(\d{1,3})(?=\s?(?:[KMGT]?i?B|Bytes?|%|[KMG]?Hz|[KMG]bit|[KMG]bit/s|ms|s|V|W|Wh|mWh|°C|h|min|Zoll|inch|inches|dBm)(?![\p{L}\d]))|^(\d{1,3}),(\d)$")] private static partial Regex Decimals();

    private static string Numbers(Language language, string text)
    {
        if (language.IsGerman || !text.Any(char.IsAsciiDigit)) return text;
        var numbers = CultureInfo.GetCultureInfo(language.Locale).NumberFormat;
        var (comma, group) = (numbers.NumberDecimalSeparator, numbers.NumberGroupSeparator);
        if (comma == ",") return text;
        // Erst die Nachkommastellen: Danach steht dort ein Punkt, den die Tausender nicht mehr anfassen dürfen.
        text = Thousands().Replace(text, m => m.Value.Replace(".", "\u0001", StringComparison.Ordinal));
        text = Decimals().Replace(text, m => m.Groups[3].Success ? m.Groups[3].Value + comma + m.Groups[4].Value : m.Groups[1].Value + comma + m.Groups[2].Value);
        return text.Replace("\u0001", group, StringComparison.Ordinal);
    }

    /// <summary>Ein Text aus dem Programm oder von einem Agent. Unbekanntes bleibt, wie es ist.</summary>
    public static string Say(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var now = Current;
        var said = Numbers(now.Language, now.Language.Say(text));
        if (now.Dates == DateStyle.German || !said.Contains('.', StringComparison.Ordinal)) return said;
        return Day().Replace(said, m => now.Dates.Write(m.Groups["d"].Value, m.Groups["m"].Value, m.Groups["y"].Value, m.Groups["h"].Value, m.Groups["min"].Value, m.Groups["s"].Value, m.Groups["gap"].Value));
    }

    /// <summary>Eigenschaften, in denen Daten stehen und keine Texte des Programms: Ein Kunde darf „Drucker“ heißen.</summary>
    private static readonly HashSet<string> Data = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "key", "kind", "code", "value", "name", "hostname", "host", "customer", "site", "user", "account", "username", "displayName", "path", "url", "link", "href", "icon", "color", "tag", "version", "publisher", "notes", "comment", "serial", "model",
        "by", "slug", "query", "filter", "display", "data", "output", "sha256", "address", "mac", "ip", "sid", "program", "file", "fileName", "folder", "drive", "product", "owner", "vendor", "manufacturer", "script", "command", "content", "lines", "company", "author", "contact", "email", "json",
        "dn", "upn", "wql", "viaName", "adminName", "departmentName", "netbios", "forest", "tenant",
    };

    private static readonly DefaultJsonTypeInfoResolver Resolver = new() { Modifiers = { Translate } };

    /// <summary>Für JSON an die Weboberfläche.</summary>
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = Resolver };
    /// <summary>Wie <see cref="Web"/>, aber mit den Namen aus dem Programm.</summary>
    public static readonly JsonSerializerOptions Exact = new() { TypeInfoResolver = Resolver };

    /// <summary>Daten für ein Skript auf der Seite, mit übersetzten Texten.</summary>
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, Web);
    public static string JsonExact<T>(T value) => JsonSerializer.Serialize(value, Exact);

    /// <summary>JSON, das ein Agent geschickt hat und das unverändert an die Weboberfläche geht.</summary>
    public static JsonNode? Node(JsonNode? node)
    {
        if (Current.Language.IsGerman && Current.Dates == DateStyle.German) return node;
        if (node is JsonArray list) foreach (var item in list) Node(item);
        if (node is not JsonObject row) return node;
        foreach (var (name, value) in row.ToList())
        {
            if (value is JsonValue text && text.TryGetValue(out string? said)) { if (!Data.Contains(name)) row[name] = Say(said); }
            else Node(value);
        }
        return row;
    }

    public static void Translate(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object) return;
        foreach (var property in type.Properties)
            if (property.PropertyType == typeof(string) && property.Get is { } get && !Data.Contains(property.Name) && property.AttributeProvider?.IsDefined(typeof(AsIsAttribute), true) != true)
                property.Get = o => get(o) is string text ? Say(text) : null;
    }
}

/// <summary>Diese Eigenschaft enthält Daten, die niemand übersetzen soll.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class AsIsAttribute : Attribute;

/// <summary>Schreibweise von Datum und Zeit. Im Browser schreibt sie die passende Kennung, siehe language.js.</summary>
/// <param name="Locale">Kennung, mit der ein Browser genauso schreibt.</param>
public sealed record DateStyle(string Key, string Example, string Locale)
{
    public static readonly DateStyle German = new("de", "31.12.2026, 14:30", "de-DE");
    public static readonly IReadOnlyList<DateStyle> All =
    [
        German,
        new("gb", "31/12/2026, 14:30", "en-GB"),
        new("us", "12/31/2026, 2:30 PM", "en-US"),
        new("iso", "2026-12-31 14:30", "sv-SE"),
    ];

    /// <summary>Ohne eigene Wahl passt sich das Datum der Sprache an.</summary>
    public static DateStyle For(string? key, Language language) => All.FirstOrDefault(d => d.Key == key) ?? (language.IsGerman ? German : All.FirstOrDefault(d => d.Locale == language.Locale) ?? (language.Code == "en" ? All[1] : German));

    internal string Write(string d, string m, string y, string h, string min, string s, string gap)
    {
        var day = Key switch
        {
            "gb" => y.Length > 0 ? $"{d}/{m}/{y}" : $"{d}/{m}",
            "us" => y.Length > 0 ? $"{m}/{d}/{y}" : $"{m}/{d}",
            "iso" => y.Length == 4 ? $"{y}-{m}-{d}" : y.Length > 0 ? $"20{y}-{m}-{d}" : $"{m}-{d}",
            _ => $"{d}.{m}.{y}",
        };
        if (h.Length == 0) return day;
        var hour = int.Parse(h, CultureInfo.InvariantCulture);
        var time = Key == "us" ? $"{(hour % 12 == 0 ? 12 : hour % 12)}:{min}{s} {(hour < 12 ? "AM" : "PM")}" : $"{h}:{min}{s}";
        return day + (Key == "iso" ? " " : gap == " um " ? ", " : gap) + time;
    }
}
