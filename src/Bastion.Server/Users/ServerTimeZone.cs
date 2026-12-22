using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Users;

/// <summary>
/// Zeitzone für Anzeige und Zeitfenster (ab 0.64.0). In Bastion gewählt geht sie der Variable TZ des Containers vor. Sie gilt für den ganzen
/// Prozess, damit <see cref="TimeZoneInfo.Local"/> und alle Umrechnungen in Ortszeit überall dasselbe liefern.
/// </summary>
public static partial class ServerTimeZone
{
    private const string SettingKey = "server.timezone";

    [GeneratedRegex(@"^(UTC|[A-Za-z_]+(/[A-Za-z0-9_+\-]+){1,2})$")]
    private static partial Regex IanaName();

    public static string Current => TimeZoneInfo.Local.Id;

    public static bool IsValid(string? id) => id is { Length: <= 64 } && IanaName().IsMatch(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out _);

    /// <summary>Zur Auswahl: die üblichen und auf jeden Fall die gerade geltende.</summary>
    public static IEnumerable<string> Choices => Pages.Devices.DetailsModel.TimeZones.Concat(IsValid(Current) ? [Current] : []).Distinct();

    public static async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        if (await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct) is { } id && IsValid(id)) Apply(id);
    }

    public static async Task SaveAsync(BastionDbContext db, string id, CancellationToken ct)
    {
        if (!IsValid(id)) throw new ArgumentException("Unbekannte Zeitzone.", nameof(id));
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = id;
        await db.SaveChangesAsync(ct);
        Apply(id);
    }

    internal static void Apply(string id)
    {
        Environment.SetEnvironmentVariable("TZ", id);
        TimeZoneInfo.ClearCachedData();
    }
}
