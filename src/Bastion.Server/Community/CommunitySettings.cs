using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

/// <summary>Einstellungen der Community (ab 0.111.0).</summary>
public sealed class CommunitySettings
{
    /// <summary>Bis zur 0.112.0 in Stunden, gilt nur noch, solange <see cref="MinutesKey"/> fehlt.</summary>
    private const string HoursKey = "community.hours";
    private const string MinutesKey = "community.minutes", OwnKey = "community.own";
    public const int Min = 5, Max = 720 * 60, Standard = 24 * 60;
    public static readonly IReadOnlyList<int> Choices = [0, 15, 30, 60, 120, 360, 720, 1440, 4320, 10080];
    /// <summary>
    /// GitHub beantwortet ohne Token nur 60 Anfragen je Stunde und Internetanschluss, und Bastion fragt dort auch nach Updates. Höchstens die Hälfte davon ist für die Listen.
    /// </summary>
    private const int FreeAnHour = 30;

    /// <summary>So oft holt Bastion die Liste von GitHub, in Minuten. 0 = nur von Hand.</summary>
    public int Minutes { get; private set; } = Standard;
    /// <summary>Benutzer mit dem Recht dazu dürfen ihr eigenes GitHub-Konto verbinden.</summary>
    public bool OwnAccounts { get; private set; }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == HoursKey || s.Key == MinutesKey || s.Key == OwnKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Minutes = int.TryParse(rows.GetValueOrDefault(MinutesKey), out var minutes) ? Fit(minutes) : int.TryParse(rows.GetValueOrDefault(HoursKey), out var hours) ? Fit(Math.Clamp(hours, 0, 720) * 60) : Standard;
        OwnAccounts = rows.GetValueOrDefault(OwnKey) == "true";
    }

    public async Task SaveAsync(BastionDbContext db, int minutes, bool own, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (MinutesKey, (minutes = Fit(minutes)).ToString(System.Globalization.CultureInfo.InvariantCulture)), (OwnKey, own ? "true" : "false") })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new() { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        (Minutes, OwnAccounts) = (minutes, own);
    }

    private static int Fit(int minutes) => minutes <= 0 ? 0 : Math.Clamp(minutes, Min, Max);

    /// <summary>Abstand, der wirklich gilt: Mit vielen Sammlungen ohne Token wird er größer, damit GitHub nicht sperrt.</summary>
    /// <param name="free">Listen ohne Token.</param>
    public static TimeSpan Pace(int minutes, int free) => TimeSpan.FromMinutes(Math.Max(minutes, free * 60.0 / FreeAnHour));
}
