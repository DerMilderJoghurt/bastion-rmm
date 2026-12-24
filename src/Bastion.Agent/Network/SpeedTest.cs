using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Network;

/// <summary>Fortschritt einer Messung. Raten in Bit pro Sekunde.</summary>
internal sealed class SpeedProgress(Action<SpeedProgress> changed)
{
    public string Phase = "connect";
    public int Percent;
    public long? Down, Up;
    public double? LatencyMs;
    public long BytesDown, BytesUp;
    public string? Place;

    public void Report() => changed(this);
}

/// <summary>Speedtest auf Anforderung (ab 0.71.0), immer nur einer zugleich. Von selbst startet der Agent nie einen.</summary>
public sealed class SpeedTest(AgentStateStore store, ServerCertificateValidator certificates, ILogger<SpeedTest> logger)
{
    private readonly Lock _gate = new();
    private SpeedTestDto? _last;
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    /// <summary>Bekommt jedes fertige Ergebnis. Ist der Server gerade nicht da, holt er es beim nächsten Nachfragen ab.</summary>
    public Func<SpeedTestDto, Task>? Finished { get; set; }

    public async Task<AgentActionResult> ActionAsync(IReadOnlyDictionary<string, string> args)
    {
        switch (args.GetValueOrDefault("op"))
        {
            case "state":
                lock (_gate) return new(true, "", _last is null ? null : JsonSerializer.Serialize(_last));
            case "start":
                var target = args.GetValueOrDefault("target");
                if (!SpeedTestTargets.IsKnown(target)) return new(false, "Diese Gegenstelle kennt der Agent nicht.");
                SpeedTestDto started;
                lock (_gate)
                {
                    if (_last is { FinishedUtc: null }) return new(false, "Auf diesem Gerät läuft schon ein Speedtest.");
                    _last = started = new(Guid.NewGuid().ToString("N"), target!, DateTimeOffset.UtcNow, Streams: args.GetValueOrDefault("single") == "1" ? 1 : SpeedTestTargets.Streams);
                    var stop = _stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    _running = Task.Run(() => RunAsync(started, stop));
                }
                return new(true, "Speedtest gestartet.", JsonSerializer.Serialize(started));
            case "stop":
                Task running;
                lock (_gate)
                {
                    if (_last is not { FinishedUtc: null } || _stop is null) return new(false, "Auf diesem Gerät läuft gerade kein Speedtest.");
                    _last = _last with { Cancelled = true };
                    running = _running;
                    _stop.Cancel();
                }
                // Erst antworten, wenn wirklich nichts mehr übertragen wird.
                try { await running.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) { return new(false, "Der Speedtest ließ sich nicht sofort beenden. Er hört spätestens nach einer Minute auf."); }
                lock (_gate) return new(true, "Speedtest abgebrochen.", JsonSerializer.Serialize(_last));
            default:
                return new(false, "Unbekannter Auftrag.");
        }
    }

    private async Task RunAsync(SpeedTestDto test, CancellationTokenSource limit)
    {
        var progress = new SpeedProgress(p =>
        {
            lock (_gate) _last = With(test, p) with { Cancelled = _last?.Cancelled == true };
        });
        string? error = null;
        try
        {
            if (test.Target == SpeedTestTargets.MLab) await new MLabClient().RunAsync(progress, test.Streams, limit.Token);
            else await OwnServerAsync(progress, test.Streams, limit.Token);
        }
        catch (OperationCanceledException) { error = "Die Messung hat zu lange gedauert."; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or System.Net.WebSockets.WebSocketException or JsonException or System.Net.Sockets.SocketException)
        {
            error = ex.Message;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Speedtest fehlgeschlagen");
            error = ex.Message;
        }
        SpeedTestDto result;
        lock (_gate)
        {
            result = With(test, progress) with { FinishedUtc = DateTimeOffset.UtcNow, Percent = 100, Error = error };
            // Auch ein Test, der im letzten Augenblick noch fertig wurde, gilt nach dem Abbrechen als abgebrochen.
            if (_last?.Cancelled == true) result = result with { Cancelled = true, Error = "Abgebrochen", Down = null, Up = null, LatencyMs = null };
            _last = result;
            _stop = null;
            limit.Dispose();
        }
        logger.LogInformation("Speedtest ({Target}): {Down:0.0} Mbit/s laden, {Up:0.0} Mbit/s senden{Error}", test.Target, result.Down / 1e6, result.Up / 1e6, error is null ? "" : ", abgebrochen: " + error);
        try { if (Finished is { } report) await report(result); }
        catch (Exception ex) { logger.LogDebug("Speedtest nicht gemeldet: {Message}", ex.Message); }
    }

    private static SpeedTestDto With(SpeedTestDto test, SpeedProgress p)
        => test with { Phase = p.Phase, Percent = p.Percent, Down = p.Down, Up = p.Up, LatencyMs = p.LatencyMs, BytesDown = Interlocked.Read(ref p.BytesDown), BytesUp = Interlocked.Read(ref p.BytesUp), Place = p.Place };

