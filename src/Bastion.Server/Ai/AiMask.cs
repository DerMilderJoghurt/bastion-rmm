using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Ai;

/// <summary>Namen, die ein Anbieter nicht sehen soll, wenn „Kundendaten verbergen“ an ist: Kunden, Ansprechpartner, Benutzer von Bastion und an den Geräten.</summary>
public sealed partial class AiNames(IServiceScopeFactory scopes, TimeProvider time)
{
    internal const string Customer = "Kunde", Person = "Benutzer";
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    /// <summary>Diese Konten gibt es überall. Sie verraten niemanden, und ohne sie versteht die KI viele Meldungen nicht.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase) { "admin", "administrator", "root", "system", "user", "benutzer", "gast", "guest", "test", "bastion", "support", "service", "default", "kunde", "mail" };
    private readonly SemaphoreSlim _once = new(1, 1);
    private AiNameList _list = AiNameList.Empty;
    private DateTimeOffset _until;

    public async Task<AiNameList> GetAsync(CancellationToken ct)
    {
        if (time.GetUtcNow() < _until) return _list;
        await _once.WaitAsync(ct);
        try
        {
            if (time.GetUtcNow() < _until) return _list;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var customers = await db.Customers.AsNoTracking().Select(c => new { c.Name, c.Matchcode }).ToListAsync(ct);
            var people = (await db.CustomerContacts.AsNoTracking().Select(c => c.Name).ToListAsync(ct))
                .Concat((await db.Users.AsNoTracking().Select(u => new { u.Username, u.DisplayName }).ToListAsync(ct)).SelectMany(u => new[] { u.DisplayName, u.Username }))
                .Concat(await db.Agents.AsNoTracking().Where(a => a.LastUser != null).Select(a => a.LastUser!).Distinct().ToListAsync(ct));
            _list = Build(customers.Select(c => (c.Name, (string?)c.Matchcode)), people);
            _until = time.GetUtcNow() + Fresh;
            return _list;
        }
        finally { _once.Release(); }
    }

    /// <summary>Für jede Schreibweise der Name, den Bastion später wieder einsetzt.</summary>
    internal static AiNameList Build(IEnumerable<(string Name, string? Short)> customers, IEnumerable<string?> people)
    {
        var all = new Dictionary<string, (string Kind, string Name)>(StringComparer.OrdinalIgnoreCase);
        void Add(string? word, string kind, string name)
        {
            word = word?.Trim();
            if (word is not { Length: >= 3 } || Common.Contains(word) || !word.Any(char.IsLetter)) return;
            all.TryAdd(word, (kind, name));
            // So steht der Name in JSON, wenn jemand streng maskiert hat, etwa „M\u0026M“.
            if (JavaScriptEncoder.Default.Encode(word) is var coded && coded != word) all.TryAdd(coded, (kind, name));
        }
        foreach (var (name, brief) in customers)
        {
            var full = name.Trim();
            Add(full, Customer, full);
            Add(brief, Customer, full);
            // „Müller GmbH“ heißt in Texten oft nur „Müller“.
            if (CompanyPattern().Replace(full, "").Trim(' ', ',', '&') is { Length: >= 4 } plain) Add(plain, Customer, full);
        }
        foreach (var one in people)
        {
            var name = one?.Trim() ?? "";
            // „FIRMA\name“ und „name@firma.de“: Es zählt der Teil, der die Person nennt.
            if (name.LastIndexOf('\\') is >= 0 and var slash) name = name[(slash + 1)..];
            if (name.IndexOf('@') is > 0 and var at) name = name[..at];
            Add(name, Person, name);
        }
        return new(all);
    }

