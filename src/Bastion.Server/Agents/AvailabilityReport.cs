namespace Bastion.Server.Agents;

/// <summary>
/// Rechnet aus den Verbindungszeiträumen eines Geräts die Anzeige für die Verfügbarkeit:
/// Tagesbalken, Zeitleiste der letzten Stunden, Gesamtwert und letzte Ausfälle.
/// Zeit vor der Registrierung zählt nicht mit.
/// </summary>
public sealed class AvailabilityReport
{
    public const int DefaultDays = 30, DefaultHours = 24;
    public static readonly TimeSpan MinOutage = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Kürzere Lücken (Neuverbindung nach Agent-Update, Netzwechsel, Server-Neustart) zählen als online,
    /// damit ein durchgängig erreichbares Gerät als ein Zeitraum erscheint.
    /// </summary>
    public static readonly TimeSpan ReconnectGrace = TimeSpan.FromMinutes(2);

    /// <summary>Ein Tag mit Details für die Tagesansicht (Zeitleiste 0–24 Uhr, Ausfälle an diesem Tag).</summary>
    public sealed record Day(DateOnly Date, double? Percent, TimeSpan OnlineTime,
        IReadOnlyList<Segment> Segments, IReadOnlyList<Outage> Outages)
    {
        /// <summary>Gemessene Zeit des Tages (ohne Zeit vor der Registrierung und nach jetzt).</summary>
        public TimeSpan MeasuredTime { get; init; }
        public TimeSpan OfflineTime => MeasuredTime > OnlineTime ? MeasuredTime - OnlineTime : TimeSpan.Zero;
    }
    /// <summary>Abschnitt der Zeitleiste: Lage als Anteil 0..1 und echte Zeitpunkte (für den Hinweis beim Darüberfahren).</summary>
    public sealed record Segment(double From, double To, bool? Online, DateTimeOffset Start, DateTimeOffset End);
    public sealed record Outage(DateTimeOffset Start, DateTimeOffset? End, TimeSpan Duration);

    public IReadOnlyList<Day> DayBars { get; private init; } = [];
    public IReadOnlyList<Segment> Recent { get; private init; } = [];
    public IReadOnlyList<Outage> Outages { get; private init; } = [];
    public double? Percent { get; private init; }
    public DateTimeOffset WindowStart { get; private init; }
    public DateTimeOffset Now { get; private init; }

    public static AvailabilityReport Build(
        IEnumerable<(DateTimeOffset Start, DateTimeOffset? End)> intervals,
        DateTimeOffset createdUtc, DateTimeOffset now, TimeZoneInfo zone, int dayCount = DefaultDays, int hours = DefaultHours)
    {
        // Zeiträume sortieren, offene bis jetzt laufen lassen, überlappende und fast lückenlose zusammenfassen.
        var merged = new List<(DateTimeOffset S, DateTimeOffset E)>();
        foreach (var (s, e) in intervals.Select(i => (i.Start, End: i.End ?? now)).Where(i => i.End > i.Start).OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && s <= merged[^1].E + ReconnectGrace)
                merged[^1] = (merged[^1].S, e > merged[^1].E ? e : merged[^1].E);
            else
                merged.Add((s, e));
        }

        TimeSpan OnlineIn(DateTimeOffset from, DateTimeOffset to)
        {
            var sum = TimeSpan.Zero;
            foreach (var (s, e) in merged)
            {
                var a = s > from ? s : from;
                var b = e < to ? e : to;
                if (b > a) sum += b - a;
            }
            return sum;
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        DateTimeOffset LocalMidnight(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        var windowStart = LocalMidnight(today.AddDays(-(dayCount - 1)));

        // ---- Gesamtwert über das Fenster ----
        var known = Max(windowStart, createdUtc);
        double? percent = now > known ? Math.Round(100 * OnlineIn(known, now) / (now - known), 1) : null;

        // ---- Zeitleiste ----
        var segments = Timeline(merged, createdUtc, now - TimeSpan.FromHours(hours), now, now);

        // ---- Ausfälle: Lücken zwischen den Zeiträumen ----
        var outages = new List<Outage>();
        var gapStart = known;
        foreach (var (s, e) in merged)
        {
            if (e <= known) continue;
            if (s > gapStart && s - gapStart >= MinOutage)
                outages.Add(new Outage(gapStart, s, s - gapStart));
            gapStart = Max(gapStart, e);
        }
        if (now > gapStart && now - gapStart >= MinOutage)
            outages.Add(new Outage(gapStart, null, now - gapStart)); // dauert an

        // ---- Tagesbalken nach Ortszeit, je mit Zeitleiste und Ausfällen ----
        var days = new List<Day>(dayCount);
        for (var i = dayCount - 1; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var dayStart = LocalMidnight(date);
            var dayEnd = LocalMidnight(date.AddDays(1));
            var from = Max(dayStart, createdUtc);
            var to = Min(dayEnd, now);
            var online = to > from ? OnlineIn(from, to) : TimeSpan.Zero;
            days.Add(new Day(date,
                to > from ? Math.Round(100 * online / (to - from), 1) : null,
                online,
                Timeline(merged, createdUtc, dayStart, dayEnd, now),
                outages.Where(o => o.Start < dayEnd && (o.End ?? now) > dayStart).OrderBy(o => o.Start).ToList())
            { MeasuredTime = to > from ? to - from : TimeSpan.Zero });
        }

        return new AvailabilityReport
        {
            DayBars = days,
            Recent = segments,
            Outages = outages.OrderByDescending(o => o.Start).Take(10).ToList(),
            Percent = percent,
            WindowStart = windowStart,
            Now = now,
        };
    }

    public static string DayClass(double? percent) => percent switch
    {
        null => "none",
        >= 99.5 => "good",
        >= 95 => "warn",
        _ => "bad",
    };

    /// <summary>
    /// Zeitleiste zwischen <paramref name="t0"/> und <paramref name="t1"/> als Anteile 0..1.
    /// Vor der Registrierung und nach "jetzt" gibt es keine Daten (Online = null).
    /// </summary>
    private static List<Segment> Timeline(List<(DateTimeOffset S, DateTimeOffset E)> merged,
        DateTimeOffset createdUtc, DateTimeOffset t0, DateTimeOffset t1, DateTimeOffset now)
    {
        var total = (t1 - t0).TotalSeconds;
        double Pos(DateTimeOffset t) => Math.Clamp((t - t0).TotalSeconds / total, 0, 1);
        var segments = new List<Segment>();
        void Add(DateTimeOffset from, DateTimeOffset to, bool? online)
        {
            from = Max(from, t0);
            to = Min(to, t1);
            if (to <= from) return;
            if (segments.Count > 0 && segments[^1].Online == online)
                segments[^1] = segments[^1] with { To = Pos(to), End = to };
            else
                segments.Add(new Segment(Pos(from), Pos(to), online, from, to));
        }

        var known = Max(t0, createdUtc);
        var end = Min(t1, now);
        Add(t0, Min(known, t1), null);
        var cursor = known;
        foreach (var (s, e) in merged)
        {
            if (e <= cursor || cursor >= end) continue;
            var start = Max(s, cursor);
            if (start >= end) break;
            Add(cursor, start, false);
            Add(start, Min(e, end), true);
            cursor = Min(e, end);
        }
        Add(cursor, end, false);
        Add(end, t1, null);
        return segments;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
