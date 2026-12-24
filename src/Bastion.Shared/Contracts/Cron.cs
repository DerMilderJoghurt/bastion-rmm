using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Cronjob anlegen oder ändern (ab 0.79.0).</summary>
/// <param name="File">Datei, in der die Zeile steht, null = neu.</param>
/// <param name="Line">Bisherige Zeile: Steht sie nicht mehr so da, ändert der Agent nichts.</param>
/// <param name="WasOn">Die bisherige Zeile war eingeschaltet.</param>
/// <param name="User">Unter wem der Befehl läuft. Neue Jobs kommen in die Tabelle dieses Benutzers.</param>
/// <param name="Comment">Steht als Kommentar über der Zeile.</param>
public sealed record CronOrder(string? File, string? Line, bool WasOn, string User, string When, string Command, string? Comment, bool Enabled)
{
    public const int MaxCommand = 900, MaxComment = 200;

    public string? Error()
        => CronExpression.Error(When) is { } bad ? bad
            : Command.Trim().Length == 0 ? "Der Befehl fehlt."
            : Command.Length > MaxCommand ? $"Der Befehl darf höchstens {MaxCommand} Zeichen haben. Leg für längere Abläufe ein Skript an."
            : Command.Any(char.IsControl) || Comment?.Any(char.IsControl) == true ? "Befehl und Kommentar dürfen keine Zeilenumbrüche und Steuerzeichen enthalten."
            : Comment?.Length > MaxComment ? $"Der Kommentar darf höchstens {MaxComment} Zeichen haben."
            : !Regex.IsMatch(User, @"^[a-z_][a-z0-9_.\-]{0,31}\$?$", RegexOptions.IgnoreCase) ? "Der Benutzer fehlt." : null;
}

/// <summary>Womit sich ein Cronjob anlegen lässt (ab 0.79.0).</summary>
/// <param name="Cron">Auf dem Gerät gibt es cron.</param>
public sealed record CronDetailDto(IReadOnlyList<string> Users, bool Cron);

