using System.Diagnostics;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Sensors;

/// <summary>
/// Führt die Checks dieses Geräts aus (ab Agent 0.81.0). Was zu tun ist, steht auch auf dem Gerät: Ist der Server nicht erreichbar, misst der Agent weiter und
/// reicht die Ergebnisse nach.
/// </summary>
public sealed class CheckRunner : BackgroundService
{
    /// <summary>So viele Messungen laufen höchstens zugleich.</summary>
    private const int Parallel = 6;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    private sealed class Entry(CheckDto check, DateTime due)
    {
        public CheckDto Check = check;
        public DateTime Due = due;
        public Task<CheckResultDto>? Running;
        /// <summary>Nur im Live-Betrieb.</summary>
        public LiveWindow Live = new();
    }

    private readonly SensorHost _sensors;
    private readonly ILogger<CheckRunner> _logger;
    private readonly string _directory;
    private readonly CheckResults _results;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly SemaphoreSlim _wake = new(0, 1), _slots = new(Parallel), _sending = new(1, 1), _configuring = new(1, 1);
    private Func<IReadOnlyList<CheckResultDto>, CancellationToken, Task>? _send;
    private Func<CheckResultDto, Task>? _show;
    private Func<IReadOnlyList<SensorStateDto>, Task>? _states;
    private string _told = "";
    private DateTime _sendAgain;
    private IReadOnlyList<ZoneOffset>? _offsets;
    /// <summary>Wann Checks mit Uhrzeit zuletzt liefen. Steht auch auf dem Gerät, damit es verpasste Läufe erkennt.</summary>
    private Dictionary<Guid, DateTime> _daily = [];
    private static readonly TimeSpan Late = TimeSpan.FromMinutes(10);

    public CheckRunner(IOptions<AgentOptions> options, SensorHost sensors, ILogger<CheckRunner> logger)
    {
        (_sensors, _logger, _directory) = (sensors, logger, options.Value.DataDirectory);
        _results = new CheckResults(Path.Combine(_directory, "check-results.jsonl"));
    }

    private string DailyFile => Path.Combine(_directory, "checks-daily.json");
    private string SetupFile => Path.Combine(_directory, "checks.json");

