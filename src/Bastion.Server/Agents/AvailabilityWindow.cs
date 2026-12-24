using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Welchen Zeitraum die Verfügbarkeit am Gerät zeigt (ab 0.70.2): Zeitstrahl in Stunden, Kästchen und Prozentwert in Tagen.</summary>
public sealed class AvailabilityWindow
{
    private const string HoursKey = "availability.hours", DaysKey = "availability.days";
    public const int DefaultHours = 24, MaxHours = 720, DefaultDays = AvailabilityReport.DefaultDays, MaxDays = 180;
    public static readonly IReadOnlyList<int> HourChoices = [6, 12, 24, 48, 168], DayChoices = [7, 14, 30, 60, 90];

    private volatile int _hours = DefaultHours, _days = DefaultDays;
    public int Hours => _hours;
    public int Days => _days;

    public static bool IsValid(int hours, int days) => hours is >= 1 and <= MaxHours && days is >= 1 and <= MaxDays;

    /// <summary>„24 Stunden“, „7 Tage“</summary>
    public static string HoursText(int hours) => hours == 1 ? "1 Stunde" : hours > 48 && hours % 24 == 0 ? DaysText(hours / 24) : $"{hours} Stunden";
    public static string DaysText(int days) => days == 1 ? "1 Tag" : $"{days} Tage";
    /// <summary>„Letzte 24 Stunden“, „Letzte Stunde“</summary>
    public static string Last(string text) => text switch { "1 Stunde" => "Letzte Stunde", "1 Tag" => "Letzter Tag", _ => "Letzte " + text };
    /// <summary>„in den letzten 30 Tagen“</summary>
    public static string InDays(int days) => days == 1 ? "am letzten Tag" : $"in den letzten {days} Tagen";

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var saved = await db.Settings.AsNoTracking().Where(s => s.Key == HoursKey || s.Key == DaysKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        int Read(string key, int standard) => int.TryParse(saved.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : standard;
        Set(Read(HoursKey, DefaultHours), Read(DaysKey, DefaultDays));
    }

    public async Task SaveAsync(BastionDbContext db, int hours, int days, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (HoursKey, hours), (DaysKey, days) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        Set(hours, days);
    }

    internal void Set(int hours, int days) => (_hours, _days) = IsValid(hours, days) ? (hours, days) : (DefaultHours, DefaultDays);
}
