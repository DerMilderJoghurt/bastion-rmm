using System.Text.Json;
using System.Text.Json.Serialization;
using Bastion.Server.Languages;

namespace Bastion.Server.Community;

/// <summary>Eine Fassung eines Eintrags.</summary>
public sealed record CommunityVersion(int Number, DateTimeOffset? At, [property: AsIs] string News, string Hash, string Bastion = "");
/// <summary>„Läuft bei mir“, zusammengezählt je System und Bastion-Version.</summary>
public sealed record CommunityWorks([property: AsIs] string System, string Bastion, int Count);

/// <summary>Eintrag im Verzeichnis der Community oder einer Sammlung.</summary>
/// <param name="Key">Konto und Id, in einer Sammlung der Pfad der Datei.</param>
/// <param name="Hash">Prüfsumme der Datei. Bastion übernimmt nur, was dazu passt.</param>
/// <param name="Sent">Prüfsumme dessen, was eingereicht wurde.</param>
/// <param name="Category">Kategorie, leer = keine. Den Namen kennt <see cref="CommunityCategories"/>.</param>
public sealed record CommunityItem(string Key, Guid Id, string Kind, [property: AsIs] string Name, [property: AsIs] string Description, [property: AsIs] string Vendor, IReadOnlyList<string> Systems, [property: AsIs] IReadOnlyList<string> Tags,
    [property: AsIs] string Author, long AuthorId, int Version, string Hash, string Bastion, [property: AsIs] string News, int Issue, DateTimeOffset? Created, DateTimeOffset? Changed, int Up, IReadOnlyList<CommunityWorks> Works, IReadOnlyList<CommunityVersion> Versions,
    IReadOnlyList<string> Parts, int Reports = 0, string Sent = "", bool Risky = false, string Category = "",
    IReadOnlyList<string>? Risks = null, bool Pinned = false, string Checked = "")
{
    /// <summary>Wann der Betreiber der Community diesen Inhalt geprüft hat, null = nicht. Ändert der Verfasser etwas, ist es wieder ungeprüft.</summary>
    [JsonIgnore] public DateTimeOffset? CheckedUtc => DateTimeOffset.TryParse(Checked, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}

/// <summary>Ankündigung des Betreibers für die Seite „Community“.</summary>
/// <param name="Until">Letzter Tag als JJJJ-MM-TT, leer = ohne Ende.</param>
public sealed record CommunityNotice([property: AsIs] string Text = "", string At = "", string Until = "")
{
    public const string Key = "community.notice";
    public static CommunityNotice Read(string? json)
    {
        try { return JsonSerializer.Deserialize<CommunityNotice>(json ?? "{}", JsonSerializerOptions.Web) is { } n ? new(ShareEntry.Block(n.Text ?? "", 1000), ShareEntry.Line(n.At ?? "", 40), ShareEntry.Line(n.Until ?? "", 10)) : new(); }
        catch (JsonException) { return new(); }
    }
    public bool IsOpen(DateOnly today) => Text.Length > 0 && (Until.Length == 0 || !DateOnly.TryParseExact(Until, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var last) || last >= today);
}

/// <summary>Wunsch oder Fehler, den jemand gemeldet hat.</summary>
/// <param name="State">open, planned oder done. Den Stand ändert nur, wem das Repository gehört.</param>
public sealed record CommunityWish(int Issue, string Kind, [property: AsIs] string Title, [property: AsIs] string Text, string State, int Up, [property: AsIs] string Author, DateTimeOffset? Created, [property: AsIs] string System = "", string Bastion = "")
{
    public const string Wish = "wish", Bug = "bug";
}

/// <summary>Liest die Verzeichnisse. Was darin steht, hat jemand Fremdes geschrieben.</summary>
public static class CommunityLists
{
    public const int Max = 20_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static List<CommunityItem> Items(string? json) => Read<CommunityItem>(json, "entries").Select(Clean).OfType<CommunityItem>().DistinctBy(i => i.Key).Take(Max).ToList();
    public static List<CommunityWish> Wishes(string? json) => Read<CommunityWish>(json, "wishes").Where(w => w.Issue > 0 && !string.IsNullOrWhiteSpace(w.Title)).Select(w => w with
    {
        Kind = w.Kind == CommunityWish.Bug ? CommunityWish.Bug : CommunityWish.Wish, Title = ShareEntry.Line(w.Title, 200), Text = ShareEntry.Block(w.Text, 4000), State = w.State is "planned" or "done" ? w.State : "open", Up = Math.Max(0, w.Up),
        Author = ShareEntry.Line(w.Author, 60), System = ShareEntry.Line(w.System, 60), Bastion = ShareEntry.Line(w.Bastion, 20),
    }).DistinctBy(w => w.Issue).Take(Max).ToList();
    public static string Write<T>(IEnumerable<T> list) => JsonSerializer.Serialize(list, Json);

    internal static List<T> Read<T>(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement : doc.RootElement.TryGetProperty(name, out var inner) && inner.ValueKind == JsonValueKind.Array ? inner : throw new JsonException();
        List<T> list = [];
        foreach (var e in root.EnumerateArray())
        {
            // Ein einzelner Eintrag, den diese Version nicht versteht, hält die anderen nicht auf.
            try { if (e.Deserialize<T>(Json) is { } item) list.Add(item); }
            catch (JsonException) { }
        }
        return list;
    }

    private static CommunityItem? Clean(CommunityItem i)
    {
        if (ShareKinds.Find(i.Kind) is null || i.Id == Guid.Empty || !IsKey(i.Key) || string.IsNullOrWhiteSpace(i.Name) || (i.Hash ?? "").Length != 64) return null;
        return i with
        {
            Name = ShareEntry.Line(i.Name, ShareEntry.MaxName), Description = ShareEntry.Block(i.Description, ShareEntry.MaxDescription), Vendor = ShareEntry.Line(i.Vendor, 60), News = ShareEntry.Block(i.News, ShareEntry.MaxNews), Author = ShareEntry.Line(i.Author, 60),
            Systems = ShareKinds.CleanSystems(i.Systems), Tags = ShareEntry.CleanTags(i.Tags), Bastion = ShareEntry.Line(i.Bastion, 20), Up = Math.Max(0, i.Up), Reports = Math.Max(0, i.Reports), Version = Math.Max(0, i.Version), Sent = i.Sent ?? "", Category = ShareEntry.Line(i.Category, 60),
            Works = [.. (i.Works ?? []).Where(w => w is { Count: > 0 }).Take(50).Select(w => w with { System = ShareEntry.Line(w.System, 60), Bastion = ShareEntry.Line(w.Bastion, 20) })],
            Versions = [.. (i.Versions ?? []).Where(v => v is { Number: > 0, Hash.Length: 64 }).OrderByDescending(v => v.Number).Take(100).Select(v => v with { News = ShareEntry.Block(v.News, ShareEntry.MaxNews), Bastion = ShareEntry.Line(v.Bastion, 20) })],
            Risks = [.. (i.Risks ?? []).Select(r => ShareEntry.Line(r, 200)).Where(r => r.Length > 0).Distinct().Take(20)], Checked = i.Checked ?? "",
            Parts = [.. (i.Parts ?? []).Where(p => ShareKinds.Find(p) is not null).Take(ShareEntry.MaxParts)],
        };
    }

    /// <summary>Ein Schlüssel wird Teil eines Pfads und darf aus dem Ordner nicht hinausführen.</summary>
    public static bool IsKey(string? key) => key is { Length: > 0 and <= 400 } && !key.StartsWith('/') && !key.Any(c => char.IsControl(c) || c is '\\' or '?' or '#') && !key.Split('/').Any(p => p is "" or "." or "..");
}
