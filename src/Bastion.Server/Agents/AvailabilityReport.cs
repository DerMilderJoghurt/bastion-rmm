namespace Bastion.Server.Agents;

/// <summary>
/// Rechnet aus den Verbindungszeiträumen eines Geräts die Anzeige für die Verfügbarkeit:
/// Tagesbalken (30 Tage), Zeitleiste (24 Stunden), Gesamtwert und letzte Ausfälle.
/// Zeit vor der Registrierung zählt nicht mit.
/// </summary>
public sealed class AvailabilityReport
{
    public const int Days = 30;
    public static readonly TimeSpan MinOutage = TimeSpan.FromMinutes(5);

    public sealed record Day(DateOnly Date, double? Percent);
    public sealed record Segment(double From, double To, bool? Online);
    public sealed record Outage(DateTimeOffset Start, DateTimeOffset? End, TimeSpan Duration);

    public IReadOnlyList<Day> DayBars { get; private init; } = [];
    public IReadOnlyList<Segment> Last24h { get; private init; } = [];
    public IReadOnlyList<Outage> Outages { get; private init; } = [];
    public double? Percent { get; private init; }
    public DateTimeOffset WindowStart { get; private init; }
    public DateTimeOffset Now { get; private init; }

    public static AvailabilityReport Build(
        IEnumerable<(DateTimeOffset Start, DateTimeOffset? End)> intervals,
        DateTimeOffset createdUtc, DateTimeOffset now, TimeZoneInfo zone)
    {
        // Zeiträume sortieren, offene bis jetzt laufen lassen, überlappende zusammenfassen.
        var merged = new List<(DateTimeOffset S, DateTimeOffset E)>();
        foreach (var (s, e) in intervals.Select(i => (i.Start, End: i.End ?? now)).Where(i => i.End > i.Start).OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && s <= merged[^1].E)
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

        // ---- 30 Tagesbalken nach Ortszeit ----
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var days = new List<Day>(Days);
        DateTimeOffset LocalMidnight(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        var windowStart = LocalMidnight(today.AddDays(-(Days - 1)));
        for (var i = Days - 1; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var from = Max(LocalMidnight(date), createdUtc);
            var to = Min(LocalMidnight(date.AddDays(1)), now);
            days.Add(new Day(date, to > from ? Math.Round(100 * OnlineIn(from, to) / (to - from), 1) : null));
        }

        // ---- Gesamtwert über das Fenster ----
        var known = Max(windowStart, createdUtc);
        double? percent = now > known ? Math.Round(100 * OnlineIn(known, now) / (now - known), 1) : null;

        // ---- Zeitleiste der letzten 24 Stunden ----
        var t0 = now - TimeSpan.FromHours(24);
        var total = (now - t0).TotalSeconds;
        double Pos(DateTimeOffset t) => Math.Clamp((t - t0).TotalSeconds / total, 0, 1);
        var segments = new List<Segment>();
        void Add(DateTimeOffset from, DateTimeOffset to, bool? online)
        {
            if (to <= from) return;
            if (segments.Count > 0 && segments[^1].Online == online)
                segments[^1] = segments[^1] with { To = Pos(to) };
            else
                segments.Add(new Segment(Pos(from), Pos(to), online));
        }
        var cursor = t0;
        if (createdUtc > cursor)
        {
            Add(cursor, Min(createdUtc, now), null);
            cursor = Min(createdUtc, now);
        }
        foreach (var (s, e) in merged)
        {
            if (e <= cursor) continue;
            var start = Max(s, cursor);
            Add(cursor, start, false);
            Add(start, Min(e, now), true);
            cursor = Min(e, now);
        }
        Add(cursor, now, false);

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

        return new AvailabilityReport
        {
            DayBars = days,
            Last24h = segments,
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

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
