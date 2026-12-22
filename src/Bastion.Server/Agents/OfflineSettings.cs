using System.Diagnostics;
using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Globale Fristen für fehlende Server (ab 0.47.0). Liegen im Speicher, weil jede Geräteliste sie braucht.</summary>
public sealed class OfflineSettings
{
    public const int DefaultWarn = 5, DefaultFault = 10, Min = 2, Max = 1440;
    private const string WarnKey = "offline.warn_minutes", FaultKey = "offline.fault_minutes";

    // Start des Prozesses, nicht des ersten Zugriffs: Die Frist nach einem Neustart von Bastion läuft ab hier.
    private static readonly DateTimeOffset ServerStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    private volatile OfflineRules _current = Rules(DefaultWarn, DefaultFault);
    public OfflineRules Current => _current;

    private static OfflineRules Rules(int warn, int fault) => new(TimeSpan.FromMinutes(warn), TimeSpan.FromMinutes(fault), ServerStart);

    /// <summary>Fehlertext oder null. Gleiche Werte sind erlaubt: Dann gibt es ohne Warnung gleich die Störung.</summary>
    public static string? Validate(int warn, int fault)
        => warn is < Min or > Max || fault is < Min or > Max ? $"Bitte Werte von {Min} bis {Max} Minuten angeben."
            : fault < warn ? "Die Störung darf nicht vor der Warnung kommen." : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var values = await db.Settings.AsNoTracking().Where(s => s.Key == WarnKey || s.Key == FaultKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        int Read(string key, int fallback) => int.TryParse(values.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : fallback;
        var (warn, fault) = (Read(WarnKey, DefaultWarn), Read(FaultKey, DefaultFault));
        if (Validate(warn, fault) is null) _current = Rules(warn, fault);
    }

    public async Task SaveAsync(BastionDbContext db, int warn, int fault, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (WarnKey, warn), (FaultKey, fault) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        _current = Rules(warn, fault);
    }
}