    private async Task OwnServerAsync(SpeedProgress progress, int streams, CancellationToken ct)
    {
        var state = store.Load() ?? throw new InvalidOperationException("Der Agent ist nicht angemeldet.");
        using var http = new HttpClient(certificates.CreateHandler()) { BaseAddress = new Uri(state.ServerUrl), Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        http.DefaultRequestHeaders.Add(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        await MeasureAsync(http, progress, streams, SpeedTestTargets.Duration, ct);
    }

    /// <param name="streams">Mehrere Verbindungen nebeneinander, weil eine einzelne schnelle Leitungen selten ausfüllt.</param>
    internal static async Task MeasureAsync(HttpClient http, SpeedProgress progress, int streams, TimeSpan duration, CancellationToken ct)
    {
        progress.LatencyMs = await LatencyAsync(http, ct);
        progress.Phase = "download";
        progress.Report();
        await DownloadAsync(http, progress, streams, duration, ct);
        progress.Phase = "upload";
        progress.Report();
        await UploadAsync(http, progress, streams, duration, ct);
    }

    /// <summary>Kleinster Wert aus zehn Anfragen über eine schon offene Verbindung.</summary>
    private static async Task<double> LatencyAsync(HttpClient http, CancellationToken ct)
    {
        var best = double.MaxValue;
        for (var i = 0; i < 11; i++)
        {
            var watch = Stopwatch.StartNew();
            using var answer = await http.GetAsync(AgentProtocol.SpeedTestPath, ct);
            if (answer.StatusCode == System.Net.HttpStatusCode.Conflict) throw new InvalidOperationException("Der Server misst gerade mit einem anderen Gerät. Bitte gleich noch einmal versuchen.");
            answer.EnsureSuccessStatusCode();
            if (i > 0) best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return Math.Round(best, 1);
    }

    private static async Task DownloadAsync(HttpClient http, SpeedProgress progress, int streams, TimeSpan duration, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, streams).Select(_ => Task.Run(async () =>
        {
            var buffer = new byte[128 * 1024];
            try
            {
                using var answer = await http.GetAsync(AgentProtocol.SpeedTestPath + "/down", HttpCompletionOption.ResponseHeadersRead, stop.Token);
                answer.EnsureSuccessStatusCode();
                await using var body = await answer.Content.ReadAsStreamAsync(stop.Token);
                for (int n; (n = await body.ReadAsync(buffer, stop.Token)) > 0;) Interlocked.Add(ref progress.BytesDown, n);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }, CancellationToken.None)).ToArray();
        // Die ersten Augenblicke zählen nicht: Da wird jede Verbindung erst schneller.
        var warm = duration / 5;
        long skipped = 0;
        var from = TimeSpan.Zero;
        var all = Task.WhenAll(workers);
        while (watch.Elapsed < duration && !all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(200, ct));
            var bytes = Interlocked.Read(ref progress.BytesDown);
            if (from == TimeSpan.Zero && watch.Elapsed >= warm) (skipped, from) = (bytes, watch.Elapsed);
            else if (watch.Elapsed > from) progress.Down = (long)((bytes - skipped) * 8 / (watch.Elapsed - from).TotalSeconds);
            progress.Percent = (int)Math.Min(50, watch.Elapsed / duration * 50);
            progress.Report();
        }
        await stop.CancelAsync();
        await all;
    }

    private static async Task UploadAsync(HttpClient http, SpeedProgress progress, int streams, TimeSpan duration, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, streams).Select(_ => Task.Run(async () =>
        {
            using var body = new RandomContent(duration, n => Interlocked.Add(ref progress.BytesUp, n));
            using var answer = await http.PostAsync(AgentProtocol.SpeedTestPath + "/up", body, ct);
            answer.EnsureSuccessStatusCode();
            return await answer.Content.ReadFromJsonAsync<SpeedTestUploadDto>(ct) ?? new(0, 0);
        }, ct)).ToArray();
        var all = Task.WhenAll(workers);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(200, ct));
            progress.Up = (long)(Interlocked.Read(ref progress.BytesUp) * 8 / watch.Elapsed.TotalSeconds);
            progress.Percent = 50 + (int)Math.Min(49, watch.Elapsed / duration * 50);
            progress.Report();
        }
        // Gesendet ist noch nicht angekommen: Was in Zwischenspeichern hängt, macht die Leitung nicht schneller. Es zählt, was der Server gesehen hat.
        var counted = await all;
        var seconds = counted.Max(c => c.Seconds);
        progress.Up = seconds > 0.1 ? (long)(counted.Sum(c => c.Bytes) * 8 / seconds) : null;
        if (progress.Up is null) throw new InvalidOperationException("Das Senden ließ sich nicht messen.");
        progress.Report();
    }

    /// <summary>Zufällige Daten, damit unterwegs nichts gepackt wird.</summary>
    private sealed class RandomContent(TimeSpan duration, Action<int> sent) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context, CancellationToken ct)
        {
            var data = new byte[64 * 1024];
            Random.Shared.NextBytes(data);
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < duration)
            {
                await stream.WriteAsync(data, ct);
                sent(data.Length);
            }
        }

        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}
