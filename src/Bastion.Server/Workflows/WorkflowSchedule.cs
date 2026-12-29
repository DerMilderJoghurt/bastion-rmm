using System.Globalization;
using System.Text.Json;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;

namespace Bastion.Server.Workflows;

/// <summary>Zeitplan eines Auslösers in der Ortszeit des Servers. Steht als JSON im Feld „plan“.</summary>
/// <param name="Mode">every (alle <paramref name="Minutes"/> Minuten), times (zu festen Uhrzeiten an <paramref name="Days"/>) oder month (am <paramref name="Day"/>. des Monats).</param>
/// <param name="Days">Wochentage als Bits, Montag = 1.</param>
public sealed record WorkflowSchedule(string Mode = "every", int Minutes = 360, IReadOnlyList<string>? Times = null, int Days = MaintenanceWindows.EveryDay, int Day = 1)
{
    public const int Least = 5, Most = 60 * 24 * 60;

    public static WorkflowSchedule? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<WorkflowSchedule>(json, WorkflowDefinition.Options); }
        catch (JsonException) { return null; }
    }
    public string Json() => JsonSerializer.Serialize(this, WorkflowDefinition.Options);

    private static int? Clock(string? text) => TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.Hour * 60 + t.Minute : null;
    private List<int> At => [.. (Times ?? []).Select(Clock).OfType<int>().Distinct().Order()];

    public string? Problem => Mode switch
    {
        "every" => Minutes is >= Least and <= Most ? null : $"Der Abstand muss zwischen {Least} Minuten und 60 Tagen liegen.",
        "times" => At.Count is 0 or > 24 ? "Trage beim Zeitplan mindestens eine Uhrzeit ein." : (Days & MaintenanceWindows.EveryDay) == 0 ? "Wähle beim Zeitplan mindestens einen Tag." : null,
        "month" => Day is < 1 or > 28 ? "Der Tag im Monat muss zwischen 1 und 28 liegen." : At.Count == 0 ? "Trage beim Zeitplan mindestens eine Uhrzeit ein." : null,
        _ => "Der Zeitplan fehlt.",
    };

    public string Text => Mode switch
    {
        "every" => Minutes % 1440 == 0 ? Minutes == 1440 ? "Jeden Tag" : $"Alle {Minutes / 1440} Tage" : Minutes % 60 == 0 ? Minutes == 60 ? "Jede Stunde" : $"Alle {Minutes / 60} Stunden" : $"Alle {Minutes} Minuten",
        "times" => $"{MaintenanceWindows.DaysText(Days)} um {string.Join(", ", At.Select(MaintenanceWindows.TimeText))} Uhr",
        _ => $"Am {Day}. jedes Monats um {string.Join(", ", At.Select(MaintenanceWindows.TimeText))} Uhr",
    };

    /// <summary>Der erste Termin nach <paramref name="after"/>.</summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone)
    {
        if (Problem is not null) return null;
        if (Mode == "every") return after.AddMinutes(Minutes);
        var local = TimeZoneInfo.ConvertTime(after, zone);
        for (var i = 0; i <= 62; i++)
        {
            var day = local.Date.AddDays(i);
            if (Mode == "month" ? day.Day != Day : (Days >> (((int)day.DayOfWeek + 6) % 7) & 1) == 0) continue;
            foreach (var minute in At) if (ScheduleZones.ToUtc(day.AddMinutes(minute), zone) is var at && at > after) return at;
        }
        return null;
    }
}
