using System.Collections.ObjectModel;
using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Packages;

/// <summary>
/// Wie oft Bastion die Paketkataloge neu holt (ab 0.106.0), je Quelle in Stunden. 0 = nur von Hand. Von Hand geht es immer, auch dazwischen.
/// Weitere Paketquellen haben keinen Katalog, dort sucht Bastion über ein Gerät.
/// </summary>
public sealed class CatalogPlan
{
    private const string Prefix = "packages.catalog.";
    public const int Default = 24, MaxHours = 30 * 24;
    public static readonly IReadOnlyList<int> Choices = [1, 2, 4, 6, 8, 12, 24, 0];
    /// <summary>Quellen mit einem Katalog, in der Reihenfolge der Oberfläche.</summary>
    public static readonly IReadOnlyList<string> Sources = ["winget", "brew", "apt", "dnf"];

    private volatile IReadOnlyDictionary<string, int> _hours = ReadOnlyDictionary<string, int>.Empty;

    public static bool Has(string source) => Sources.Contains(source);
    public static bool Valid(int hours) => hours is >= 0 and <= MaxHours;
    public static string Text(int hours) => Vulnerabilities.VulnFeeds.HoursText(hours);

    public int Hours(string source) => _hours.GetValueOrDefault(source, Default);

    /// <summary>Ist der nächste Abruf fällig? Der Server sieht alle fünf Minuten nach, deshalb zählt der Abstand etwas kürzer, sonst verschiebt er sich jedes Mal.</summary>
    /// <param name="last">Letzter Versuch, null = noch keiner.</param>
    /// <param name="failed">Der letzte Versuch ist gescheitert, dann geht es schon nach einer Stunde weiter.</param>
    public bool Due(string source, DateTimeOffset? last, bool failed, DateTimeOffset now)
        => Hours(source) is > 0 and var hours && (last is not { } at || now - at >= TimeSpan.FromHours(failed ? 1 : hours) - TimeSpan.FromMinutes(4));

    /// <summary>Wann der nächste Abruf ansteht. null = nur von Hand oder noch nie abgerufen.</summary>
    public DateTimeOffset? Next(string source, DateTimeOffset? last, bool failed) => Hours(source) is > 0 and var hours ? last?.AddHours(failed ? 1 : hours) : null;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Set((await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith(Prefix)).ToListAsync(ct)).Select(s => (s.Key[Prefix.Length..], int.TryParse(s.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ? hours : -1)));

    public async Task SaveAsync(BastionDbContext db, IReadOnlyDictionary<string, int> hours, CancellationToken ct)
    {
        var rows = await db.Settings.Where(s => s.Key.StartsWith(Prefix)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (source, value) in hours)
        {
            if (!rows.TryGetValue(Prefix + source, out var row)) db.Settings.Add(row = new SettingEntity { Key = Prefix + source });
            row.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        Set(hours.Select(h => (h.Key, h.Value)).Concat(_hours.Where(h => !hours.ContainsKey(h.Key)).Select(h => (h.Key, h.Value))));
    }

    internal void Set(IEnumerable<(string Source, int Hours)> hours) => _hours = hours.Where(h => Has(h.Source) && Valid(h.Hours)).ToDictionary(h => h.Source, h => h.Hours);
}