/// <summary>Zeitplan in der Schreibweise von cron, für Agent, Server und Tests gleich.</summary>
public sealed class CronExpression
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    private static readonly string[] Weekdays = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
    private readonly bool[] _minutes, _hours, _days, _months, _weekdays;
    // Sind Tag und Wochentag beide eingeschränkt, reicht cron eines von beiden.
    private readonly bool _anyDay, _anyWeekday;

    private CronExpression(bool[] minutes, bool[] hours, bool[] days, bool[] months, bool[] weekdays, bool anyDay, bool anyWeekday)
        => (_minutes, _hours, _days, _months, _weekdays, _anyDay, _anyWeekday) = (minutes, hours, days, months, weekdays, anyDay, anyWeekday);

    public static CronExpression? Parse(string when)
    {
        when = when.Trim().ToLowerInvariant() switch
        {
            "@hourly" => "0 * * * *", "@daily" or "@midnight" => "0 0 * * *", "@weekly" => "0 0 * * 0", "@monthly" => "0 0 1 * *", "@yearly" or "@annually" => "0 0 1 1 *", var other => other,
        };
        var f = when.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (f.Length != 5) return null;
        if (Field(f[0], 0, 59, null) is not { } minutes || Field(f[1], 0, 23, null) is not { } hours || Field(f[2], 1, 31, null) is not { } days || Field(f[3], 1, 12, Months) is not { } months || Field(f[4], 0, 7, Weekdays) is not { } weekdays) return null;
        weekdays[0] |= weekdays[7];
        return new(minutes, hours, days, months, weekdays, f[2][0] == '*', f[4][0] == '*');
    }

    /// <returns>null = in Ordnung.</returns>
    public static string? Error(string when)
    {
        when = when.Trim();
        if (when.Equals("@reboot", StringComparison.OrdinalIgnoreCase) || Parse(when) is { } e && e.Next(new DateTime(2027, 1, 1)) is not null) return null;
        var f = when.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (when.StartsWith('@')) return "Diese Kurzform kennt cron nicht. Es gibt @reboot, @hourly, @daily, @weekly, @monthly und @yearly.";
        if (f.Length != 5) return "Der Zeitplan braucht fünf Angaben: Minute, Stunde, Tag, Monat, Wochentag.";
        var (names, from, to) = (new[] { "Minute", "Stunde", "Tag", "Monat", "Wochentag" }, new[] { 0, 0, 1, 1, 0 }, new[] { 59, 23, 31, 12, 7 });
        for (var i = 0; i < 5; i++) if (Field(f[i], from[i], to[i], i == 3 ? Months : i == 4 ? Weekdays : null) is null) return $"{names[i]} „{f[i]}“ geht nicht, erlaubt ist {from[i]} bis {to[i]}.";
        return "Diesen Tag gibt es nie.";
    }

    private static bool[]? Field(string text, int from, int to, string[]? names)
    {
        var set = new bool[to + 1];
        foreach (var part in text.Split(','))
        {
            var (range, step) = part.Split('/') switch { [var r] => (r, 1), [var r, var s] when int.TryParse(s, out var n) && n > 0 => (r, n), _ => ("", 0) };
            int low, high;
            if (range == "*") (low, high) = (from, to == 7 ? 6 : to);
            else if (range.Split('-') is [var a, var b]) (low, high) = (Value(a), Value(b));
            else { low = Value(range); high = part.Contains('/') ? to : low; }
            if (step == 0 || low < from || high > to || low > high) return null;
            for (var i = low; i <= high; i += step) set[i] = true;
        }
        return set;
        int Value(string s) => int.TryParse(s, out var n) && s.All(char.IsAsciiDigit) ? n : names is not null && Array.IndexOf(names, s.ToLowerInvariant()) is >= 0 and var i ? i + from : -1;
    }

    /// <summary>Nächster Zeitpunkt nach <paramref name="after"/>, null, wenn es in den nächsten acht Jahren keinen gibt.</summary>
    public DateTime? Next(DateTime after)
    {
        var at = new DateTime(after.Year, after.Month, after.Day, after.Hour, after.Minute, 0, after.Kind).AddMinutes(1);
        for (var end = at.AddYears(8); at < end;)
        {
            if (!_months[at.Month]) { at = new DateTime(at.Year, at.Month, 1, 0, 0, 0, at.Kind).AddMonths(1); continue; }
            var (day, weekday) = (_days[at.Day], _weekdays[(int)at.DayOfWeek]);
            if (!(_anyDay || _anyWeekday ? day && weekday : day || weekday)) { at = at.Date.AddDays(1); continue; }
            if (!_hours[at.Hour]) { at = at.Date.AddHours(at.Hour + 1); continue; }
            if (!_minutes[at.Minute]) { at = at.AddMinutes(1); continue; }
            return at;
        }
        return null;
    }

    public IReadOnlyList<DateTime> NextRuns(DateTime after, int count)
    {
        var runs = new List<DateTime>();
        while (runs.Count < count && Next(after) is { } next) runs.Add(after = next);
        return runs;
    }

    private static readonly string[] Days = ["So", "Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"];

    /// <summary>Übliche Zeitpläne als Text, alles andere bleibt in der Schreibweise von cron.</summary>
    public static string Describe(string when)
    {
        switch (when)
        {
            case "@reboot": return "Beim Start des Geräts";
            case "@hourly": return "Stündlich";
            case "@daily" or "@midnight": return "Täglich um 00:00";
            case "@weekly": return "Wöchentlich: So um 00:00";
            case "@monthly": return "Monatlich am 1. um 00:00";
            case "@yearly" or "@annually": return "Jährlich am 1. Januar";
        }
        var f = when.Split(' ');
        if (f.Length != 5) return when;
        var (minute, hour, day, month, weekday) = (f[0], f[1], f[2], f[3], f[4]);
        if (month != "*") return when;
        if (day == "*" && weekday == "*")
        {
            if (hour == "*" && minute == "*") return "Jede Minute";
            if (hour == "*" && Every(minute) is { } m) return $"Alle {m} Minuten";
            if (hour == "*" && int.TryParse(minute, out var at)) return at == 0 ? "Stündlich" : $"Stündlich, Minute {at}";
            if (Every(hour) is { } h && int.TryParse(minute, out _)) return $"Alle {h} Stunden, Minute {minute}";
        }
        if (!int.TryParse(minute, out var mm) || !hour.Split(',').All(x => int.TryParse(x, out _))) return when;
        var time = "um " + string.Join(", ", hour.Split(',').Select(h => $"{int.Parse(h):00}:{mm:00}"));
        if (day == "*" && weekday == "*") return "Täglich " + time;
        if (day == "*" && weekday == "1-5") return "Mo–Fr " + time;
        if (day == "*" && weekday.Split(',').All(w => int.TryParse(w, out var n) && n is >= 0 and <= 7)) return $"Wöchentlich: {string.Join(", ", weekday.Split(',').Select(w => Days[int.Parse(w)]))} {time}";
        return weekday == "*" && day.Split(',').All(d => int.TryParse(d, out _)) ? $"Monatlich am {string.Join(", ", day.Split(',').Select(d => d + "."))} {time}" : when;

        static int? Every(string field) => field.StartsWith("*/", StringComparison.Ordinal) && int.TryParse(field[2..], out var n) && n > 1 ? n : null;
    }
}
