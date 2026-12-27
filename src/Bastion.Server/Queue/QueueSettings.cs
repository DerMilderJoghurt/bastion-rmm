using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Queue;

/// <summary>Wie lange vorgemerkte Aufträge auf ein Gerät warten (ab 0.70.4).</summary>
public sealed class QueueSettings
{
    private const string DaysKey = "queue.days";
    public const int DefaultDays = 30, MaxDays = 365;
    public static readonly IReadOnlyList<int> DayChoices = [1, 3, 7, 14, 30, 60, 90];

    public int Days { get; private set; } = DefaultDays;
    public TimeSpan Lifetime => TimeSpan.FromDays(Days);

    public static string DaysText(int days) => days == 1 ? "1 Tag" : $"{days} Tage";

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Set(int.TryParse(await db.Settings.AsNoTracking().Where(s => s.Key == DaysKey).Select(s => s.Value).FirstOrDefaultAsync(ct), out var days) ? days : DefaultDays);

    public static bool IsValid(int days) => days is >= 1 and <= MaxDays;

    public async Task SaveAsync(BastionDbContext db, int days, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == DaysKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = DaysKey });
        row.Value = days.ToString(CultureInfo.InvariantCulture);
        await db.SaveChangesAsync(ct);
        Set(days);
    }

    internal void Set(int days) => Days = IsValid(days) ? days : DefaultDays;
}
