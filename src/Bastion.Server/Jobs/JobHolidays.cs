using System.Globalization;
using Bastion.Server.Data;

namespace Bastion.Server.Jobs;

/// <summary>Feiertage für Jobs (ab 0.113.0). Region und eigene Tage stehen in den Einstellungen der Jobs und gelten für alle.</summary>
public static class JobHolidays
{
    public const string Skip = "skip", Only = "only", NoRegion = "";
    public const int MaxOwn = 100;

    public static readonly IReadOnlyList<(string Key, string Label)> Modes = [("", "Egal"), (Skip, "An Feiertagen nicht"), (Only, "Nur an Feiertagen")];
    public static readonly IReadOnlyList<(string Key, string Label)> Regions =
    [
        (NoRegion, "Keine, nur eigene Tage"), ("de", "Deutschland, nur bundesweite"), ("de-bw", "Baden-Württemberg"), ("de-by", "Bayern"), ("de-be", "Berlin"), ("de-bb", "Brandenburg"), ("de-hb", "Bremen"), ("de-hh", "Hamburg"), ("de-he", "Hessen"),
        ("de-mv", "Mecklenburg-Vorpommern"), ("de-ni", "Niedersachsen"), ("de-nw", "Nordrhein-Westfalen"), ("de-rp", "Rheinland-Pfalz"), ("de-sl", "Saarland"), ("de-sn", "Sachsen"), ("de-st", "Sachsen-Anhalt"), ("de-sh", "Schleswig-Holstein"),
        ("de-th", "Thüringen"), ("at", "Österreich"),
    ];

    /// <summary>Was in den Einstellungen steht. Der Zeitplan rechnet überall damit, auch in Vorschauen.</summary>
    internal static volatile Func<DateTime, bool> IsHoliday = _ => false;
    public static bool Fits(JobEntity j, DateTime day) => j.Holidays switch { Skip => !IsHoliday(day.Date), Only => IsHoliday(day.Date), _ => true };

    /// <summary>Je Zeile „24.12.“ für jedes Jahr oder „24.12.2026“.</summary>
    public static (IReadOnlyList<(int Day, int Month, int? Year)> Days, string? Wrong) Read(string? text)
    {
        List<(int, int, int?)> days = [];
        foreach (var line in (text ?? "").Split(['\n', ',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var yearly = line.TrimEnd('.').Count(c => c == '.') == 1;
            if (!DateTime.TryParseExact(yearly ? line.TrimEnd('.') + ".2024" : line, "d.M.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return ([], line);
            days.Add((d.Day, d.Month, yearly ? null : d.Year));
        }
        return (days, null);
    }

    public static Func<DateTime, bool> Calendar(string region, string? own)
    {
        var mine = Read(own).Days;
        return day => mine.Any(d => d.Day == day.Day && d.Month == day.Month && (d.Year is null || d.Year == day.Year)) || region.Length > 0 && Of(region, day.Year).Contains(day.Date);
    }

    private static DateTime Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100, d = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30, e = (32 + 2 * (b % 4) + 2 * (c / 4) - d - c % 4) % 7, f = d + e - 7 * ((a + 11 * d + 22 * e) / 451) + 114;
        return new(year, f / 31, f % 31 + 1);
    }

    /// <summary>Gesetzliche Feiertage. Was nur in einzelnen Gemeinden gilt, gehört in die eigenen Tage.</summary>
    public static IReadOnlySet<DateTime> Of(string region, int year)
    {
        var easter = Easter(year);
        DateTime On(int day, int month) => new(year, month, day);
        HashSet<DateTime> days = [On(1, 1), easter.AddDays(1), On(1, 5), easter.AddDays(39), easter.AddDays(50), On(25, 12), On(26, 12)];
        if (region == "at") { days.UnionWith([On(6, 1), easter.AddDays(60), On(15, 8), On(26, 10), On(1, 11), On(8, 12)]); return days; }
        days.UnionWith([easter.AddDays(-2), On(3, 10)]);
        bool In(params string[] of) => of.Contains(region.Length > 3 ? region[3..] : "");
        if (In("bw", "by", "st")) days.Add(On(6, 1));
        if (In("be") || In("mv") && year >= 2023) days.Add(On(8, 3));
        if (In("bb")) { days.Add(easter); days.Add(easter.AddDays(49)); }
        if (In("bw", "by", "he", "nw", "rp", "sl")) days.Add(easter.AddDays(60));
        if (In("sl")) days.Add(On(15, 8));
        if (In("th")) days.Add(On(20, 9));
        if (In("bb", "mv", "sn", "st", "th", "hb", "hh", "ni", "sh")) days.Add(On(31, 10));
        if (In("bw", "by", "nw", "rp", "sl")) days.Add(On(1, 11));
        // Buß- und Bettag: der Mittwoch vor dem 23. November.
        if (In("sn")) { var d = On(22, 11); while (d.DayOfWeek != DayOfWeek.Wednesday) d = d.AddDays(-1); days.Add(d); }
        return days;
    }
}
