using Bastion.Server.Assignments;
using Bastion.Server.Customers;

namespace Bastion.Server.Patching;

/// <summary>Zeitplan einer Richtlinie oder Konfiguration (ab 0.99.0). Alle Zeiten gelten in der Ortszeit des Geräts.</summary>
public interface ITimetable
{
    /// <summary>now, timed, every, once oder none, siehe <see cref="Timetable"/>.</summary>
    string Schedule { get; }
    /// <summary>Nur mit timed: Minuten seit Mitternacht.</summary>
    List<int> Times { get; }
    /// <summary>War das Gerät zur Uhrzeit aus: skip, day oder next.</summary>
    string Missed { get; }
    /// <summary>Zusätzlich nach jedem Start des Geräts.</summary>
    bool AtBoot { get; }
    /// <summary>Nur mit every: Abstand in Minuten.</summary>
    int Every { get; }
    /// <summary>Nur mit every: Der Abstand zählt ab dem Start des Geräts, sonst gelten feste Zeiten über den Tag.</summary>
    bool FromBoot { get; }
    /// <summary>Nur mit once: Zeitpunkt in der Ortszeit des Geräts.</summary>
    DateTime? OnceAt { get; }
    /// <summary>daily, weekly oder monthly. Mit every zählen nur die Wochentage.</summary>
    string Repeat { get; }
    /// <summary>Bit 0 = Montag.</summary>
    int Days { get; }
    int MonthDay { get; }
    /// <summary>1 bis 4 = der wievielte Wochentag aus <see cref="Days"/>, 5 = der letzte, 0 = am <see cref="MonthDay"/>.</summary>
    int MonthWeek { get; }
}

/// <summary>Rechnet Termine aus. Derselbe Baustein für Windows-Updates und für Programmpakete.</summary>
public static class Timetable
{
    public const string Now = "now", Timed = "timed", Every = "every", Once = "once", None = "none";
    public const string Skip = "skip", SameDay = "day", UntilNext = "next";
    public const int LastWeek = 5, MinEvery = 15, MaxEvery = 31 * 24 * 60, Day = 24 * 60;
    /// <summary>Was die Oberfläche als Abstand anbietet, in Minuten. Alles andere ist benutzerdefiniert.</summary>
    public static readonly IReadOnlyList<int> Steps = [60, 120, 240, 360, 480];
    /// <summary>So lange nach der Uhrzeit beginnt ein Durchgang noch. Danach säße der Benutzer womöglich schon am Gerät.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);
    /// <summary>Lief Bastion zur Uhrzeit selbst nicht, holt es den Termin so lange nach.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromMinutes(60);
    /// <summary>Nach einem Start des Geräts wartet Bastion kurz, damit alle Dienste laufen. Meldet es sich erst später, ist der Anlass vorbei.</summary>
    public static readonly TimeSpan BootWait = TimeSpan.FromMinutes(5), BootLimit = TimeSpan.FromMinutes(60);
    /// <summary>So lange lässt sich ein einmaliger Termin nachholen.</summary>
    public static readonly TimeSpan OnceLimit = TimeSpan.FromDays(30);
    /// <summary>„Am zweiten Donnerstag im Monat“, so wie es im Satz steht.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Weeks = [("1", "ersten"), ("2", "zweiten"), ("3", "dritten"), ("4", "vierten"), ("5", "letzten")];
    /// <summary>Was passiert, wenn das Gerät zur Uhrzeit aus war.</summary>
    public static readonly IReadOnlyList<string> MissedChoices = [Skip, SameDay, UntilNext];
    /// <summary>Ein Montag. Von hier an zählt ein Abstand von mehr als einem Tag.</summary>
    private static readonly DateTime Origin = new(2001, 1, 1);

    // ---------- Prüfen ----------

