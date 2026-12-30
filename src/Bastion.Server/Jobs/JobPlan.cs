using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Patching;

namespace Bastion.Server.Jobs;

/// <summary>Zeitplan eines Jobs (ab 0.100.0). Feste Uhrzeiten rechnet er selbst aus, weil sie bis zu jährlich gehen. Abstände übernimmt <see cref="Timetable"/>, damit sie überall gleich liegen.</summary>
public static class JobPlan
{
    public const string Timed = Timetable.Timed, Every = Timetable.Every, Once = Timetable.Once, None = Timetable.None, Device = "device";
    public const string Daily = MaintenanceWindows.Daily, Weekly = MaintenanceWindows.Weekly, Monthly = MaintenanceWindows.Monthly, Quarterly = "quarterly", Yearly = "yearly";
    public const int Day = Timetable.Day, MaxTimes = 24, MaxCatchUp = 31 * Day, MaxBootDelay = 24 * 3600;
    /// <summary>So lange nach dem Start eines Geräts gilt „beim Systemstart“ noch, falls es sich erst später meldet.</summary>
    public static readonly TimeSpan BootLimit = TimeSpan.FromMinutes(60);
    /// <summary>So oft in 24 Stunden läuft ein Job höchstens wegen eines Systemstarts, falls ein Gerät immer wieder abstürzt.</summary>
    public const int MaxBoots = 10;

