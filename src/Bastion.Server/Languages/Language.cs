using System.Collections.Concurrent;
using System.Collections.Frozen;

namespace Bastion.Server.Languages;

/// <summary>
/// Eine Sprache der Weboberfläche (ab 0.73.0). Im Programm stehen alle Texte auf Deutsch, der deutsche Text ist zugleich der Schlüssel in der Sprachdatei.
/// Fehlt dort einer, bleibt er deutsch.
/// </summary>
public sealed class Language
{
    public const string GermanCode = "de";
    /// <summary>Mehr Einträge merkt sich eine Sprache nicht, damit fremde Texte den Speicher nicht füllen.</summary>
    private const int MaxCached = 60_000;

    public static readonly Language German = new(GermanCode, "Deutsch", "de-DE", new Dictionary<string, string>());

    public string Code { get; }
    /// <summary>Name in der Sprache selbst.</summary>
    public string Name { get; }
    /// <summary>Kennung für Zahlen, Wochentage und die Sortierung im Browser, z. B. „en-GB“.</summary>
    public string Locale { get; }
    /// <summary>Zeichen vor den Nachkommastellen.</summary>
    public string Comma => System.Globalization.CultureInfo.GetCultureInfo(Locale).NumberFormat.NumberDecimalSeparator;
    public FrozenDictionary<string, string> Entries { get; }
    public bool IsGerman => Code == GermanCode;
    /// <summary>Ändert sich mit jedem Text, für die Adressen der Skripte.</summary>
    public string Stamp { get; }

    private readonly Lazy<TextPatterns> _patterns;
    private readonly ConcurrentDictionary<string, string> _spoken = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string, HtmlTexts.State), (string, HtmlTexts.State)> _html = new();
    private readonly ConcurrentDictionary<string, string> _scripts = new(StringComparer.Ordinal);

    public Language(string code, string name, string locale, IReadOnlyDictionary<string, string> texts)
    {
        (Code, Name, Locale) = (code, name, locale);
        // „SQL Server“ heißt überall so. Fehlt es hier, macht ein Muster wie „{0} Server“ daraus „SQL servers“.
        Entries = texts.Where(t => t.Value.Length > 0 && (t.Value != t.Key || t.Key.Contains(' ') && !t.Key.Contains('{'))).ToFrozenDictionary(StringComparer.Ordinal);
        _patterns = new(() => new TextPatterns(Entries));
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var (key, value) in Entries.OrderBy(e => e.Key, StringComparer.Ordinal)) hash.AppendData(System.Text.Encoding.UTF8.GetBytes(key + "\0" + value + "\0"));
        Stamp = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }

    /// <summary>Ein fester Text aus dem Programm.</summary>
    public string? Find(string text) => Entries.GetValueOrDefault(text);

    /// <summary>Dasselbe für Quelltext von Seiten, dort steht „&amp;amp;“ für „&amp;“.</summary>
    private string? FindHtml(string text) => Find(text) ?? (text.Contains("&amp;", StringComparison.Ordinal) ? Find(text.Replace("&amp;", "&", StringComparison.Ordinal))?.Replace("&", "&amp;", StringComparison.Ordinal) : null);

    /// <summary>Trennt mehrere Meldungen in einem Text.</summary>
    public const string Joint = " · ";

    /// <summary>Ein zusammengesetzter Text, wie ihn der Server oder ein Agent geschrieben hat. Namen, Zahlen und Zeiten darin bleiben.</summary>
    public string Say(string text)
    {
        if (IsGerman || text.Length is 0 or > 8000) return text;
        if (_spoken.TryGetValue(text, out var known)) return known;
        var result = HtmlTexts.Swap(text, t => _patterns.Value.Find(t));
        // Manche Checks melden mehrere Dinge in einem Text.
        if (result == text && text.Contains(Joint, StringComparison.Ordinal)) result = string.Join(Joint, text.Split(Joint).Select(Say));
        if (_spoken.Count < MaxCached) _spoken.TryAdd(text, result);
        return result;
    }

    /// <summary>Ein festes Stück HTML aus einer Seite.</summary>
    public string Html(string html, ref HtmlTexts.State state)
    {
        if (IsGerman) return html;
        var key = (html, state);
        if (!_html.TryGetValue(key, out var done))
        {
            done = HtmlTexts.Replace(html, state, FindHtml, (script, open) => ScriptTexts.Replace(script, open, Find));
            _html.TryAdd(key, done);
        }
        state = done.Item2;
        return done.Item1;
    }

    /// <summary>Eine Skriptdatei in dieser Sprache.</summary>
    public string Script(string key, Func<string> source) => _scripts.GetOrAdd(key, _ => ScriptTexts.Replace(source(), Find));
}