    /// <param name="maxTimes">So viele Uhrzeiten am Tag sind erlaubt.</param>
    /// <param name="minGap">So viele Minuten müssen zwischen zwei Uhrzeiten liegen, 0 = sie müssen nur verschieden sein.</param>
    public static string? Problem(ITimetable t, int maxTimes, int minGap)
    {
        if (!MissedChoices.Contains(t.Missed)) return "Diese Einstellung gibt es nicht.";
        switch (t.Schedule)
        {
            case Every:
                if (t.Every is < MinEvery or > MaxEvery) return "Der Abstand liegt zwischen 15 Minuten und 31 Tagen.";
                return NoDays(t) ? "Bitte mindestens einen Wochentag wählen." : null;
            case Once: return t.OnceAt is null ? "Bitte Datum und Uhrzeit angeben." : null;
            case None: return null;
            case Timed: break;
            default: return "Diesen Zeitplan gibt es nicht.";
        }
        if (t.Times.Count is < 1 || t.Times.Count > maxTimes || t.Times.Exists(x => x is < 0 or >= Day)) return $"Bitte 1 bis {maxTimes} gültige Uhrzeiten angeben.";
        var times = t.Times.Order().ToList();
        if (times.Distinct().Count() < times.Count) return "Jede Uhrzeit darf nur einmal vorkommen.";
        // Auch über Mitternacht hinweg: 23:00 und 00:30 liegen zu dicht beieinander.
        if (minGap > 0 && times.Count > 1 && times.Select((x, i) => (times[(i + 1) % times.Count] - x + Day) % Day).Any(gap => gap < minGap)) return "Zwischen zwei Uhrzeiten müssen mindestens zwei Stunden liegen.";
        return t.Repeat switch
        {
            MaintenanceWindows.Daily => null,
            MaintenanceWindows.Weekly => NoDays(t) ? "Bitte mindestens einen Wochentag wählen." : null,
            MaintenanceWindows.Monthly when t.MonthWeek != 0 => t.MonthWeek is < 0 or > LastWeek || !Enumerable.Range(0, 7).Any(d => t.Days == 1 << d) ? "Bitte einen Wochentag im Monat wählen." : null,
            MaintenanceWindows.Monthly => t.MonthDay is < 1 or > MaintenanceWindows.MaxMonthDay ? $"Der Tag im Monat liegt zwischen 1 und {MaintenanceWindows.MaxMonthDay}." : null,
            _ => "Diese Wiederholung gibt es nicht.",
        };
    }

    private static bool NoDays(ITimetable t) => (t.Days & MaintenanceWindows.EveryDay) == 0 || t.Days is < 0 or > MaintenanceWindows.EveryDay;

    // ---------- In Worten ----------

    private static readonly string[] DayNames = ["Montag", "Dienstag", "Mittwoch", "Donnerstag", "Freitag", "Samstag", "Sonntag"];
    /// <summary>Ein einzelner Tag ausgeschrieben, mehrere kurz.</summary>
    private static string DaysText(int days) => int.PopCount(days) == 1 && int.TrailingZeroCount(days) < 7 ? DayNames[int.TrailingZeroCount(days)] : MaintenanceWindows.DaysText(days);

    /// <summary>„Jede Stunde“, „Alle 90 Minuten“ oder „Alle 2 Tage“.</summary>
    public static string EveryText(int minutes) => minutes switch
    {
        60 => "Jede Stunde", Day => "Jeden Tag",
        _ when minutes % Day == 0 => $"Alle {minutes / Day} Tage",
        _ when minutes % 60 == 0 => $"Alle {minutes / 60} Stunden",
        _ => $"Alle {minutes} Minuten",
    };

    /// <summary>Zeitplan in Worten, zum Beispiel „Montag bis Freitag um 02:00 Uhr“ oder „Alle 4 Stunden, ab Systemstart“.</summary>
    public static string Text(ITimetable t) => t.Schedule switch
    {
        Every => EveryText(t.Every) + (t.FromBoot ? ", ab Systemstart" : "") + ((t.Days & MaintenanceWindows.EveryDay) == MaintenanceWindows.EveryDay ? "" : $", {DaysText(t.Days)}"),
        Once => $"Einmalig am {t.OnceAt:dd.MM.yyyy} um {t.OnceAt:HH:mm} Uhr",
        None => t.AtBoot ? "Beim Systemstart" : "Kein Zeitplan",
        _ => (t.Repeat switch
        {
            MaintenanceWindows.Monthly when t.MonthWeek > 0 => $"Am {Weeks.FirstOrDefault(w => w.Key == t.MonthWeek.ToString()).Label} {DaysText(t.Days)} im Monat", MaintenanceWindows.Monthly => $"Am {t.MonthDay}. im Monat", MaintenanceWindows.Daily => "Täglich", _ => DaysText(t.Days),
        }) + $" um {string.Join(", ", t.Times.Order().Select(MaintenanceWindows.TimeText))} Uhr",
    };

    // ---------- Termine ----------

    /// <param name="Until">Bis dahin darf der Durchgang noch beginnen.</param>
    public readonly record struct Slot(DateTimeOffset Start, DateTimeOffset Until);

    private static bool OnDay(ITimetable t, DateTime day) => (t.Days & 1 << ((int)day.DayOfWeek + 6) % 7) != 0;

    private static bool InMonth(ITimetable t, DateTime day) => t.MonthWeek switch
    {
        0 => day.Day == t.MonthDay,
        _ when !OnDay(t, day) => false,
        LastWeek => day.AddDays(7).Month != day.Month,
        _ => (day.Day - 1) / 7 + 1 == t.MonthWeek,
    };

