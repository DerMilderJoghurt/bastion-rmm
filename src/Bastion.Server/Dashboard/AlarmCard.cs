using System.Text.Json;
using Bastion.Server.Checks;
using Bastion.Server.Recent;

namespace Bastion.Server.Dashboard;

/// <summary>
/// Filter der Karte „Aktuelle Alarme“ im Cockpit (ab 0.76.1), je Benutzer. Er gilt nur für diese Karte. Jede Liste nennt eingeschlossene Werte
/// und mit „!“ davor ausgeschlossene, leer heißt alles, siehe <see cref="Picked"/>.
/// </summary>
public sealed record AlarmCardFilter
{
    public const string FromCheck = "check", FromContact = "contact";
    public static readonly IReadOnlyList<int> Counts = [5, 10, 20];
    private const int MaxValues = 200;

    public IReadOnlyList<string> Kinds { get; init; } = [];
    public IReadOnlyList<string> Customers { get; init; } = [];
    /// <summary>Tags der Kunden.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>bad oder warn</summary>
    public IReadOnlyList<string> Severity { get; init; } = [];
    /// <summary>Ergebnis eines Checks oder ein Gerät, das sich nicht mehr meldet.</summary>
    public IReadOnlyList<string> Source { get; init; } = [];
    /// <summary>Geräte weglassen, die gerade nicht verbunden sind.</summary>
    public bool OnlineOnly { get; init; }
    public int Count { get; init; } = Counts[1];

    public AlarmCardFilter Clean() => new()
    {
        Kinds = Known(Kinds, AlarmBoard.Kinds.Contains), Customers = Known(Customers, v => Guid.TryParse(v, out _)), Tags = Known(Tags, _ => true),
        Severity = Known(Severity, v => v is "bad" or "warn"), Source = Known(Source, v => v is FromCheck or FromContact),
        OnlineOnly = OnlineOnly, Count = Counts.Contains(Count) ? Count : Counts[1],
    };

    private static List<string> Known(IReadOnlyList<string>? values, Func<string, bool> known)
        => [.. (values ?? []).Where(v => v is { Length: > 0 and <= 200 } && !v.Contains('\n') && known(v.StartsWith('!') ? v[1..] : v)).Distinct().Take(MaxValues)];

    /// <summary>So viele Bereiche schränken gerade ein. Die Anzahl der Zeilen zählt nicht mit.</summary>
    public int Active => new[] { Kinds, Customers, Tags, Severity, Source }.Count(l => l.Count > 0) + (OnlineOnly ? 1 : 0);

    public static AlarmCardFilter Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? new() : (JsonSerializer.Deserialize<AlarmCardFilter>(json, JsonSerializerOptions.Web) ?? new()).Clean(); }
        catch (JsonException) { return new(); }
    }

    /// <returns>null, wenn alles so ist wie ab Werk.</returns>
    public string? ToJson() => Clean() is var c && c.Active == 0 && c.Count == Counts[1] ? null : JsonSerializer.Serialize(c, JsonSerializerOptions.Web);

    /// <summary>Alarme, um die sich noch niemand gekümmert hat, die neuesten zuerst. Dieselbe Auswahl zählt auch die Kachel „Alarme“.</summary>
    public List<AlarmRow> Apply(IEnumerable<AlarmRow> rows)
    {
        var (kinds, customers, tags, severity, source) = (Picked.Parse(Kinds), Picked.Parse(Customers), Picked.Parse(Tags), Picked.Parse(Severity), Picked.Parse(Source));
        return [.. rows.Where(r => r.Situation == "open" && (!OnlineOnly || r is { Online: true, Contact: false })
                && kinds.Fits(r.Kind) && customers.Fits(r.CustomerId?.ToString() ?? "") && tags.Fits([.. r.CustomerTags]) && severity.Fits(r.Severity) && source.Fits(r.Contact ? FromContact : FromCheck))
            .OrderByDescending(r => r.Since).ThenBy(r => r.Severity == "bad" ? 0 : 1).ThenBy(r => r.Device, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Id)];
    }
}

/// <summary>Was die Karte gerade zeigt.</summary>
/// <param name="Total">Alle passenden offenen Alarme, auch die nicht gezeigten.</param>
/// <param name="Any">Gibt es ohne den Filter einen offenen Alarm?</param>
public sealed record AlarmCard(int Total, bool Any, IReadOnlyList<AlarmRow> Rows, AlarmCardFilter Filter, int Active)
{
    public static AlarmCard Of(IReadOnlyList<AlarmRow> all, AlarmCardFilter filter)
    {
        var open = filter.Apply(all);
        return new(open.Count, all.Any(r => r.Situation == "open"), [.. open.Take(filter.Count)], filter, filter.Active);
    }
}
