using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bastion.Server.Community;

/// <summary>Eine Kategorie der Community.</summary>
/// <param name="Aliases">Andere Namen dafür.</param>
/// <param name="Words">Klein geschriebene Wortanfänge, an denen Bastion sie erkennt.</param>
public sealed record CommunityCategory(string Key, string De, string En, IReadOnlyList<string> Aliases, IReadOnlyList<string> Words)
{
    internal IEnumerable<string> Names => [Key, De, En, .. Aliases];
}

/// <summary>
/// Kategorien der Skripte in der Community (ab 0.112.0). Liste und Punkte sind dieselben wie im Repository der Community (check/community.mjs).
/// Die eigenen Kategorien der Bibliothek bleiben davon unberührt und gehen nicht mit hinaus.
/// </summary>
public static class CommunityCategories
{
    public static readonly IReadOnlyList<CommunityCategory> All = Load();
    /// <summary>Ab so vielen Punkten schlägt Bastion eine Kategorie vor, und mit so viel Abstand fragt es bei einer anderen nach.</summary>
    private const int Clear = 3;

    private static readonly IReadOnlyList<(string Key, IReadOnlyList<Regex> Words)> Marks = [.. All.Select(c => (c.Key, (IReadOnlyList<Regex>)[.. c.Words.Select(w => new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(w), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)))]))];
    private const int MaxText = 200_000;

    private sealed record File(List<CommunityCategory> Categories);
    private static List<CommunityCategory> Load()
    {
        using var stream = typeof(CommunityCategories).Assembly.GetManifestResourceStream("Bastion.Server.Community.categories.json")!;
        return JsonSerializer.Deserialize<File>(stream, JsonSerializerOptions.Web)!.Categories;
    }

    /// <summary>Schlüssel zu einem Schlüssel oder Namen, leer = gibt es hier nicht.</summary>
    public static string Find(string? text) => text?.Trim() is { Length: > 0 } t ? All.FirstOrDefault(c => c.Names.Contains(t, StringComparer.OrdinalIgnoreCase))?.Key ?? "" : "";
    public static string NameOf(string? key) => All.FirstOrDefault(c => c.Key == key)?.De ?? "";

    /// <summary>Punkte je Kategorie: Im Namen zählt ein Wort 3, in Beschreibung und Tags 2, im Inhalt 1.</summary>
    private static Dictionary<string, int> Points(string name, string about, IEnumerable<string> tags, string content)
    {
        var fields = new[] { (Text: name.ToLowerInvariant(), Worth: 3), (Text: (about + "\n" + string.Join('\n', tags)).ToLowerInvariant(), Worth: 2), (Text: content.ToLowerInvariant(), Worth: 1) };
        return Marks.ToDictionary(c => c.Key, c => fields.Sum(f => c.Words.Count(w => w.IsMatch(f.Text)) * f.Worth));
    }

    /// <summary>Was am besten passt, leer = nicht eindeutig.</summary>
    public static string Guess(string name, string about, IEnumerable<string> tags, string content) => Best(Points(name, about, tags, content));
    private static string Best(Dictionary<string, int> points)
    {
        var top = points.OrderByDescending(p => p.Value).Take(2).ToList();
        return top.Count > 0 && top[0].Value >= Clear && (top.Count == 1 || top[1].Value < top[0].Value) ? top[0].Key : "";
    }

    /// <summary>Die Kategorie, nach der ein Eintrag deutlich eher aussieht als nach der gewählten. Leer = die Wahl passt.</summary>
    public static string Doubt(string chosen, string name, string about, IEnumerable<string> tags, string content)
    {
        var points = Points(name, about, tags, content);
        var best = Best(points);
        return best.Length > 0 && chosen.Length > 0 && best != chosen && points[best] - points.GetValueOrDefault(chosen) >= Clear ? best : "";
    }

    /// <summary>Das Skript selbst, in dem Bastion nach den Wörtern sucht.</summary>
    public static string TextOf(JsonObject content) => content["definition"] is JsonObject d && d["script"] is JsonValue v && v.TryGetValue<string>(out var text) ? text.Length > MaxText ? text[..MaxText] : text : "";

    public static IEnumerable<object> Listed() => All.Select(c => new { c.Key, label = c.De });
}
