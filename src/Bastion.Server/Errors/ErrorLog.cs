using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Errors;

/// <summary>
/// Sammelt Fehler im Speicher (ab 0.98.0), <see cref="ErrorLogWriter"/> trägt sie alle paar Sekunden ein. So bremst ein Fehler keine Anfrage, und auch ein Ausfall der
/// Datenbank steht hinterher im Protokoll. In der Demo bleibt es leer, dort gibt es erfundene Einträge.
/// </summary>
public sealed class ErrorLog(bool off = false)
{
    /// <summary>So viele Einträge gibt es höchstens, danach fällt der älteste heraus.</summary>
    public const int Max = 100;

    internal sealed class Waiting(ErrorFact fact)
    {
        public ErrorFact Last = fact;
        public List<ErrorWho> Who = [fact.Who];
        public long Count = 1;
        public DateTimeOffset FirstUtc = fact.AtUtc;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Waiting> _waiting = new(StringComparer.Ordinal);

    public void Add(ErrorFact fact)
    {
        if (off) return;
        var key = fact.Fingerprint;
        lock (_lock)
        {
            if (_waiting.TryGetValue(key, out var known)) { (known.Last, known.Who) = (fact, ErrorWho.Merge([fact.Who], known.Who)); known.Count++; return; }
            _waiting[key] = new(fact);
            Trim();
        }
    }

    private void Trim() { while (_waiting.Count > Max) _waiting.Remove(_waiting.MinBy(w => w.Value.Last.AtUtc).Key); }

    internal Dictionary<string, Waiting> Take()
    {
        lock (_lock)
        {
            var all = new Dictionary<string, Waiting>(_waiting, StringComparer.Ordinal);
            _waiting.Clear();
            return all;
        }
    }

    /// <summary>Ließ sich nicht speichern: für das nächste Mal behalten.</summary>
    internal void Return(Dictionary<string, Waiting> all)
    {
        lock (_lock)
        {
            foreach (var (key, old) in all)
            {
                if (_waiting.TryGetValue(key, out var now)) { now.Count += old.Count; now.FirstUtc = old.FirstUtc; now.Who = ErrorWho.Merge(now.Who, old.Who); }
                else _waiting[key] = old;
            }
            Trim();
        }
    }
}

/// <summary>Trägt gesammelte Fehler in die Datenbank ein und löscht, was zu viel ist.</summary>
public sealed class ErrorLogWriter(ErrorLog errors, IServiceScopeFactory scopes, ILogger<ErrorLogWriter> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _writing = new(1, 1);
    private bool _failing;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // Was niemand abfängt, beendet das Programm. Vorher kommt es noch ins Protokoll, falls die Datenbank antwortet.
        AppDomain.CurrentDomain.UnhandledException += OnCrash;
        TaskScheduler.UnobservedTaskException += OnLost;
        try
        {
            using var timer = new PeriodicTimer(Every);
            while (await timer.WaitForNextTickAsync(stop)) await FlushAsync(stop);
        }
        catch (OperationCanceledException) { }
        finally
        {
            AppDomain.CurrentDomain.UnhandledException -= OnCrash;
            TaskScheduler.UnobservedTaskException -= OnLost;
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await FlushAsync(limit.Token);
    }

    private void OnCrash(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not Exception ex) return;
        errors.Add(ErrorFact.Of(ErrorSources.Task, 0, "", "Bastion", ex, "", "", ErrorWho.Bastion, DateTimeOffset.UtcNow));
        try { Task.Run(() => FlushAsync(CancellationToken.None)).Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
    }

    private void OnLost(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        var ex = ErrorFact.Real(e.Exception);
        // Eine abgerissene Verbindung, auf die niemand mehr gewartet hat, ist Alltag.
        if (ErrorFact.IsStop(ex) || ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or System.Net.WebSockets.WebSocketException) return;
        errors.Add(ErrorFact.Of(ErrorSources.Task, 0, "", "Bastion", e.Exception, "", "", ErrorWho.Bastion, DateTimeOffset.UtcNow));
    }

    /// <summary>Alles Gesammelte sofort eintragen, etwa bevor jemand das Protokoll liest.</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        try { await _writing.WaitAsync(ct); } catch (OperationCanceledException) { return; }
        var all = errors.Take();
        try
        {
            if (all.Count == 0) return;
            await using var scope = scopes.CreateAsyncScope();
            await SaveAsync(scope.ServiceProvider.GetRequiredService<BastionDbContext>(), all, ct);
            if (_failing) logger.LogInformation("Fehler-Protokoll: Die Datenbank antwortet wieder, {Count} Einträge nachgetragen", all.Count);
            _failing = false;
        }
        catch (Exception ex)
        {
            errors.Return(all);
            // Ohne die Ausnahme selbst: Sie käme sonst als neuer Fehler wieder hier an.
            if (!_failing && !ct.IsCancellationRequested) logger.LogWarning("Fehler-Protokoll: Eintragen nicht möglich, Bastion versucht es weiter ({Reason})", ErrorFact.Real(ex)?.GetType().Name);
            _failing = true;
        }
        finally { _writing.Release(); }
    }