    /// <summary>Alle Termine von gestern an, der früheste zuerst. Wird Verpasstes bis zum nächsten Termin nachgeholt, auch die davor.</summary>
    private static IEnumerable<Slot> Around(ITimetable t, TimeZoneInfo zone, DateTimeOffset now, DateTimeOffset? boot) => t.Schedule switch
    {
        Timed => Clock(t, zone, now),
        // Nennt ein Gerät seinen Start nicht, gelten die festen Zeiten.
        Every => t.FromBoot && boot is { } started ? SinceBoot(t, zone, now, started) : Spread(t, zone, now),
        Once when t.OnceAt is { } at && ScheduleZones.ToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), zone) is var start => [new(start, start + (t.Missed == Skip ? Window : OnceLimit))],
        _ => [],
    };

    private static IEnumerable<Slot> Clock(ITimetable t, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var times = t.Times.Order().ToList();
        List<(DateTimeOffset At, DateTime Day)> starts = [];
        for (var i = t.Missed == UntilNext ? -35 : -1; i <= 62; i++)
        {
            var day = today.AddDays(i);
            if (t.Repeat == MaintenanceWindows.Weekly && !OnDay(t, day) || t.Repeat == MaintenanceWindows.Monthly && !InMonth(t, day)) continue;
            starts.AddRange(times.Select(x => (ScheduleZones.ToUtc(day.AddMinutes(x), zone), day)));
        }
        for (var i = 0; i < starts.Count; i++)
        {
            var (start, day) = starts[i];
            var next = i + 1 < starts.Count ? starts[i + 1].At : start + Window;
            var midnight = ScheduleZones.ToUtc(day.AddDays(1), zone);
            yield return new(start, t.Missed switch { UntilNext => next, SameDay => next < midnight ? next : midnight, _ => start + Window });
        }
    }

    /// <summary>Ein Abstand kommt bald wieder. Nur wenn mehr als ein Tag dazwischen liegt, holt Bastion ihn bis zum nächsten Mal nach.</summary>
    private static Slot SlotOf(ITimetable t, DateTimeOffset start)
    {
        var gap = TimeSpan.FromMinutes(t.Every);
        return new(start, start + (t.Every > Day || gap < Window ? gap : Window));
    }

    /// <summary>Feste Zeiten über den Tag, von Mitternacht an. Bei mehr als einem Tag Abstand zählen die Tage ab einem festen Montag, damit alle Geräte zur selben Zeit dran sind.</summary>
    private static IEnumerable<Slot> Spread(ITimetable t, TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        IEnumerable<DateTime> starts;
        if (t.Every > Day)
        {
            var passed = (long)((local - Origin).TotalMinutes / t.Every);
            // Der Abstand trifft vielleicht wochenlang keinen gewählten Wochentag.
            starts = Enumerable.Range(-1, 60).Select(i => Origin.AddMinutes((passed + i) * t.Every));
        }
        else starts = Enumerable.Range(-1, 10).Select(i => local.Date.AddDays(i)).SelectMany(day => Enumerable.Range(0, (Day + t.Every - 1) / t.Every).Select(i => day.AddMinutes(i * t.Every)));
        // Wird die Uhr umgestellt, fallen zwei Zeiten zusammen.
        return starts.Where(at => OnDay(t, at)).Select(at => ScheduleZones.ToUtc(at, zone)).Distinct().Order().Select(at => SlotOf(t, at));
    }

    private static IEnumerable<Slot> SinceBoot(ITimetable t, TimeZoneInfo zone, DateTimeOffset now, DateTimeOffset boot)
    {
        var passed = Math.Max(0, (long)((now - boot).TotalMinutes / t.Every));
        // Neun Tage reichen, um den nächsten gewählten Wochentag zu finden, bei großen Abständen dauert es länger.
        var ahead = Math.Max(60, 9 * Day / t.Every);
        for (var i = Math.Max(1, passed - 1); i <= passed + ahead; i++)
        {
            var at = boot.AddMinutes(i * t.Every);
            if (OnDay(t, TimeZoneInfo.ConvertTime(at, zone).DateTime)) yield return SlotOf(t, at);
        }
    }

    /// <summary>Der Termin, der gerade läuft.</summary>
    /// <param name="serverStart">Davor lief Bastion nicht, solche Termine holt es länger nach.</param>
    /// <param name="boot">Letzter Start des Geräts, für „ab Systemstart“.</param>
    public static Slot? Current(ITimetable t, TimeZoneInfo zone, DateTimeOffset now, DateTimeOffset serverStart, DateTimeOffset? boot)
        => Around(t, zone, now, boot).Select(s => t.Schedule != Every && s.Start < serverStart && s.Until < s.Start + Late ? s with { Until = s.Start + Late } : s).Where(s => s.Start <= now && s.Until > now).Select(s => (Slot?)s).LastOrDefault();

    public static DateTimeOffset? Next(ITimetable t, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset? boot) => Around(t, zone, after, boot).Where(s => s.Start > after).Select(s => (DateTimeOffset?)s.Start).FirstOrDefault();
}