    /// <summary>Alle Checks dieses Geräts. Unveränderte behalten ihren Takt, neue und geänderte messen sofort.</summary>
    public async Task ConfigureAsync(CheckSetupDto setup, CancellationToken ct)
    {
        // Nacheinander: Kommen zwei Nachrichten kurz hintereinander, gilt am Ende die zweite.
        await _configuring.WaitAsync(ct);
        try
        {
            Apply(setup, _ => DateTime.UtcNow);
            await _sensors.WantAsync(setup.Sensors, ct);
            try
            {
                if (setup.Checks.Count == 0) File.Delete(SetupFile);
                else
                {
                    Directory.CreateDirectory(_directory);
                    await File.WriteAllTextAsync(SetupFile + ".tmp", JsonSerializer.Serialize(setup), ct);
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(SetupFile + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    File.Move(SetupFile + ".tmp", SetupFile, overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Checks nicht gespeichert: {Message}", ex.Message); }
        }
        finally { _configuring.Release(); }
        Wake();
    }

    private void Apply(CheckSetupDto setup, Func<CheckDto, DateTime> first)
    {
        lock (_lock)
        {
            var moved = _offsets is not null && !_offsets.SequenceEqual(setup.Offsets ?? []);
            _offsets = setup.Offsets;
            var wanted = setup.Checks.Take(CheckDto.MaxPerAgent).DistinctBy(c => c.Id).ToDictionary(c => c.Id);
            var before = _entries.Count;
            foreach (var id in _entries.Keys.Where(id => !wanted.ContainsKey(id)).ToList()) _entries.Remove(id);
            foreach (var check in wanted.Values)
            {
                if (_entries.TryGetValue(check.Id, out var entry))
                {
                    if (!entry.Check.MeasuresLike(check)) (entry.Due, entry.Live) = (DateTime.UtcNow, new());
                    // Andere Zeitzone oder ein neues Jahr: Die Uhrzeit bleibt, der Zeitpunkt nicht. Was gleich ansteht, läuft noch.
                    else if (moved && check.DailyAt is { } at && entry.Due > DateTime.UtcNow.AddMinutes(2)) entry.Due = DailyClock.Next(DateTime.UtcNow, at, _offsets);
                    entry.Check = check;
                }
                else _entries[check.Id] = new Entry(check, first(check));
            }
            if (before != _entries.Count) _logger.LogInformation("Dieses Gerät hat jetzt {Count} Checks", _entries.Count);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        _results.Load();
        try
        {
            if (File.Exists(SetupFile) && JsonSerializer.Deserialize<CheckSetupDto>(await File.ReadAllTextAsync(SetupFile, ct)) is { Checks: not null, Sensors: not null } saved)
            {
                await _configuring.WaitAsync(ct);
                try
                {
                    await _sensors.WantAsync(saved.Sensors, ct);
                    // Nach dem Einschalten steht das Netz oft noch nicht. Etwas verteilt, damit nicht alle zugleich messen.
                    LoadDaily();
                    Apply(saved, c => c.DailyAt is { } at && !Missed(c, at, saved.Offsets) ? DailyClock.Next(DateTime.UtcNow, at, saved.Offsets) : DateTime.UtcNow.AddSeconds(Random.Shared.Next(15, 60)));
                }
                finally { _configuring.Release(); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _logger.LogWarning("Gespeicherte Checks nicht lesbar: {Message}", ex.Message); }

        while (!ct.IsCancellationRequested)
        {
            var next = DateTime.UtcNow + Longest;
            lock (_lock)
                foreach (var entry in _entries.Values)
                {
                    if (entry.Due <= DateTime.UtcNow)
                    {
                        // Läuft die vorige Messung noch, fällt diese aus. Ebenso ein Lauf zur festen Uhrzeit, den das Gerät verschlafen hat und nicht nachholen soll.
                        var skip = entry.Check is { DailyAt: not null, CatchUp: false } && DateTime.UtcNow - entry.Due > Late;
                        if (!skip && entry.Running is null or { IsCompleted: true }) entry.Running = entry.Check.LiveSeconds is null ? MeasureAsync(entry.Check, manual: false, ct) : LiveAsync(entry.Check, entry.Live, ct);
                        entry.Due = entry.Check.DailyAt is { } at ? DailyClock.Next(DateTime.UtcNow, at, _offsets) : Following(entry.Due, DateTime.UtcNow, Interval(entry.Check));
                    }
                    if (entry.Due < next) next = entry.Due;
                }
            await FlushAsync(ct);
            await TellAsync(ct);
            var wait = next - DateTime.UtcNow;
            // Höchstens 30 Sekunden am Stück: Nach dem Aufwachen oder einer umgestellten Uhr geht es so bald weiter.
            try { await _wake.WaitAsync(wait > Longest ? Longest : wait > TimeSpan.FromMilliseconds(100) ? wait : TimeSpan.FromMilliseconds(100), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static TimeSpan Interval(CheckDto check) => TimeSpan.FromSeconds(check.LiveSeconds is { } live ? Math.Clamp(live, 1, 300) : Math.Clamp(check.IntervalSeconds, CheckDto.MinInterval, CheckDto.MaxInterval));

    /// <summary>Nächster Termin im gleichen Takt. War das Gerät länger aus, wird nichts nachgeholt.</summary>
    internal static DateTime Following(DateTime due, DateTime now, TimeSpan interval)
    {
        var next = due + interval;
        return next > now && next <= now + interval ? next : now + interval;
    }

    /// <summary>Lief der Check seit der letzten Uhrzeit nicht und soll er das nachholen?</summary>
    private bool Missed(CheckDto check, IReadOnlyList<int> at, IReadOnlyList<ZoneOffset>? offsets)
        => check.CatchUp && (!_daily.TryGetValue(check.Id, out var last) || last < DailyClock.Last(DateTime.UtcNow, at, offsets));

    private void LoadDaily()
    {
        try { if (File.Exists(DailyFile)) _daily = JsonSerializer.Deserialize<Dictionary<Guid, DateTime>>(File.ReadAllText(DailyFile)) ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _logger.LogWarning("Letzte Läufe der Checks nicht lesbar: {Message}", ex.Message); }
    }

    private void RanDaily(Guid id, DateTime at)
    {
        lock (_lock)
            try
            {
                _daily[id] = at;
                foreach (var gone in _daily.Keys.Where(k => _entries.GetValueOrDefault(k)?.Check.DailyAt is null).ToList()) _daily.Remove(gone);
                File.WriteAllText(DailyFile + ".tmp", JsonSerializer.Serialize(_daily));
                File.Move(DailyFile + ".tmp", DailyFile, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning("Letzter Lauf nicht gespeichert: {Message}", ex.Message); }
    }

    private void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    private async Task<CheckResultDto> MeasureAsync(CheckDto check, bool manual, CancellationToken ct)
    {
        await Task.Yield();
        var (sensor, problem) = await _sensors.GetAsync(check.Sensor, ct);
        var result = await RunAsync(check, sensor, problem, manual, ct);
        _results.Add(result);
        if (check.DailyAt is not null) RanDaily(check.Id, result.AtUtc.UtcDateTime);
        Wake();
        return result;
    }

    /// <summary>Eine Messung im Live-Betrieb: gleich zeigen, für den Verlauf je Minute zusammenfassen.</summary>
    private async Task<CheckResultDto> LiveAsync(CheckDto check, LiveWindow window, CancellationToken ct)
    {
        await Task.Yield();
        var (sensor, problem) = await _sensors.GetAsync(check.Sensor, ct);
        SensorReading reading = null!;
        var result = await RunAsync(check, sensor, problem, manual: false, ct, r => reading = r);
        if (_show is { } show)
        {
            try { await show(result); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { _logger.LogDebug("Messung nicht gezeigt: {Message}", ex.Message); }
        }
        // Eine Messung läuft erst los, wenn die vorige fertig ist, deshalb kommt hier nie jemand dazwischen.
        var done = window.Add(sensor?.Manifest, check, result.AtUtc, reading with { Message = result.Message, Values = result.Values }, (SensorStatus)result.Status, result.DurationMs, check.Confirm);
        foreach (var r in done) _results.Add(r);
        if (done.Count > 0) Wake();
        return result;
    }

    private async Task<CheckResultDto> RunAsync(CheckDto check, LoadedSensor? sensor, string? problem, bool manual, CancellationToken ct, Action<SensorReading>? raw = null)
    {
        await _slots.WaitAsync(ct);
        try
        {
            var (at, clock) = (DateTimeOffset.UtcNow, Stopwatch.StartNew());
            var (reading, status) = sensor is null ? LoadedSensor.Failed(problem ?? "Der Sensor fehlt") : await sensor.MeasureAsync(check, ct);
            raw?.Invoke(reading);
            var message = (CleanText.Of(reading.Message) ?? "").Trim();
            _logger.LogDebug("Check {Check}: {Status}, {Message} ({Ms} ms)", check.Name, status, message, clock.ElapsedMilliseconds);
            if (status == SensorStatus.Unknown && sensor is not null && check.LiveSeconds is null) _logger.LogWarning("Check {Name} nicht ausgeführt: {Message}", check.Name, message);
            return new(check.Id, at, (int)status, message.Length > CheckDto.MaxMessage ? message[..CheckDto.MaxMessage] : message,
                reading.Values.Where(v => double.IsFinite(v.Value)).ToDictionary(v => v.Key, v => v.Value), (int)Math.Min(int.MaxValue, clock.ElapsedMilliseconds), manual, CheckDto.CutDetail(CleanText.Of(reading.Detail)));
        }
        finally { _slots.Release(); }
    }

    // ---------- Verbindung ----------

    /// <param name="show">Einzelne Messungen im Live-Betrieb.</param>
    /// <param name="states">Fassungen der Sensoren.</param>
    public void Connected(Func<IReadOnlyList<CheckResultDto>, CancellationToken, Task> send, Func<CheckResultDto, Task> show, Func<IReadOnlyList<SensorStateDto>, Task>? states = null)
    {
        (_send, _show, _states, _told, _sendAgain) = (send, show, states, "", default);
        Wake();
    }
    public void Disconnected() => (_send, _show, _states) = (null, null, null);

    /// <summary>Meldet, mit welchen Sensoren das Gerät misst, aber nur wenn sich etwas geändert hat. Ein älterer Server kennt das noch nicht.</summary>
    private async Task TellAsync(CancellationToken ct)
    {
        if (_states is not { } tell || _sensors.States() is not { Count: > 0 } states || JsonSerializer.Serialize(states) is var text && text == _told) return;
        try { await tell(states); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { _logger.LogDebug("Stand der Sensoren nicht gemeldet: {Message}", ex.Message); }
        _told = text;
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        if (_send is not { } send || _results.Count == 0 || DateTime.UtcNow < _sendAgain || !await _sending.WaitAsync(0, ct)) return;
        try
        {
            while (_results.Next() is { Count: > 0 } batch)
            {
                await send(batch, ct);
                _results.Done(batch);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // Bleibt liegen und geht später hinaus.
            _sendAgain = DateTime.UtcNow.AddMinutes(1);
            _logger.LogDebug("Ergebnisse von Checks noch nicht gemeldet: {Message}", ex.Message);
        }
        finally { _sending.Release(); }
    }

    // ---------- Aufträge ----------

    public async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        return args.GetValueOrDefault("op") switch
        {
            "test" => await TestAsync(args, stop.Token),
            "run" => await RunNowAsync(args.GetValueOrDefault("ids") ?? "", stop.Token),
            _ => new AgentActionResult(false, "Diesen Auftrag kennt der Agent nicht. Ist er aktuell?"),
        };
    }

    private async Task<AgentActionResult> TestAsync(IReadOnlyDictionary<string, string> args, CancellationToken ct)
    {
        CheckDto? check;
        SensorOfferDto? offer;
        try { (check, offer) = (JsonSerializer.Deserialize<CheckDto>(args.GetValueOrDefault("check") ?? ""), JsonSerializer.Deserialize<SensorOfferDto>(args.GetValueOrDefault("sensor") ?? "")); }
        catch (JsonException) { return new AgentActionResult(false, "Der Auftrag ist unvollständig."); }
        if (check is null || offer is null || !SensorPackage.IsId(offer.Id)) return new AgentActionResult(false, "Der Auftrag ist unvollständig.");
        var (sensor, problem) = await _sensors.GetAsync(offer, ct);
        if (sensor is null) return new AgentActionResult(false, problem + ".");
        var result = await RunAsync(check, sensor, null, manual: true, ct);
        await _sensors.TidyAsync(ct);
        return new AgentActionResult(true, "", JsonSerializer.Serialize(new[] { result }));
    }

    private async Task<AgentActionResult> RunNowAsync(string ids, CancellationToken ct)
    {
        var wanted = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => Guid.TryParse(i, out var id) ? id : default).ToHashSet();
        List<Task<CheckResultDto>> running = [];
        lock (_lock)
            foreach (var entry in _entries.Values.Where(e => wanted.Count == 0 || wanted.Contains(e.Check.Id)))
            {
                if (entry.Check.LiveSeconds is not null) { running.Add(MeasureAsync(entry.Check, manual: true, ct)); continue; }
                // Misst er gerade, zählt dieses Ergebnis.
                if (entry.Running is null or { IsCompleted: true })
                {
                    entry.Running = MeasureAsync(entry.Check, manual: true, ct);
                    entry.Due = entry.Check.DailyAt is { } at ? DailyClock.Next(DateTime.UtcNow, at, _offsets) : DateTime.UtcNow.AddSeconds(entry.Check.IntervalSeconds);
                }
                running.Add(entry.Running);
            }
        if (running.Count == 0) return new AgentActionResult(false, "Auf dem Gerät gibt es diesen Check nicht. Ist er eingeschaltet?");
        return new AgentActionResult(true, "", JsonSerializer.Serialize(await Task.WhenAll(running)));
    }
}