    [GeneratedRegex(@"\s+(gmbh|ag|kg|ohg|gbr|ug|se|e\.\s?k\.|e\.\s?v\.|mbh|ltd\.?|inc\.?|co\.?|&|\(haftungsbeschränkt\))(?=\s|,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CompanyPattern();
}

/// <summary>Alle Namen und das Muster, das sie findet.</summary>
public sealed class AiNameList
{
    public static readonly AiNameList Empty = new(new Dictionary<string, (string, string)>());
    private readonly IReadOnlyDictionary<string, (string Kind, string Name)> _words;
    private readonly Regex? _find;

    internal AiNameList(IReadOnlyDictionary<string, (string Kind, string Name)> words)
    {
        _words = words;
        // In JSON klebt „\n“ vor dem nächsten Wort, deshalb zählt auch das als Anfang.
        if (words.Count > 0) _find = new($@"(?:(?<![\p{{L}}\p{{N}}])|(?<=\\[nrt]))(?:{string.Join('|', words.Keys.OrderByDescending(w => w.Length).Select(Regex.Escape))})(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal string Replace(string text, Func<string, string, string> place) => _find is null ? text : _find.Replace(text, m => _words.TryGetValue(m.Value, out var w) ? place(w.Kind, w.Name) : m.Value);
}

/// <summary>
/// „Kundendaten verbergen“ (ab 0.113.0): ersetzt Namen, IP- und E-Mail-Adressen durch Platzhalter, bevor etwas an den Anbieter geht, und setzt in seiner Antwort die echten Werte wieder ein.
/// In einem Chat steht ein Platzhalter immer für denselben Wert. Was Bastion nicht kennt, etwa Namen in Protokollen, bleibt stehen, Bilder und PDF-Dateien auch.
/// </summary>
public sealed partial class AiMask
{
    private const string Mail = "Mail", Address = "IP";
    /// <summary>So lang kann ein Platzhalter höchstens sein. Nur so viel hält die Anzeige zurück.</summary>
    private const int Longest = 20;
    private readonly AiNameList _names;
    private readonly Dictionary<string, string> _given = new(StringComparer.Ordinal), _real = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _count = [];

    /// <param name="saved">Was <see cref="Save"/> zu diesem Chat geliefert hat.</param>
    public AiMask(AiNameList names, string? saved = null)
    {
        _names = names;
        if (saved is null) return;
        foreach (var (place, real) in JsonSerializer.Deserialize<Dictionary<string, string>>(saved) ?? []) Keep(place, real);
    }

    /// <summary>Seit dem letzten Speichern kam etwas dazu.</summary>
    public bool Changed { get; private set; }
    public string Save() { Changed = false; return JsonSerializer.Serialize(_real); }

    private void Keep(string place, string real)
    {
        var at = place.LastIndexOf('_');
        (_real[place], _given[place[..at] + ":" + real]) = (real, place);
        _count[place[..at]] = Math.Max(_count.GetValueOrDefault(place[..at]), int.Parse(place[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture));
    }

    private string Place(string kind, string real)
    {
        if (_given.TryGetValue(kind + ":" + real, out var place)) return place;
        Keep(place = $"{kind}_{_count.GetValueOrDefault(kind) + 1}", real);
        Changed = true;
        return place;
    }

    public string Hide(string text)
    {
        if (text.Length == 0) return text;
        text = MailPattern().Replace(text, m => Place(Mail, m.Value));
        text = V4Pattern().Replace(text, m => Own(m.Value) ? Place(Address, m.Value) : m.Value);
        text = V6Pattern().Replace(text, m => IPAddress.TryParse(m.Value, out var ip) && !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.IPv6Any) ? Place(Address, m.Value) : m.Value);
        return _names.Replace(text, Place);
    }

    /// <summary>Netzmasken und die Adressen, die jeder Rechner hat, verraten nichts.</summary>
    private static bool Own(string address) => IPAddress.TryParse(address, out var ip) && !IPAddress.IsLoopback(ip) && !address.StartsWith("0.", StringComparison.Ordinal) && !address.StartsWith("255.", StringComparison.Ordinal);

    public string Show(string text) => PlacePattern().Replace(text, m => _real.GetValueOrDefault($"{m.Groups[1].Value}_{m.Groups[2].Value}", m.Value));

    /// <summary>Dasselbe für die Angaben eines Aufrufs. Nur Werte, keine Schlüssel.</summary>
    public JsonNode? Show(JsonNode? node) => Walk(node, Show);
    public JsonNode? Hide(JsonNode? node) => Walk(node, Hide);

    private static JsonNode? Walk(JsonNode? node, Func<string, string> change) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Walk(p.Value, change)))),
        JsonArray a => new JsonArray([.. a.Select(i => Walk(i, change))]),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => JsonValue.Create(change(v.GetValue<string>())),
        _ => node?.DeepClone(),
    };

    public AiMessage Hide(AiMessage m) => m with { Text = Hide(m.Text), Calls = m.Calls is null ? null : [.. m.Calls.Select(c => c with { Args = (JsonObject?)Hide((JsonNode?)c.Args) })] };
    public AiMessage Show(AiMessage m) => m with { Text = Show(m.Text), Calls = m.Calls is null ? null : [.. m.Calls.Select(c => c with { Args = (JsonObject?)Show((JsonNode?)c.Args) })] };

    /// <summary>Setzt die echten Werte schon ein, während die Antwort Stück für Stück kommt. Ein angefangenes Wort wartet auf seinen Rest.</summary>
    public sealed class Flow(AiMask mask, Func<string, Task> said)
    {
        private string _rest = "";

        public async Task AddAsync(string more)
        {
            var text = _rest + more;
            var cut = text.Length;
            while (cut > 0 && (char.IsAsciiLetterOrDigit(text[cut - 1]) || text[cut - 1] is '_' or '\\')) cut--;
            if (text.Length - cut > Longest) cut = text.Length;
            _rest = text[cut..];
            if (cut > 0) await said(mask.Show(text[..cut]));
        }

        public async Task EndAsync() { if (_rest.Length > 0) await said(mask.Show(_rest)); _rest = ""; }
    }

    // Manche Modelle maskieren den Unterstrich in Markdown.
    [GeneratedRegex(@"(?:(?<![\p{L}\p{N}_])|(?<=\\[nrt]))(Kunde|Benutzer|IP|Mail)\\?_(\d{1,6})(?!\d)")]
    private static partial Regex PlacePattern();
    [GeneratedRegex(@"(?<![\p{L}\p{N}._%+-])(?<!\\)[\p{L}\p{N}][\p{L}\p{N}._%+-]*@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex MailPattern();
    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d]|\.\d)")]
    private static partial Regex V4Pattern();
    [GeneratedRegex(@"(?<![\p{L}\p{N}:])(?:[0-9a-f]{1,4}:){1,7}(?::|(?::?[0-9a-f]{1,4})(?::[0-9a-f]{1,4})*)(?![\p{L}\p{N}:])", RegexOptions.IgnoreCase)]
    private static partial Regex V6Pattern();
}
