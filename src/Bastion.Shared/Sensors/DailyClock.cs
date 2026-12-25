namespace Bastion.Sensors;

/// <summary>Ab diesem Zeitpunkt gilt dieser Abstand zu UTC, bis zum nächsten Eintrag.</summary>
public sealed record ZoneOffset(DateTimeOffset FromUtc, int Minutes);

/// <summary>
/// Termine zu festen Uhrzeiten. Der Server schickt die Zeitumstellungen seiner Zeitzone für das Gerät mit: Der Agent müsste sie sonst selbst kennen, und auf
/// Windows heißen die Zeitzonen anders.
/// </summary>
public static class DailyClock
{
    /// <summary>Umstellungen vom 1. Januar dieses Jahres bis Ende des nächsten.</summary>
    public static IReadOnlyList<ZoneOffset> Offsets(TimeZoneInfo zone, DateTimeOffset now)
    {
        var (at, end) = (new DateTimeOffset(now.UtcDateTime.Year, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(now.UtcDateTime.Year + 2, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int Of(DateTimeOffset t) => (int)zone.GetUtcOffset(t).TotalMinutes;
        List<ZoneOffset> list = [new(DateTimeOffset.MinValue, Of(at))];
        for (; at < end; at = at.AddDays(1))
        {
            if (Of(at.AddDays(1)) == list[^1].Minutes) continue;
            var (before, after) = (0, 24 * 60);
            while (after - before > 1)
            {
                var middle = (before + after) / 2;
                if (Of(at.AddMinutes(middle)) == list[^1].Minutes) before = middle; else after = middle;
            }
            list.Add(new(at.AddMinutes(after), Of(at.AddDays(1))));
        }
        return list;
    }

    /// <summary>Der erste Termin nach diesem Zeitpunkt.</summary>
    public static DateTime Next(DateTime utc, IReadOnlyList<int> minutes, IReadOnlyList<ZoneOffset>? offsets) => Around(utc, minutes, offsets).First(t => t > utc);

    /// <summary>Der letzte Termin bis zu diesem Zeitpunkt.</summary>
    public static DateTime Last(DateTime utc, IReadOnlyList<int> minutes, IReadOnlyList<ZoneOffset>? offsets) => Around(utc, minutes, offsets).Last(t => t <= utc);

    private static List<DateTime> Around(DateTime utc, IReadOnlyList<int> minutes, IReadOnlyList<ZoneOffset>? offsets)
    {
        if (offsets is not { Count: > 0 }) offsets = [new(DateTimeOffset.MinValue, 0)];
        var day = utc.AddMinutes(offsets.Last(o => o.FromUtc.UtcDateTime <= utc || o == offsets[0]).Minutes).Date;
        return [.. Enumerable.Range(-2, 5).SelectMany(d => minutes.Select(m => ToUtc(day.AddDays(d).AddMinutes(m), offsets))).Order()];
    }

    /// <summary>Gibt es die Uhrzeit im Herbst zweimal, gilt die erste. Fehlt sie im Frühjahr, gilt die Stunde danach.</summary>
    private static DateTime ToUtc(DateTime local, IReadOnlyList<ZoneOffset> offsets)
    {
        for (var i = 0; i < offsets.Count; i++)
        {
            var utc = DateTime.SpecifyKind(local.AddMinutes(-offsets[i].Minutes), DateTimeKind.Utc);
            if (i == offsets.Count - 1 || utc < offsets[i + 1].FromUtc.UtcDateTime) return utc < offsets[i].FromUtc.UtcDateTime ? DateTime.SpecifyKind(local.AddMinutes(-offsets[i - 1].Minutes), DateTimeKind.Utc) : utc;
        }
        return DateTime.SpecifyKind(local, DateTimeKind.Utc);
    }
}
