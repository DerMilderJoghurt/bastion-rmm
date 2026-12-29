using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Community;

/// <summary>Einstellungen der Community (ab 0.111.0).</summary>
public sealed class CommunitySettings
{
    private const string HoursKey = "community.hours", OwnKey = "community.own";
    public static readonly IReadOnlyList<int> Choices = [0, 1, 2, 6, 12, 24, 72, 168];

    /// <summary>So oft holt Bastion die Liste von GitHub, in Stunden. 0 = nur von Hand.</summary>
    public int Hours { get; private set; } = 24;
    /// <summary>Benutzer mit dem Recht dazu dürfen ihr eigenes GitHub-Konto verbinden.</summary>
    public bool OwnAccounts { get; private set; }

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var rows = await db.Settings.AsNoTracking().Where(s => s.Key == HoursKey || s.Key == OwnKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Hours = int.TryParse(rows.GetValueOrDefault(HoursKey), out var hours) && hours is >= 0 and <= 720 ? hours : 24;
        OwnAccounts = rows.GetValueOrDefault(OwnKey) == "true";
    }

    public async Task SaveAsync(BastionDbContext db, int hours, bool own, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (HoursKey, Math.Clamp(hours, 0, 720).ToString(System.Globalization.CultureInfo.InvariantCulture)), (OwnKey, own ? "true" : "false") })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new() { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        (Hours, OwnAccounts) = (Math.Clamp(hours, 0, 720), own);
    }
}