    private static async Task SaveAsync(BastionDbContext db, Dictionary<string, ErrorLog.Waiting> all, CancellationToken ct)
    {
        await NameDevicesAsync(db, all.Values, ct);
        var keys = all.Keys.ToList();
        var known = await db.ServerErrors.Where(e => keys.Contains(e.Fingerprint)).ToDictionaryAsync(e => e.Fingerprint, ct);
        foreach (var (key, w) in all)
        {
            var f = w.Last;
            if (!known.TryGetValue(key, out var row))
                db.ServerErrors.Add(row = new() { Id = Guid.NewGuid(), Fingerprint = key, Source = f.Source, Status = f.Status, Method = f.Method, Address = f.Address, Exception = f.Exception, Code = f.Code, FirstUtc = w.FirstUtc });
            row.Count += w.Count;
            (row.Message, row.Detail, row.LastUtc, row.Version, row.WhoJson) = (f.Message, f.Detail, f.AtUtc, AppInfo.Version, ErrorWho.Json(ErrorWho.Merge(w.Who, ErrorWho.Parse(row.WhoJson))));
        }
        await db.SaveChangesAsync(ct);
        await TrimAsync(db, ct);
    }

    internal static async Task TrimAsync(BastionDbContext db, CancellationToken ct)
    {
        var old = await db.ServerErrors.OrderByDescending(e => e.LastUtc).ThenBy(e => e.Id).Skip(ErrorLog.Max).Select(e => e.Id).ToListAsync(ct);
        if (old.Count > 0) await db.ServerErrors.Where(e => old.Contains(e.Id)).ExecuteDeleteAsync(ct);
    }

    /// <summary>Beim Fehler selbst ist nur die Id des Geräts bekannt. Der Name bleibt stehen, auch wenn das Gerät später entfernt wird.</summary>
    private static async Task NameDevicesAsync(BastionDbContext db, IEnumerable<ErrorLog.Waiting> all, CancellationToken ct)
    {
        var open = all.Where(w => w.Who.Exists(x => x is { Kind: ErrorWho.Device, Name: "" })).ToList();
        if (open.Count == 0) return;
        var ids = open.SelectMany(w => w.Who).Where(x => x is { Kind: ErrorWho.Device, Name: "" }).Select(x => x.Id!.Value).Distinct().ToList();
        var names = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, a.Hostname }).ToDictionaryAsync(a => a.Id, a => a.Hostname, ct);
        foreach (var w in open) w.Who = [.. w.Who.Select(x => x is { Kind: ErrorWho.Device, Name: "", Id: { } id } ? x with { Name = names.GetValueOrDefault(id) is { Length: > 0 } name ? name : id.ToString() } : x)];
    }

    /// <returns>Wie viele Einträge weg sind.</returns>
    /// <param name="id">null = alle</param>
    public async Task<int> DeleteAsync(BastionDbContext db, Guid? id, CancellationToken ct)
    {
        await FlushAsync(ct);
        await _writing.WaitAsync(ct);
        try { return await db.ServerErrors.Where(e => id == null || e.Id == id).ExecuteDeleteAsync(ct); }
        finally { _writing.Release(); }
    }
}
