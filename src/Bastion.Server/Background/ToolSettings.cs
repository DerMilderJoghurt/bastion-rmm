using System.Globalization;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Background;

/// <summary>Wie oft Geräte nach neueren Fassungen der Werkzeuge im Hintergrundmodus sehen (ab 0.70.4). Geprüft wird beim Start eines Werkzeugs.</summary>
public sealed class ToolSettings
{
    private const string Key = "background.tools.days";
    public const int DefaultDays = 30, MaxDays = 365;
    public static readonly IReadOnlyList<int> Choices = [0, 1, 7, 14, 30, 90, BackgroundLaunch.OnlyByHand];

    /// <summary>0 = bei jedem Start, <see cref="BackgroundLaunch.OnlyByHand"/> = nur per Knopf.</summary>
    public int Days { get; private set; } = DefaultDays;

    public static bool IsValid(int days) => days is >= BackgroundLaunch.OnlyByHand and <= MaxDays;
    public static string Text(int days) => days switch { BackgroundLaunch.OnlyByHand => "Nur über den Knopf", 0 => "Bei jedem Start", 1 => "Täglich", _ => $"Alle {days} Tage" };

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Days = int.TryParse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct), CultureInfo.InvariantCulture, out var days) && IsValid(days) ? days : DefaultDays;

    public async Task SaveAsync(BastionDbContext db, int days, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = days.ToString(CultureInfo.InvariantCulture);
        await db.SaveChangesAsync(ct);
        Days = days;
    }
}
