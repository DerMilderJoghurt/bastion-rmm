using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Infrastructure;

/// <summary>Stellt Software, Dienste und Einstellungen zweier Geräte gegenüber (ab 0.78.0), nur aus dem gespeicherten Inventar.</summary>
public static partial class DeviceCompare
{
    /// <param name="Group">Überschrift, zu der die Zeile gehört, bei Software der Hersteller.</param>
    /// <param name="Fact">Bezeichnung einer Angabe, null bei Programmen und Diensten, dort steht der Name in <paramref name="Entry"/>.</param>
    /// <param name="A">Angaben zum ersten Gerät, je Zeile eine. null = das Gerät hat den Eintrag nicht.</param>
    /// <param name="Own">Kennung des einzelnen Geräts wie Seriennummer oder MAC-Adresse. Sie ist immer verschieden und deshalb kein Unterschied.</param>
    public sealed record Row(string Group, string? Fact, [property: AsIs] string? Entry, string? A, string? B, bool Own = false)
    {
        public bool Same => Own || string.Equals(A, B, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Bereiche mit einer Zeile je Gerät: Jede Spalte wird eine Angabe.</summary>
    private static readonly string[] Single = ["secureboot", "win11", "power", "time"];
    /// <summary>Bereiche mit Einträgen: Verglichen wird, was zu demselben Namen eingestellt ist.</summary>
    private static readonly string[] Lists = ["hardening", "audit", "defender", "macsecurity", "macprofiles", "defaults", "vpn", "wifi", "policies"];
    /// <summary>Spalten, die sich ständig ändern oder nur eine Erklärung sind.</summary>
    private static readonly HashSet<string> Skipped = ["title", "kind", "note", "ident", "last", "path", "account", "wanted", "sid", "id", "content", "installed", "origin"];

    public static readonly IReadOnlyList<SystemArea> Areas = [.. Single.Concat(Lists).Select(k => SystemAreas.All.First(a => a.Key == k))];

    public static IReadOnlyList<Row> Software(string? a, string? b)
        => Pair(Programs(a), Programs(b), (name, x, y) => new Row((x ?? y)!.Value.Publisher, null, name, x?.Text, y?.Text));

    private static Dictionary<string, (string Name, string Publisher, string Text)> Programs(string? json)
        => (Json<List<SoftwareDto>>(json) ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Name)).GroupBy(s => ProgramKey(s.Name, s.Version), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (g.Key, g.Select(s => s.Publisher?.Trim()).FirstOrDefault(p => p is { Length: > 0 }) ?? "",
                string.Join('\n', g.Select(s => s.Version is { Length: > 0 } v ? v.Trim() : "Vorhanden").Distinct().Order(StringComparer.OrdinalIgnoreCase))), StringComparer.OrdinalIgnoreCase);

