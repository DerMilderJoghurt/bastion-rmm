using System.Globalization;
using Bastion.Sensors;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>
/// Nach dem Start eines Geräts warten seine Checks (ab 0.97.2), denn viele Dienste brauchen dann noch eine Weile. Gezählt wird ab dem Start des Geräts, nicht des Agents.
/// Netzwerkgeräte ohne Agent betrifft das nicht: Ihr Ping-Check soll auch dann gleich melden, wenn sie nicht wiederkommen.
/// </summary>
public sealed class StartDelay
{
    private const string Key = "checks.start_minutes";
    public const int Default = 10, Max = 240;
    /// <summary>0 = sofort.</summary>
    public static readonly IReadOnlyList<int> Choices = [0, 5, 10, 15, 20, 30, 60];
    /// <summary>Der Agent rechnet den Startzeitpunkt jedes Mal neu aus, dabei schwankt er etwas.</summary>
    private static readonly TimeSpan Same = TimeSpan.FromMinutes(2);

    private volatile int _minutes = Default;
    public int Minutes => _minutes;
    public TimeSpan Wait => TimeSpan.FromMinutes(_minutes);

    public static bool IsValid(int minutes) => minutes is >= 0 and <= Max;
    public static string Text(int minutes) => minutes switch { 0 => "Sofort", 1 => "1 Minute", 60 => "1 Stunde", _ when minutes % 60 == 0 => $"{minutes / 60} Stunden", _ => $"{minutes} Minuten" };

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => Set(int.TryParse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : Default);

    public async Task SaveAsync(BastionDbContext db, int minutes, CancellationToken ct)
    {
        if (await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct) is not { } row) db.Settings.Add(row = new SettingEntity { Key = Key });
        row.Value = minutes.ToString(CultureInfo.InvariantCulture);
        await db.SaveChangesAsync(ct);
        Set(minutes);
    }

    internal void Set(int minutes) => _minutes = IsValid(minutes) ? minutes : Default;

    /// <summary>Bis dahin warten die Checks, null = sie laufen.</summary>
    public DateTimeOffset? Until(DateTimeOffset? started, DateTimeOffset now) => started is { } at && at + Wait is var end && end > now ? end : null;

    /// <summary>Fiel die Messung in die Wartezeit? Das kommt vor, wenn der Agent nach dem Start schneller misst, als er Bastion erreicht.</summary>
    public bool Covers(DateTimeOffset started, DateTimeOffset measured) => measured >= started && measured < started + Wait;

    /// <summary>
    /// Wann das Gerät gestartet ist, nachdem es sich gemeldet hat. Der Startzeitpunkt vom Gerät gilt nur, wenn er sich wirklich geändert hat: Beim Schnellstart von Windows bleibt er
    /// gleich, dann zählt das Verbinden nach dem angekündigten Herunterfahren. Geht die Uhr des Geräts vor, zählt der Moment der Meldung.
    /// </summary>
    /// <param name="started">Bisheriger Stand.</param>
    /// <param name="known">Bisher gemeldeter Startzeitpunkt.</param>
    /// <param name="boot">Jetzt gemeldeter Startzeitpunkt.</param>
    public static DateTimeOffset? Started(DateTimeOffset? started, DateTimeOffset? known, DateTimeOffset? boot, DateTimeOffset now)
        => boot is not { } at || started is not null && known is { } was && (at - was).Duration() < Same ? started : at < now ? at : now;

    /// <summary>
    /// Wäre ein Check mit fester Uhrzeit in der Wartezeit dran? Nur dann nimmt ihn Bastion solange vom Gerät, er läuft danach sofort. Alle anderen bleiben dort, sonst liefen sie nach jedem Start außer der Reihe.
    /// </summary>
    /// <param name="last">Letzte Messung.</param>
    internal static bool Due(CheckEntity check, DateTimeOffset? last, DateTimeOffset started, DateTimeOffset end, IReadOnlyList<ZoneOffset> offsets)
        => check.DailyAt is not { Length: > 0 } daily || last is null || DailyClock.Last(end.UtcDateTime, daily, offsets) >= started.UtcDateTime || check.CatchUp && last < DailyClock.Last(started.UtcDateTime, daily, offsets);
}
