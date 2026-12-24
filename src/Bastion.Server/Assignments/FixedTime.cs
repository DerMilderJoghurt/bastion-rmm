using System.Globalization;

namespace Bastion.Server.Assignments;

/// <summary>
/// Feste Uhrzeit für etwas Wiederkehrendes (ab 0.70.4), gemeinsam für den Schwachstellen-Scan und den vollen Inventar-Abgleich. Gilt erst ab
/// täglichem Abstand und in der Zeitzone für Zeitpläne des Geräts.
/// </summary>
/// <param name="Minute">Minute des Tages, 0 bis 1439.</param>
/// <param name="CatchUp">Nachholen, sobald das Gerät online ist. Sonst am nächsten Tag zur selben Uhrzeit.</param>
public readonly record struct FixedTime(int Minute, bool CatchUp)
{
    public const int MinHours = 24;
    /// <summary>So lange nach der Uhrzeit gilt ein Gerät ohne Nachholen noch als pünktlich.</summary>
    public static readonly TimeSpan Punctual = TimeSpan.FromMinutes(30);
    /// <summary>Nicht alle Geräte zur selben Minute.</summary>
    public const int SpreadMinutes = 10;

    /// <summary>„07:30“ in Minuten, null = keine Uhrzeit.</summary>
    public static int? Parse(string? text) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.Hour * 60 + t.Minute : null;
    public static string Text(int minute) => $"{minute / 60:00}:{minute % 60:00}";
    public static TimeSpan Offset(Guid agent) => TimeSpan.FromMinutes(agent.ToByteArray()[15] % SpreadMinutes);

    /// <summary>Wann es das nächste Mal so weit ist. Ein Zeitpunkt, der nicht nach <paramref name="now"/> liegt, heißt: jetzt.</summary>
    /// <param name="last">Wann es zuletzt fertig war. Zählt zu dem Tag, dessen Uhrzeit davor lag, auch wenn es später nachgeholt wurde.</param>
    public DateTimeOffset Next(DateTimeOffset last, int hours, DateTimeOffset now, TimeZoneInfo zone, TimeSpan offset)
    {
        var local = TimeZoneInfo.ConvertTime(last - offset, zone).DateTime;
        var day = local.Date.AddMinutes(Minute) <= local ? local.Date : local.Date.AddDays(-1);
        day = day.AddDays(Math.Max(1, (int)Math.Round(hours / 24.0)));
        var due = At(day, zone, offset);
        if (CatchUp || now <= due + Punctual) return due;
        for (day = TimeZoneInfo.ConvertTime(now, zone).Date; ; day = day.AddDays(1))
            if (At(day, zone, offset) is var next && now <= next + Punctual) return next;
    }

    private DateTimeOffset At(DateTime day, TimeZoneInfo zone, TimeSpan offset) => ScheduleZones.ToUtc(day.AddMinutes(Minute), zone) + offset;
}

/// <summary>Auswahl der Uhrzeit in einem Formular, siehe _When.cshtml.</summary>
/// <param name="Every">Name des Feldes mit dem Abstand in Stunden.</param>
/// <param name="Window">Bietet auch ein Zeitfenster an.</param>
public sealed record WhenPick(string Every, bool Window, int From, int To, int? At, bool CatchUp)
{
    public string Mode => At is not null ? "fixed" : From != To ? "window" : "any";
    public string Time => At is { } at ? FixedTime.Text(at) : "";
}
