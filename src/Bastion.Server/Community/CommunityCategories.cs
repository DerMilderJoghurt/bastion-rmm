using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;

namespace Bastion.Server.Community;

/// <summary>Eine Kategorie der Community.</summary>
/// <param name="Key">Bleibt beim Umbenennen gleich.</param>
/// <param name="En">Englischer Name, leer bei den meisten, die Benutzer angelegt haben.</param>
/// <param name="Aliases">Andere und frühere Namen, auch Schlüssel von Zusammengelegtem.</param>
/// <param name="Words">Klein geschriebene Wortanfänge, an denen Bastion sie erkennt.</param>
public sealed record CommunityCategory(string Key, string Name, string En = "", IReadOnlyList<string>? Aliases = null, IReadOnlyList<string>? Words = null)
{
    internal IEnumerable<string> Names => new[] { Key, Name, En }.Concat(Aliases ?? []).Where(n => n.Length > 0);
    public string Shown(bool german) => german || En.Length == 0 ? Name : En;
}

/// <summary>
/// Kategorien der Skripte in der Community. Die Liste liegt im Repository der Community (categories.json) und wächst dort: Wer beim Teilen einen neuen Namen einträgt, legt damit eine an.
/// Die eigenen Kategorien der Bibliothek bleiben davon unberührt und gehen nicht mit hinaus.
/// </summary>
public sealed partial class CommunityCategories
{
    public const string Key = "community.categories";
    public const int Max = 300, MaxName = 40;
    /// <summary>Ab so vielen Punkten schlägt Bastion eine Kategorie vor, und mit so viel Abstand fragt es bei einer anderen nach.</summary>
    private const int Clear = 3;
    private const int MaxText = 200_000;

    private readonly Lazy<IReadOnlyList<(string Key, IReadOnlyList<Regex> Words)>> _marks;
    public IReadOnlyList<CommunityCategory> All { get; }

    public CommunityCategories(IReadOnlyList<CommunityCategory> all)
    {
        All = all;
        _marks = new(() => [.. All.Select(c => (c.Key, (IReadOnlyList<Regex>)[.. (c.Words ?? []).Select(w => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(w), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)))]))]);
    }

    /// <summary>Liest die Liste. Die Namen haben Fremde geschrieben, was nicht passt, fällt weg.</summary>
    public static CommunityCategories Read(string? json)
    {
        List<CommunityCategory> list;
        try { list = CommunityLists.Read<CommunityCategory>(json, "categories"); }
        catch (JsonException) { list = []; }
        return new([.. list.Where(c => c.Key is not null && KeyPattern().IsMatch(c.Key) && CleanName(c.Name) is not null).DistinctBy(c => c.Key).Take(Max).Select(c => c with
        {
            Name = CleanName(c.Name)!, En = CleanName(c.En) ?? "", Aliases = [.. (c.Aliases ?? []).Select(a => ShareEntry.Line(a, 60)).Where(a => a.Length > 0).Take(100)],
            Words = [.. (c.Words ?? []).Select(w => ShareEntry.Line(w, 40).ToLowerInvariant()).Where(w => w.Length > 1).Distinct().Take(60)],
        })]);
    }
    public string Write() => JsonSerializer.Serialize(All, JsonSerializerOptions.Web);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,59}$")] private static partial Regex KeyPattern();
    [GeneratedRegex(@"^(?=.*\p{L})[\p{L}\p{M}\p{N} \-_&+./()]{2,40}$")] private static partial Regex NamePattern();
    [GeneratedRegex(@"\s+")] private static partial Regex Gaps();

    /// <summary>Name für eine Kategorie, null = geht nicht. Dieselbe Regel prüft im Repository.</summary>
    public static string? CleanName(string? text) => Gaps().Replace(text ?? "", " ").Trim() is var t && NamePattern().IsMatch(t) ? t : null;

    /// <summary>Kategorie zu einem Schlüssel oder Namen.</summary>
    public CommunityCategory? Match(string? text) => Gaps().Replace(text ?? "", " ").Trim() is { Length: > 0 } t ? All.FirstOrDefault(c => c.Key == t) ?? All.FirstOrDefault(c => c.Names.Contains(t, StringComparer.OrdinalIgnoreCase)) : null;
    /// <summary>Schlüssel zu einem Schlüssel oder Namen, leer = gibt es noch nicht.</summary>
    public string Find(string? text) => Match(text)?.Key ?? "";
    public string NameOf(string? key) => Match(key)?.Shown(Texts.Current.Language.IsGerman) ?? "";

    /// <summary>Was jemand beim Teilen gewählt hat: der Schlüssel einer vorhandenen, sonst der Name einer neuen, leer = keine.</summary>
    /// <exception cref="ShareException">Der Name geht nicht.</exception>
    public string Choose(string? text) => string.IsNullOrWhiteSpace(text) ? "" : Match(text)?.Key ?? CleanName(text) ?? throw new ShareException("Der Name der Kategorie braucht 2 bis 40 Zeichen. Erlaubt sind Buchstaben, Ziffern, Leerzeichen und - _ & + . / ( ).");

    /// <summary>Punkte je Kategorie: Im Namen zählt ein Wort 3, in Beschreibung und Tags 2, im Inhalt 1.</summary>
    private Dictionary<string, int> Points(string name, string about, IEnumerable<string> tags, string content)
    {
        var fields = new[] { (Text: name.ToLowerInvariant(), Worth: 3), (Text: (about + "\n" + string.Join('\n', tags)).ToLowerInvariant(), Worth: 2), (Text: content.ToLowerInvariant(), Worth: 1) };
        return _marks.Value.ToDictionary(c => c.Key, c => fields.Sum(f => c.Words.Count(w => w.IsMatch(f.Text)) * f.Worth));
    }

    /// <summary>Was am besten passt, leer = nicht eindeutig.</summary>
    public string Guess(string name, string about, IEnumerable<string> tags, string content) => Best(Points(name, about, tags, content));
    private static string Best(Dictionary<string, int> points)
    {
        var top = points.OrderByDescending(p => p.Value).Take(2).ToList();
        return top.Count > 0 && top[0].Value >= Clear && (top.Count == 1 || top[1].Value < top[0].Value) ? top[0].Key : "";
    }

    /// <summary>Die Kategorie, nach der ein Eintrag deutlich eher aussieht als nach der gewählten. Leer = die Wahl passt oder es ist eine neue.</summary>
    public string Doubt(string chosen, string name, string about, IEnumerable<string> tags, string content)
    {
        var points = Points(name, about, tags, content);
        var best = Best(points);
        return best.Length > 0 && points.TryGetValue(chosen, out var own) && best != chosen && points[best] - own >= Clear ? best : "";
    }

    /// <summary>Das Skript selbst, in dem Bastion nach den Wörtern sucht.</summary>
    public static string TextOf(JsonObject content) => content["definition"] is JsonObject d && d["script"] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Length > MaxText ? text[..MaxText] : text : "";
}
