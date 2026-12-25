using Bastion.Server.Customers;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>
/// Rechnet aus den Verbindungszeiträumen eines Geräts die Anzeige für die Verfügbarkeit:
/// Tagesbalken, Zeitleiste der letzten Stunden, Gesamtwert und letzte Ausfälle.
/// Zeit vor der Registrierung zählt nicht mit, ebenso wenig Zeit, in der das Gerät kontrolliert heruntergefahren (ab 0.74.0), in Wartung oder Bastion selbst aus war (ab 0.76.0).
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
        /// <summary>Gemessene Zeit des Tages (ohne Zeit vor der Registrierung, nach jetzt und ohne <see cref="DownTime"/> und <see cref="CareTime"/>).</summary>
        public TimeSpan MeasuredTime { get; init; }
        /// <summary>So lange war das Gerät kontrolliert heruntergefahren.</summary>
        public TimeSpan DownTime { get; init; }
        /// <summary>So lange fehlte das Gerät im Wartungsmodus.</summary>
        public TimeSpan CareTime { get; init; }
        public string Class => Percent is not null ? DayClass(Percent) : DownTime > TimeSpan.Zero ? "down" : CareTime > TimeSpan.Zero ? "care" : "none";
        public TimeSpan OfflineTime => MeasuredTime > OnlineTime ? MeasuredTime - OnlineTime : TimeSpan.Zero;
    }
    /// <summary>Abschnitt der Zeitleiste: Lage als Anteil 0..1 und echte Zeitpunkte (für den Hinweis beim Darüberfahren).</summary>
    /// <param name="Online">null = keine Daten.</param>
    /// <param name="Down">Kontrolliert heruntergefahren, <paramref name="Online"/> ist dann false.</param>
    /// <param name="Care">Offline im Wartungsmodus, <paramref name="Online"/> ist dann false.</param>
    public sealed record Segment(double From, double To, bool? Online, DateTimeOffset Start, DateTimeOffset End, bool Down = false, bool Care = false);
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
        => Build(intervals.Select(i => (i.Start, i.End, (string?)null)), createdUtc, now, zone, dayCount, hours);

    /// <summary>Nach dem Herunterfahren ist das Gerät aus, nach dem Deinstallieren und während Bastion selbst aus war unbekannt. Ein Neustart, der zu lange dauert, bleibt ein Ausfall.</summary>
    public static bool IsPlanned(string? endKind) => endKind is ShutdownKind.Shutdown or ShutdownKind.Removed or AvailabilityLog.ServerDown;
    private const string InCare = "maintenance";
    /// <summary>Verbindung oder Lücke. Kind sagt, wie eine Verbindung endete, und bei einer Lücke, warum das Gerät fehlt.</summary>
    private readonly record struct Part(DateTimeOffset S, DateTimeOffset E, string? Kind);

    /// <param name="intervals">Zeiträume mit Verbindung und wie sie endeten (<see cref="ShutdownKind"/>, null = ohne Ankündigung).</param>
    /// <param name="maintenance">Zeiten im Wartungsmodus. Fehlt das Gerät darin, ist das kein Ausfall.</param>
    public static AvailabilityReport Build(
        IEnumerable<(DateTimeOffset Start, DateTimeOffset? End, string? EndKind)> intervals,
        DateTimeOffset createdUtc, DateTimeOffset now, TimeZoneInfo zone, int dayCount = DefaultDays, int hours = DefaultHours, IEnumerable<MaintenanceLog.Span>? maintenance = null)
    {
        // Zeiträume sortieren, offene bis jetzt laufen lassen, überlappende und fast lückenlose zusammenfassen.
        var merged = new List<Part>();
        foreach (var (s, e, kind) in intervals.Select(i => (i.Start, End: i.End ?? now, i.EndKind)).Where(i => i.End > i.Start).OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && s <= merged[^1].E + ReconnectGrace)
                merged[^1] = e > merged[^1].E ? new(merged[^1].S, e, kind) : merged[^1];
            else
                merged.Add(new(s, e, kind));
        }
        // Die Lücken dazwischen. Was davon in eine Wartung fällt, ist ein eigenes Stück.
        var care = MaintenanceLog.Merge(maintenance ?? []);
        var gaps = new List<Part>();
        var (cursor, why) = (merged.Count > 0 ? Min(createdUtc, merged[0].S) : createdUtc, (string?)null);
        foreach (var next in merged.Append(new(now, now, null)))
        {
            if (next.S > cursor)
            {
                if (!IsPlanned(why))
                    foreach (var span in care.Where(c => c.End > cursor && c.Start < next.S))
                    {
                        var (from, to) = (Max(span.Start, cursor), Min(span.End, next.S));
                        if (from > cursor) gaps.Add(new(cursor, from, why));
                        gaps.Add(new(from, to, InCare));
                        cursor = to;
                    }
                if (next.S > cursor) gaps.Add(new(cursor, next.S, why));
            }
            (cursor, why) = (Max(cursor, next.E), next.Kind);
        }
        static bool Counts(Part gap) => !IsPlanned(gap.Kind) && gap.Kind != InCare;

        static TimeSpan Within(IEnumerable<Part> parts, DateTimeOffset from, DateTimeOffset to)
        {
            var sum = TimeSpan.Zero;
            foreach (var (s, e, _) in parts)
            {
                var a = s > from ? s : from;
                var b = e < to ? e : to;
                if (b > a) sum += b - a;
            }
            return sum;
        }
        TimeSpan OnlineIn(DateTimeOffset from, DateTimeOffset to) => Within(merged, from, to);
        // Die Zeit, die für den Prozentwert zählt.
        TimeSpan Measured(DateTimeOffset from, DateTimeOffset to) => to > from ? to - from - Within(gaps.Where(g => !Counts(g)), from, to) : TimeSpan.Zero;
        static double? Share(TimeSpan online, TimeSpan measured) => measured > TimeSpan.Zero ? Math.Round(100 * online / measured, 1) : null;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        DateTimeOffset LocalMidnight(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        var windowStart = LocalMidnight(today.AddDays(-(dayCount - 1)));

        // ---- Gesamtwert über das Fenster ----
        var known = Max(windowStart, createdUtc);
        var percent = Share(OnlineIn(known, now), Measured(known, now));

        // ---- Zeitleiste ----
        var segments = Timeline(merged, gaps, createdUtc, now - TimeSpan.FromHours(hours), now, now);

        // ---- Ausfälle: Lücken zwischen den Zeiträumen, eine bis jetzt dauert an ----
        var outages = gaps.Where(Counts).Select(g => g with { S = Max(g.S, known) }).Where(g => g.E - g.S >= MinOutage)
            .Select(g => new Outage(g.S, g.E < now ? g.E : null, g.E - g.S)).ToList();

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
                Share(online, Measured(from, to)),
                online,
                Timeline(merged, gaps, createdUtc, dayStart, dayEnd, now),
                outages.Where(o => o.Start < dayEnd && (o.End ?? now) > dayStart).OrderBy(o => o.Start).ToList())
            { MeasuredTime = Measured(from, to), DownTime = to > from ? Within(gaps.Where(g => g.Kind == ShutdownKind.Shutdown), from, to) : TimeSpan.Zero, CareTime = to > from ? Within(gaps.Where(g => g.Kind == InCare), from, to) : TimeSpan.Zero });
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
    private static List<Segment> Timeline(List<Part> merged, List<Part> gaps,
        DateTimeOffset createdUtc, DateTimeOffset t0, DateTimeOffset t1, DateTimeOffset now)
    {
        var total = (t1 - t0).TotalSeconds;
        double Pos(DateTimeOffset t) => Math.Clamp((t - t0).TotalSeconds / total, 0, 1);
        var segments = new List<Segment>();
        void Add(DateTimeOffset from, DateTimeOffset to, bool? online, string? kind = null)
        {
            from = Max(from, t0);
            to = Min(to, t1);
            if (to <= from) return;
            var (down, inCare) = (kind == ShutdownKind.Shutdown, kind == InCare);
            if (segments.Count > 0 && segments[^1].Online == online && segments[^1].Down == down && segments[^1].Care == inCare)
                segments[^1] = segments[^1] with { To = Pos(to), End = to };
            else
                segments.Add(new Segment(Pos(from), Pos(to), online, from, to, down, inCare));
        }

        var known = Max(t0, createdUtc);
        var end = Min(t1, now);
        Add(t0, Min(known, t1), null);
        foreach (var (part, online) in merged.Select(p => (p, true)).Concat(gaps.Select(g => (g, false))).Where(x => x.Item1.E > known && x.Item1.S < end).OrderBy(x => x.Item1.S))
            Add(Max(part.S, known), Min(part.E, end), online ? true : part.Kind is ShutdownKind.Removed or AvailabilityLog.ServerDown ? null : false, online ? null : part.Kind);
        Add(end, t1, null);
        return segments;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
