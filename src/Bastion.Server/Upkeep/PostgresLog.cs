using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Bastion.Server.Upkeep;

/// <summary>
/// Holt das Protokoll von PostgreSQL über die Datenbankverbindung und legt es zu dem von Bastion (ab 0.76.1). Dafür muss PostgreSQL in Dateien schreiben, das schaltet
/// die docker-compose.yml ein: 24 Dateien, je Stunde eine, die nach einem Tag wieder von vorn beginnt. Aufbewahrt wird hier.
/// </summary>
public sealed partial class PostgresLog(IServiceScopeFactory scopes, ServerLogs logs, ILogger<PostgresLog> logger) : BackgroundService
{
    /// <summary>Zeilen für den Dienst „db“, genau wie in der docker-compose.yml. <c>tail</c> gibt alles weiter auch als Log des Containers aus.</summary>
    public const string Compose = """
            command:
              - sh
              - -c
              - |
                tail -q -n 0 -F $$(printf "$$PGDATA/log/postgresql-%02d.log " $$(seq 0 23)) 2>/dev/null &
                exec docker-entrypoint.sh postgres -c logging_collector=on -c log_filename=postgresql-%H.log \
                  -c log_rotation_age=60 -c log_rotation_size=0 -c log_truncate_on_rotation=on -c log_timezone=UTC
        """;

    /// <summary>Schaut niemand zu, reicht das. Wer die Ansicht offen hat, holt sich Neues sofort.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(30);
    private const int MaxRead = 4 * 1024 * 1024;

    /// <summary>Bis hierher ist alles geholt.</summary>
    /// <param name="Last">Zeitpunkt der letzten Meldung, wie PostgreSQL ihn schreibt.</param>
    internal sealed record Place(string File, long At, string Last);
    private sealed record LogFile(string Name, long Size);

    private readonly SemaphoreSlim _one = new(1, 1);
    private Place? _place;
    private string PlaceFile => Path.Combine(logs.Folder, "postgresql.json");

    /// <summary>Warum gerade nichts Neues kommt; null = alles in Ordnung.</summary>
    public string? Problem { get; private set; }
    /// <summary>PostgreSQL schreibt keine Dateien, die docker-compose.yml ist noch die alte.</summary>
    public bool Off { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CollectAsync(stoppingToken);
                logs.Clean();
                await Task.Delay(Pause, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }
    }

    public async Task CollectAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await CollectAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), ct);
            Problem = null;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege) { Problem = "Der Datenbank-Benutzer von Bastion darf das Protokoll von PostgreSQL nicht lesen."; }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            if (Problem is null) logger.LogWarning("Protokoll von PostgreSQL nicht geholt: {Message}", ex.Message);
            Problem = "Bastion konnte das Protokoll von PostgreSQL gerade nicht lesen.";
        }
        finally { _one.Release(); }
    }

    private async Task CollectAsync(BastionDbContext db, CancellationToken ct)
    {
        Off = await db.Database.SqlQueryRaw<string>("select current_setting('logging_collector') as \"Value\"").SingleAsync(ct) != "on";
        if (Off) return;
        _place ??= UpkeepFolders.Load<Place>(PlaceFile);
        // Die älteste zuerst. Was nach der letzten geholten Datei kam, ist neu.
        var files = await db.Database.SqlQueryRaw<LogFile>("select name, size from pg_ls_logdir() where name like '%.log' order by modification, name").ToListAsync(ct);
        var known = files.FindIndex(f => f.Name == _place?.File);
        foreach (var file in known < 0 ? files : files.Skip(known))
        {
            var from = file.Name == _place?.File && file.Size >= _place.At ? _place.At : 0;
            while (from < file.Size)
            {
                var bytes = await db.Database.SqlQueryRaw<byte[]>("select coalesce(pg_read_binary_file(current_setting('log_directory') || '/' || {0}, {1}, {2}, true), ''::bytea) as \"Value\"", file.Name, from, (long)MaxRead).SingleAsync(ct);
                // Eine angefangene Zeile bleibt für das nächste Mal, außer sie ist länger als alles, was auf einmal geht.
                var whole = Array.LastIndexOf(bytes, (byte)'\n') + 1;
                if (whole == 0) { if (bytes.Length < MaxRead) break; whole = bytes.Length; }
                var last = _place?.Last ?? "";
                foreach (var (at, day, entry) in Entries(Encoding.UTF8.GetString(bytes, 0, whole)))
                {
                    // Nach einem Neustart hängt PostgreSQL womöglich an eine Datei von gestern an. Deren alte Zeilen sind schon da.
                    if (from == 0 && string.CompareOrdinal(at, last) < 0) continue;
                    logs.Database.Add(day, entry);
                    last = at;
                }
                from += whole;
                _place = new(file.Name, from, last);
                UpkeepFolders.Save(PlaceFile, _place);
            }
        }
    }

    [GeneratedRegex(@"\A((\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)(?:\.\d+)?) (\S+) \[(\d+)\] (?:\S+ )*?([A-Z]+\d?):\s+(.*)\z")] private static partial Regex Head();

    /// <summary>Aus der Vorgabe von PostgreSQL wird die Schreibweise der anderen Protokolle. DETAIL, HINT und STATEMENT gehören zur Meldung davor.</summary>
    internal static IEnumerable<(string At, DateOnly Day, string Entry)> Entries(string text)
    {
        (string At, DateOnly Day, StringBuilder Text)? open = null;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Head().Match(line);
            var (kind, rest) = (m.Groups[5].Value, m.Groups[6].Value);
            var more = kind is "DETAIL" or "HINT" or "CONTEXT" or "STATEMENT" or "QUERY" or "LOCATION" or "BACKTRACE";
            if (!m.Success || more)
            {
                // Der Anfang fehlt, wenn die Zeilen davor schon beim letzten Mal kamen. Dann ist es eine eigene Meldung.
                if (open is not null) { open.Value.Text.Append("\n    ").Append(more ? $"{kind}: {rest}" : line.Trim()); continue; }
                if (!m.Success) continue;
            }
            if (open is { } done) yield return (done.At, done.Day, done.Text.ToString());
            var level = kind switch { "WARNING" => LogLevel.Warning, "ERROR" => LogLevel.Error, "FATAL" or "PANIC" => LogLevel.Critical, _ when kind.StartsWith("DEBUG", StringComparison.Ordinal) => LogLevel.Debug, _ => LogLevel.Information };
            var at = DateTime.ParseExact(m.Groups[2].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None);
            if (m.Groups[3].Value is "UTC" or "GMT") at = DateTime.SpecifyKind(at, DateTimeKind.Utc).ToLocalTime();
            open = (m.Groups[1].Value, DateOnly.FromDateTime(at), new StringBuilder($"{LogFiles.Head(at, level)} {kind} [{m.Groups[4].Value}]: {rest}"));
        }
        if (open is { } end) yield return (end.At, end.Day, end.Text.ToString());
    }
}