    public static readonly IReadOnlyList<(string Key, string Label)> Schedules =
        [(Timed, "Feste Uhrzeiten"), (Every, "In festem Abstand"), (Once, "Einmalig"), (Device, "Einmal je Gerät"), (None, "Kein Zeitplan")];
    public static readonly IReadOnlyList<(string Key, string Label)> Repeats = [(Daily, "Täglich"), (Weekly, "Wöchentlich"), (Monthly, "Monatlich"), (Quarterly, "Vierteljährlich"), (Yearly, "Jährlich")];
    private static readonly string[] Months = ["Januar", "Februar", "März", "April", "Mai", "Juni", "Juli", "August", "September", "Oktober", "November", "Dezember"];
    private static readonly string[] DayNames = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];

    /// <summary>Kommt er mehr als einmal?</summary>
    public static bool Repeating(JobEntity j) => j.Schedule is Timed or Every || j.AtBoot;

    // ---------- Prüfen ----------

    public static string? Problem(JobEntity j)
    {
        if (j.CatchUp is < 0 or > MaxCatchUp) return "Nachholen geht höchstens 31 Tage lang.";
        if (j.BootDelay is < 0 or > MaxBootDelay) return "Die Verzögerung nach dem Start darf höchstens 24 Stunden sein.";
        switch (j.Schedule)
        {
            case None: return null;
            case Once: return j.OnceAt is null ? "Bitte Datum und Uhrzeit angeben." : null;
            case Every: return j.Every is < Timetable.MinEvery or > Timetable.MaxEvery ? "Der Abstand liegt zwischen 15 Minuten und 31 Tagen." : NoDays(j) ? "Bitte mindestens einen Wochentag wählen." : null;
            case Device:
                if (j.WindowFrom is null != j.WindowTo is null) return "Bitte Anfang und Ende der Uhrzeit angeben.";
                return j.WindowFrom is { } from && j.WindowTo is { } to && (from is < 0 or >= Day || to is < 0 or >= Day || from == to) ? "Die Uhrzeiten sind ungültig." : null;
            case Timed: break;
            default: return "Diesen Zeitplan gibt es nicht.";
        }
        if (j.Times.Count is < 1 or > MaxTimes || j.Times.Exists(t => t is < 0 or >= Day)) return $"Bitte 1 bis {MaxTimes} gültige Uhrzeiten angeben.";
        if (j.Times.Distinct().Count() < j.Times.Count) return "Jede Uhrzeit darf nur einmal vorkommen.";
        if (j.Repeat == Daily) return null;
        if (j.Repeat == Weekly) return NoDays(j) ? "Bitte mindestens einen Wochentag wählen." : null;
        if (j.Repeat is not (Monthly or Quarterly or Yearly)) return "Diese Wiederholung gibt es nicht.";
        if (j.Repeat == Quarterly && j.Month is < 1 or > 3 || j.Repeat == Yearly && j.Month is < 1 or > 12) return "Bitte einen Monat wählen.";
        if (j.MonthWeek == 0) return j.MonthDay is < 1 or > 31 ? "Der Tag im Monat liegt zwischen 1 und 31." : null;
        return j.MonthWeek is < 0 or > Timetable.LastWeek || !Enumerable.Range(0, 7).Any(d => j.Days == 1 << d) ? "Bitte einen Wochentag im Monat wählen." : null;
    }

    private static bool NoDays(JobEntity j) => (j.Days & MaintenanceWindows.EveryDay) == 0 || j.Days is < 0 or > MaintenanceWindows.EveryDay;

    // ---------- In Worten ----------

    private static string DaysText(int days) => int.PopCount(days) == 1 ? "Jeden " + DayNames[int.TrailingZeroCount(days)] : MaintenanceWindows.DaysText(days);
    private static string Clock(JobEntity j) => string.Join(", ", j.Times.Order().Select(MaintenanceWindows.TimeText));

    /// <summary>„Jeden Sonntag um 03:00 Uhr“ oder „Alle 4 Stunden, ab Systemstart“.</summary>
    public static string Text(JobEntity j) => j.Schedule switch
    {
        Every => Timetable.Text(new Shape(j)),
        Once => $"Einmalig am {j.OnceAt:dd.MM.yyyy} um {j.OnceAt:HH:mm} Uhr",
        Device => "Einmal je Gerät",
        None => j.AtBoot ? "Beim Systemstart" : "Kein Zeitplan",
        _ => j.Repeat switch
        {
            Daily => $"Täglich um {Clock(j)} Uhr",
            Weekly => $"{DaysText(j.Days)} um {Clock(j)} Uhr",
            Monthly => $"{InMonthText(j)} im Monat um {Clock(j)} Uhr",
            Quarterly => $"{InMonthText(j)} im {j.Month}. Monat des Quartals um {Clock(j)} Uhr",
            _ => $"{InMonthText(j)} im {Months[Math.Clamp(j.Month, 1, 12) - 1]} um {Clock(j)} Uhr",
        },
    } + (j.AtBoot && j.Schedule != None ? " und beim Systemstart" : "") + (j.Holidays switch { JobHolidays.Skip => ", nicht an Feiertagen", JobHolidays.Only => ", nur an Feiertagen", _ => "" });

    private static string InMonthText(JobEntity j)
        => j.MonthWeek > 0 ? $"Am {Timetable.Weeks.FirstOrDefault(w => w.Key == j.MonthWeek.ToString()).Label} {DayNames[Math.Min(6, int.TrailingZeroCount(j.Days))]}" : j.MonthDay == 31 ? "Am letzten Tag" : $"Am {j.MonthDay}.";

    /// <summary>„4 Stunden“ oder „7 Tage“.</summary>
    public static string Span(int minutes) => minutes switch
    {
        1 => "1 Minute", 60 => "1 Stunde", Day => "1 Tag",
        _ when minutes % Day == 0 => $"{minutes / Day} Tage",
        _ when minutes % 60 == 0 => $"{minutes / 60} Stunden",
        _ => $"{minutes} Minuten",
    };

    // ---------- Termine ----------

    /// <summary>Ein Job aus Sicht von <see cref="Timetable"/>.</summary>
    private sealed class Shape(JobEntity j) : ITimetable
    {
        public string Schedule => j.Schedule;
        public List<int> Times => j.Times;
        public string Missed => Timetable.Skip;
        public bool AtBoot => j.AtBoot;
        public int Every => j.Every;
        public bool FromBoot => j.FromBoot;
        public DateTime? OnceAt => j.OnceAt;
        public string Repeat => j.Repeat;
        public int Days => j.Days;
        public int MonthDay => j.MonthDay;
        public int MonthWeek => j.MonthWeek;
    }

    private static bool OnDay(JobEntity j, DateTime day) => InPlan(j, day) && JobHolidays.Fits(j, day);

    private static bool InPlan(JobEntity j, DateTime day)
    {
        bool Weekday() => (j.Days & 1 << ((int)day.DayOfWeek + 6) % 7) != 0;
        if (j.Repeat == Daily) return true;
        if (j.Repeat == Weekly) return Weekday();
        if (j.Repeat == Quarterly && (day.Month - 1) % 3 + 1 != j.Month || j.Repeat == Yearly && day.Month != j.Month) return false;
        if (j.MonthWeek == 0) return day.Day == Math.Min(j.MonthDay, DateTime.DaysInMonth(day.Year, day.Month));
        return Weekday() && (j.MonthWeek == Timetable.LastWeek ? day.AddDays(7).Month != day.Month : (day.Day - 1) / 7 + 1 == j.MonthWeek);
    }

    /// <summary>Der nächste Termin nach diesem Zeitpunkt, ohne Systemstart und ohne „einmal je Gerät“.</summary>
    public static DateTimeOffset? Next(JobEntity j, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset? boot)
    {
        if (j.Schedule == Every)
        {
            var next = Timetable.Next(new Shape(j), zone, after, boot);
            // Nur an Feiertagen: Bis zum nächsten kann es ein paar Monate dauern.
            for (var i = 0; next is { } slot && j.Holidays.Length > 0 && i < 40_000 && !JobHolidays.Fits(j, TimeZoneInfo.ConvertTime(slot, zone).Date); i++) next = Timetable.Next(new Shape(j), zone, slot, boot);
            return next;
        }
        if (j.Schedule == Once) return At(j, zone) is { } at && at > after ? at : null;
        if (j.Schedule != Timed) return null;
        var today = TimeZoneInfo.ConvertTime(after, zone).Date;
        // Ein jährlicher Termin liegt höchstens ein gutes Jahr entfernt.
        for (var i = -1; i <= 370; i++)
        {
            var day = today.AddDays(i);
            if (!OnDay(j, day)) continue;
            foreach (var time in j.Times.Order())
                if (ScheduleZones.ToUtc(day.AddMinutes(time), zone) is var start && start > after) return start;
        }
        return null;
    }

    /// <summary>Der letzte Termin nach <paramref name="after"/> und spätestens jetzt. Liegen mehrere dazwischen, zählt nur einer, nachgeholt wird nie doppelt.</summary>
    public static DateTimeOffset? Last(JobEntity j, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset now, DateTimeOffset? boot)
    {
        if (after >= now) return null;
        if (j.Schedule == Once) return At(j, zone) is { } at && at > after && at <= now ? at : null;
        if (j.Schedule == Every)
        {
            var from = now - TimeSpan.FromMinutes(Math.Max(2 * j.Every, 2 * Day));
            DateTimeOffset? last = null;
            for (var cursor = from > after ? from : after; Next(j, zone, cursor, boot) is { } next && next <= now; cursor = next) last = next;
            return last;
        }
        if (j.Schedule != Timed) return null;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var first = TimeZoneInfo.ConvertTime(after, zone).Date.AddDays(-1);
        for (var day = today; day >= first; day = day.AddDays(-1))
        {
            if (!OnDay(j, day)) continue;
            foreach (var time in j.Times.OrderDescending())
                if (ScheduleZones.ToUtc(day.AddMinutes(time), zone) is var start && start <= now) return start > after ? start : null;
        }
        return null;
    }

    private static DateTimeOffset? At(JobEntity j, TimeZoneInfo zone) => j.OnceAt is { } at ? ScheduleZones.ToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), zone) : null;

    /// <summary>Darf ein Job „einmal je Gerät“ jetzt beginnen? Das Zeitfenster darf über Mitternacht gehen.</summary>
    public static bool DeviceTime(JobEntity j, TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (j.FirstAt is { } first && local < first) return false;
        if (j.WindowFrom is not { } from || j.WindowTo is not { } to) return true;
        var minute = (int)local.TimeOfDay.TotalMinutes;
        return from < to ? minute >= from && minute < to : minute >= from || minute < to;
    }

    /// <summary>Bis wann ein Lauf zu diesem Termin noch beginnen darf. Ein kurzer Aussetzer der Verbindung macht nichts aus.</summary>
    /// <param name="grace">So lange mindestens, auch ohne Nachholen.</param>
    public static DateTimeOffset Until(JobEntity j, DateTimeOffset slot, TimeSpan grace)
    {
        var catchUp = TimeSpan.FromMinutes(j.Schedule == Every && j.Every <= Day ? Math.Min(j.CatchUp, j.Every) : j.CatchUp);
        return slot + (catchUp > grace ? catchUp : grace);
    }
}