    /// <summary>Viele Programme tragen ihre Version im Namen. Ohne sie steht dasselbe Programm auf beiden Seiten in einer Zeile.</summary>
    internal static string ProgramKey(string name, string? version)
    {
        name = name.Trim();
        if (version?.Trim() is not { Length: > 2 } v) return name;
        var at = name.IndexOf(v, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return name;
        var rest = VersionWord().Replace(name[..at], "") + name[(at + v.Length)..];
        rest = Gaps().Replace(rest.Replace("()", ""), " ").Trim(' ', '-', '–', ',');
        return rest.Length > 1 ? rest : name;
    }

    public static IReadOnlyList<Row> Services(string? a, string? b)
        => Pair(ServiceList(a), ServiceList(b), (_, x, y) => new Row((x ?? y)!.Value.Name, null, (x ?? y)!.Value.Display, x?.Text, y?.Text));

    private static Dictionary<string, (string Name, string Display, string Text)> ServiceList(string? json)
        => (Json<List<ServiceDto>>(json) ?? []).Where(s => !string.IsNullOrWhiteSpace(s.Name)).Select(s =>
        {
            // Dienste je Anmeldung heißen „Name_1a2b3“, auf jedem Gerät mit anderer Endung.
            var tail = SessionTail().Match(s.Name).Value;
            string Cut(string text) => tail.Length > 0 && text.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && text.Length > tail.Length ? text[..^tail.Length] : text;
            return (Name: Cut(s.Name), Display: Cut(string.IsNullOrWhiteSpace(s.DisplayName) ? s.Name : s.DisplayName.Trim()), Text: InfraDetails.StartName(s.StartType) + "\n" + InfraDetails.StatusName(s.Status));
        }).DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Hardware und Betriebssystem.</summary>
    public static IReadOnlyList<Row> Facts(AgentEntity a, AgentEntity b)
    {
        static Dictionary<string, (string Group, string Name, string Text, bool Own)> Of(AgentEntity d)
        {
            var found = new Dictionary<string, (string, string, string, bool)>(StringComparer.OrdinalIgnoreCase);
            foreach (var block in InfraDetails.Of("hardware", d, null, null, null))
                foreach (var fact in block.Facts) found.TryAdd(block.Title + "\n" + fact.Name, (block.Title, fact.Name, Lasting().Replace(fact.Value, ""), fact.Mono));
            if (d.Domain is { Length: > 0 }) found.TryAdd("domain", ("Betriebssystem", "Domäne", d.Domain, false));
            if (Assignments.ZoneNames.Of(d.TimeZone) is { } zone) found.TryAdd("zone", ("Betriebssystem", "Zeitzone", zone, false));
            if (d.AgentVersion is { Length: > 0 }) found.TryAdd("agent", ("Betriebssystem", "Bastion-Agent", d.AgentVersion, false));
            return found;
        }
        return Pair(Of(a), Of(b), (_, x, y) => new Row((x ?? y)!.Value.Group, (x ?? y)!.Value.Name, null, x?.Text, y?.Text, (x ?? y)!.Value.Own));
    }

    /// <summary>Ein Bereich aus dem Reiter „System“. Ohne Stand auf einer Seite gibt es nichts zu vergleichen, dann bleibt er weg.</summary>
    public static IReadOnlyList<Row> Area(SystemArea area, string? a, string? b)
    {
        if (a is null || b is null) return [];
        return Single.Contains(area.Key)
            ? Pair(Columns(area, a), Columns(area, b), (name, x, y) => new Row(area.Title, name, null, x, y))
            : Pair(Entries(area, a), Entries(area, b), (_, x, y) => new Row(area.Title, (x ?? y)!.Value.Name, null, x?.Text, y?.Text));
    }

    private static Dictionary<string, string> Columns(SystemArea area, string json)
    {
        var row = AreaRows.Read(json).FirstOrDefault() ?? [];
        return area.Columns.Where(c => c.Type is not ("hidden" or "date" or "day") && !(c.Key is "note" or "step" || area.Key == "time" && c.Key == "state")).Select(c => (c.Title, Value: Text(c, row.GetValueOrDefault(c.Key))))
            .Where(c => c.Value is not null).DistinctBy(c => c.Title).ToDictionary(c => c.Title, c => c.Value!, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, (string Name, string Text)> Entries(SystemArea area, string json)
    {
        var columns = area.Columns.Where(c => c.Type is not ("hidden" or "date" or "day") && !c.Detail && !Skipped.Contains(c.Key)).ToList();
        return AreaRows.Read(json).Where(r => r.GetValueOrDefault("title") is string { Length: > 0 }).GroupBy(r => $"{r.GetValueOrDefault("kind")}\n{r["title"]}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => ((string)g.First()["title"], string.Join('\n', g.SelectMany(r => columns.Select(c => Text(c, r.GetValueOrDefault(c.Key)))).OfType<string>().Distinct()) is { Length: > 0 } text ? text : "Vorhanden"),
                StringComparer.OrdinalIgnoreCase);
    }

    private static string? Text(AreaColumn column, object? value) => value switch
    {
        null or "" => null,
        long n when column.Type == "bytes" => InfraDetails.Bytes(n),
        long n => n.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private static List<Row> Pair<T>(Dictionary<string, T> a, Dictionary<string, T> b, Func<string, T?, T?, Row> make) where T : struct
        => [.. a.Keys.Concat(b.Keys.Where(k => !a.ContainsKey(k))).Select(k => make(k, a.TryGetValue(k, out var x) ? x : null, b.TryGetValue(k, out var y) ? y : null))];

    private static List<Row> Pair(Dictionary<string, string> a, Dictionary<string, string> b, Func<string, string?, string?, Row> make)
        => [.. a.Keys.Concat(b.Keys.Where(k => !a.ContainsKey(k))).Select(k => make(k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)))];

    private static T? Json<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    /// <summary>Freier Platz und die Seriennummer des Bildschirms sind auf jedem Gerät anders.</summary>
    [GeneratedRegex(@" · (?:[\d.,]+ [MGT]B frei|Seriennummer .+)(?= · |$)")]
    private static partial Regex Lasting();
    [GeneratedRegex(@"(?<=.)_[0-9a-fA-F]{4,8}$")]
    private static partial Regex SessionTail();
    [GeneratedRegex(@"\b(version|v)\.?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionWord();
    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Gaps();
}
