namespace Bastion.Sensors.WatchGuard;

/// <summary>
/// Macht aus den Zählern der Firebox Werte je Sekunde, je Stunde und je Tag. Sie nennt nur, was seit ihrem Start zusammengekommen ist, deshalb merkt sich der Check den vorigen Stand.
/// </summary>
public sealed class Meter
{
    /// <summary>Kürzer nach dem letzten Lesen wären die Werte nur noch Zufall. Dann gelten die vorigen weiter.</summary>
    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(20), Hour = TimeSpan.FromHours(1);

    public sealed class Step { public DateTimeOffset At { get; set; } public Dictionary<string, double> Added { get; set; } = []; }

    /// <summary>Wann die Zähler zuletzt gelesen wurden.</summary>
    public DateTimeOffset? At { get; set; }
    public Dictionary<string, double> Last { get; set; } = [];
    public Dictionary<string, double> PerSecond { get; set; } = [];
    /// <summary>Beginn der Zählung für heute.</summary>
    public DateTimeOffset? From { get; set; }
    public Dictionary<string, double> Today { get; set; } = [];
    /// <summary>Was in der letzten Stunde dazukam, nur Zähler für Fehler und Verworfenes.</summary>
    public List<Step> Past { get; set; } = [];

    /// <param name="Name">Wozu er zählt. Mehrere Zähler mit demselben Namen gehören zusammen.</param>
    /// <param name="Hourly">Zählt je Stunde statt je Sekunde.</param>
    /// <param name="Born">Seit wann es ihn gibt, wenn die Firebox das nennt.</param>
    public sealed record Counter(string Key, string Name, double Value, bool Hourly = false, DateTimeOffset? Born = null);

    public void Read(IReadOnlyList<Counter> counters, DateTimeOffset at, TimeZoneInfo zone)
    {
        if (At is { } was && at - was < Shortest) return;
        var first = At is null;
        var seconds = first ? 0 : (at - At!.Value).TotalSeconds;
        Dictionary<string, double> added = [], errors = [];
        if (!first)
            foreach (var c in counters)
            {
                // Ein kleinerer Wert heißt: Die Firebox zählt neu. Einen neuen Zähler gibt es erst seit dem letzten Lesen, oder er sagt noch nichts.
                var more = Last.TryGetValue(c.Key, out var before) ? c.Value >= before ? c.Value - before : c.Value : c.Born > At ? c.Value : 0;
                var into = c.Hourly ? errors : added;
                into[c.Name] = into.GetValueOrDefault(c.Name) + more;
            }

        if (From is not { } from || Date(from) != Date(at)) (From, Today) = (first ? at : Midnight(at), []);
        foreach (var (name, more) in added.Concat(errors)) if (more > 0) Today[name] = Today.GetValueOrDefault(name) + more;
        PerSecond = first ? [] : added.ToDictionary(a => a.Key, a => Math.Round(a.Value / seconds, 1));
        Past.RemoveAll(p => at - p.At >= Hour);
        // Liegt mehr als eine Stunde dazwischen, zählt der Schnitt.
        if (!first) Past.Add(new() { At = at, Added = errors.Where(e => e.Value > 0).ToDictionary(e => e.Key, e => Math.Round(e.Value * Math.Min(1, Hour.TotalSeconds / seconds), 1)) });
        Last = counters.GroupBy(c => c.Key).ToDictionary(g => g.Key, g => g.Last().Value);
        At = at;

        DateTime Date(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).Date;
        DateTimeOffset Midnight(DateTimeOffset t) => Date(t) is var day && zone.IsInvalidTime(day) ? t : new(day, zone.GetUtcOffset(day));
    }

    /// <summary>Gab es schon zwei Messungen? Vorher ist nichts bekannt.</summary>
    public bool Ready => Past.Count > 0;
    public double? Rate(string name) => PerSecond.TryGetValue(name, out var rate) ? rate : null;
    public double LastHour(string name) => Past.Sum(p => p.Added.GetValueOrDefault(name));
}
