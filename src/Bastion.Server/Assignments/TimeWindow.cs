using System.Globalization;

namespace Bastion.Server.Assignments;

/// <summary>
/// Zeitfenster einer Bedingung (ab 0.70.2), gespeichert als „12345|22:00|06:00“: Wochentage (1 = Montag) und zwei Uhrzeiten. Liegt das Ende vor dem
/// Anfang, geht es über Mitternacht und gehört zu dem Tag, an dem es beginnt. Zwei gleiche Uhrzeiten heißen den ganzen Tag.
/// </summary>
public sealed record TimeWindow(IReadOnlyList<int> Days, TimeOnly From, TimeOnly To)
{
    private static readonly string[] Names = ["Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    public static TimeWindow? Parse(string? value)
    {
        if (value?.Split('|') is not [var days, var from, var to]) return null;
        var list = days.Where(c => c is >= '1' and <= '7').Select(c => c - '0').Distinct().Order().ToList();
        return list.Count > 0 && Time(from, out var start) && Time(to, out var end) ? new(list, start, end) : null;
    }

    private static bool Time(string value, out TimeOnly time) => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    private bool On(DateTime day) => Days.Contains(day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek);

    public bool Contains(DateTime now)
    {
        var time = TimeOnly.FromDateTime(now);
        if (From == To) return On(now);
        if (From < To) return On(now) && time >= From && time < To;
        return time >= From ? On(now) : time < To && On(now.AddDays(-1));
    }

    public override string ToString() => $"{string.Concat(Days)}|{From:HH\\:mm}|{To:HH\\:mm}";
    public string Text
    {
        get
        {
            var days = Days.Count == 7 ? "täglich" : Days.Count > 2 && Days[^1] - Days[0] == Days.Count - 1 ? $"{Names[Days[0] - 1]} bis {Names[Days[^1] - 1]}" : string.Join(", ", Days.Select(d => Names[d - 1]));
            return From == To ? $"{days}, ganztägig" : $"{days}, {From:HH\\:mm} bis {To:HH\\:mm} Uhr";
        }
    }
}
