using System.Globalization;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Upkeep;

/// <summary>
/// Protokolle der beiden Container für Einstellungen → „Wartung“ (ab 0.76.1), im Datenordner unter „logs“. Bastion schreibt sein eigenes selbst mit und holt das von
/// PostgreSQL über die Datenbankverbindung (<see cref="PostgresLog"/>). Ein Docker-Socket ist dafür nicht nötig.
/// </summary>
public sealed class ServerLogs(string folder) : ILoggerProvider
{
    public const string ServerKey = "bastion", DatabaseKey = "postgresql";
    private const string DaysKey = "serverlog.days", SizeKey = "serverlog.mb";
    public const int DefaultDays = 30, MaxDays = 365, DefaultMegaBytes = 100, MaxMegaBytes = 2000;
    public static readonly IReadOnlyList<int> DayChoices = [7, 14, 30, 60, 90, 180, 365], SizeChoices = [25, 50, 100, 250, 500, 1000];

    public string Folder => folder;
    public LogFiles Server { get; } = new(folder, ServerKey);
    public LogFiles Database { get; } = new(folder, DatabaseKey);
    public LogFiles? Find(string? key) => key switch { ServerKey => Server, DatabaseKey => Database, _ => null };

    private volatile int _days = DefaultDays, _megaBytes = DefaultMegaBytes;
    public int Days => _days;
    /// <summary>So viel darf jedes der beiden Protokolle belegen. Ein Fehler in Dauerschleife füllt so nicht den Datenträger.</summary>
    public int MegaBytes => _megaBytes;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var saved = await db.Settings.AsNoTracking().Where(s => s.Key == DaysKey || s.Key == SizeKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        int Read(string key, int otherwise) => int.TryParse(saved.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : otherwise;
        (_days, _megaBytes) = (Math.Clamp(Read(DaysKey, DefaultDays), 1, MaxDays), Math.Clamp(Read(SizeKey, DefaultMegaBytes), 5, MaxMegaBytes));
    }

    public static bool Allows(int days, int megaBytes) => days is >= 1 and <= MaxDays && megaBytes is >= 5 and <= MaxMegaBytes;

    public async Task SaveAsync(BastionDbContext db, int days, int megaBytes, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (DaysKey, days), (SizeKey, megaBytes) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value.ToString(CultureInfo.InvariantCulture);
        }
        await db.SaveChangesAsync(ct);
        (_days, _megaBytes) = (days, megaBytes);
        Clean();
    }

    public void Clean()
    {
        foreach (var log in new[] { Server, Database }) log.Clean(DateOnly.FromDateTime(DateTime.Now), Days, MegaBytes * 1024L * 1024);
    }

    public ILogger CreateLogger(string categoryName) => new Writer(Server, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public void Dispose()
    {
        Server.Close();
        Database.Close();
    }

    private sealed class Writer(LogFiles log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel < LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var now = DateTime.Now;
            log.Add(DateOnly.FromDateTime(now), $"{LogFiles.Head(now, logLevel)} {category}: {formatter(state, exception)}{(exception is null ? "" : "\n" + exception)}".TrimEnd().ReplaceLineEndings("\n    "));
        }
    }
}
