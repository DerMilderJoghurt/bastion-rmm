using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Queue;

/// <summary>Wie lange vorgemerkte Aufträge auf ein Gerät warten (ab 0.70.4).</summary>
public sealed class QueueSettings
{
    private const string DaysKey = "queue.days", RestartKey = "queue.restart.hours";
    public const int DefaultDays = 30, MaxDays = 365, DefaultRestartHours = 24, MaxRestartHours = 24 * 30;
    public static readonly IReadOnlyList<int> DayChoices = [1, 3, 7, 14, 30, 60, 90], RestartChoices = [1, 4, 12, 24, 48, 168];

    public int Days { get; private set; } = DefaultDays;
    /// <summary>Ein Neustart, den gestern jemand wollte, stört heute eher. Deshalb die eigene, kürzere Frist.</summary>
    public int RestartHours { get; private set; } = DefaultRestartHours;

    public TimeSpan For(string kind) => kind == Shared.Contracts.AgentActions.Restart ? TimeSpan.FromHours(RestartHours) : TimeSpan.FromDays(Days);

    public static string DaysText(int days) => days == 1 ? "1 Tag" : $"{days} Tage";
    public static string HoursText(int hours) => hours == 1 ? "1 Stunde" : hours > 24 && hours % 24 == 0 ? DaysText(hours / 24) : $"{hours} Stunden";

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == DaysKey || s.Key == RestartKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Set(int.TryParse(rows.GetValueOrDefault(DaysKey), out var days) ? days : DefaultDays, int.TryParse(rows.GetValueOrDefault(RestartKey), out var hours) ? hours : DefaultRestartHours);
    }

    public static bool IsValid(int days, int restartHours) => days is >= 1 and <= MaxDays && restartHours is >= 1 and <= MaxRestartHours;

    public async Task SaveAsync(BastionDbContext db, int days, int restartHours, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (DaysKey, days), (RestartKey, restartHours) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        Set(days, restartHours);
    }

    internal void Set(int days, int restartHours)
        => (Days, RestartHours) = (days is >= 1 and <= MaxDays ? days : DefaultDays, restartHours is >= 1 and <= MaxRestartHours ? restartHours : DefaultRestartHours);
}
