using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Services;

namespace Bastion.Agent.Network;

/// <summary>
/// Messung mit Measurement Lab. Eine einzelne Verbindung misst das Protokoll ndt7 (github.com/m-lab/ndt-server/blob/main/spec/ndt7-protocol.md),
/// mehrere zugleich throughput1 (github.com/m-lab/msak). M-Lab erlaubt das ausdrücklich in eigenen Programmen, höchstens 40 Messungen am Tag
/// je Anschluss und nur mit Zustimmung (measurementlab.net/aup).
/// </summary>
/// <param name="locate">Nur für Tests: Adresse, die den Messserver nennt.</param>
internal sealed class MLabClient(Uri? locate = null, bool trustAnyHost = false)
{
    /// <param name="Path">Dienst bei der Suche nach einem Messserver.</param>
    internal sealed record Method(string Path, string Protocol, string DownKey, string UpKey);

    internal static readonly Method Single = new("ndt/ndt7", "net.measurementlab.ndt.v7", "wss:///ndt/v7/download", "wss:///ndt/v7/upload"),
        Multi = new("msak/throughput1", "net.measurementlab.throughput.v1", "wss:///throughput/v1/download", "wss:///throughput/v1/upload");
    private const int MaxMessage = 1 << 24;
    private const string Locate = "https://locate.measurementlab.net/v2/nearest/";
    /// <summary>Eine Richtung dauert zehn Sekunden, nach dreizehn darf jede Seite abbrechen.</summary>
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(10), Give = TimeSpan.FromSeconds(13);

    internal sealed record Server(Uri Download, Uri Upload, string? Place);

    /// <param name="streams">Verbindungen zugleich, 1 = einzeln.</param>
    public async Task RunAsync(SpeedProgress progress, int streams, CancellationToken ct)
    {
        var method = streams > 1 ? Multi : Single;
        var server = await FindAsync(method, ct);
        progress.Place = server.Place;
        progress.Phase = "download";
        progress.Report();
        if (streams > 1) await DownloadManyAsync(server.Download, streams, progress, ct); else await DownloadAsync(server.Download, progress, ct);
        progress.Phase = "upload";
        progress.Percent = 50;
        progress.Report();
        if (streams > 1) await UploadManyAsync(server.Upload, streams, progress, ct); else await UploadAsync(server.Upload, progress, ct);
    }

    private async Task<Server> FindAsync(Method method, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"bastion-rmm/{InventoryCollector.AgentVersion}");
        using var answer = await http.GetAsync(locate ?? new Uri($"{Locate}{method.Path}?client_name=bastion-rmm"), ct);
        if (answer.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("M-Lab hat gerade keinen freien Messserver, oder von diesem Anschluss wurde heute schon zu oft gemessen. Bitte später noch einmal versuchen.");
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"M-Lab nennt keinen Messserver (Fehler {(int)answer.StatusCode}).");
        return Parse(await answer.Content.ReadAsStringAsync(ct), method, trustAnyHost) ?? throw new InvalidOperationException("M-Lab nennt keinen Messserver, den der Agent nutzen kann.");
    }

    internal static Server? Parse(string json, Method method, bool trustAnyHost = false)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in results.EnumerateArray())
        {
            if (!r.TryGetProperty("urls", out var urls) || Url(urls, method.DownKey) is not { } down || Url(urls, method.UpKey) is not { } up) continue;
            string? Part(string name) => r.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var place = string.Join(", ", new[] { Part("city"), Part("country") }.Where(p => !string.IsNullOrEmpty(p)));
            return new(down, up, place.Length is 0 or > 100 ? null : place);
        }
        return null;

        Uri? Url(JsonElement urls, string key)
            => urls.TryGetProperty(key, out var v) && Uri.TryCreate(v.GetString(), UriKind.Absolute, out var uri)
               && (trustAnyHost || uri.Scheme == "wss" && (uri.Host.EndsWith(".measurement-lab.org", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".measurementlab.net", StringComparison.OrdinalIgnoreCase))) ? uri : null;
    }

    private static async Task<ClientWebSocket> ConnectAsync(Uri url, Method method, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(method.Protocol);
        socket.Options.SetRequestHeader("User-Agent", $"bastion-rmm/{InventoryCollector.AgentVersion}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try { await socket.ConnectAsync(url, limit.Token); return socket; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { socket.Dispose(); throw new InvalidOperationException("Der Messserver von M-Lab antwortet nicht."); }
        catch { socket.Dispose(); throw; }
    }

    private static async Task DownloadAsync(Uri url, SpeedProgress progress, CancellationToken ct)
    {
        using var socket = await ConnectAsync(url, Single, ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Give);
        var watch = Stopwatch.StartNew();
        var shown = TimeSpan.Zero;
        await ReadAsync(socket, limit.Token, ct, count: n =>
        {
            progress.BytesDown += n;
            if (watch.Elapsed - shown < TimeSpan.FromMilliseconds(200)) return;
            shown = watch.Elapsed;
            progress.Down = (long)(progress.BytesDown * 8 / watch.Elapsed.TotalSeconds);
            progress.Percent = (int)Math.Min(50, watch.Elapsed / Length * 50);
            progress.Report();
        }, text => { if (Number(text, "MinRTT") is > 0 and var rtt) progress.LatencyMs = Math.Round(rtt / 1000.0, 1); });
        if (watch.Elapsed.TotalSeconds < 1 || progress.BytesDown == 0) throw new InvalidOperationException("Der Messserver von M-Lab hat die Messung abgebrochen.");
        progress.Down = (long)(progress.BytesDown * 8 / watch.Elapsed.TotalSeconds);
    }

    private static async Task UploadAsync(Uri url, SpeedProgress progress, CancellationToken ct)
    {
        using var socket = await ConnectAsync(url, Single, ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Give);
        long? seen = null;
        var reader = ReadAsync(socket, limit.Token, ct, _ => { }, text =>
        {
            // Was der Server empfangen hat, nicht was hier abgeschickt wurde.
            if (Number(text, "BytesReceived") is > 0 and var bytes && Number(text, "ElapsedTime") is > 0 and var micros) seen = (long)(bytes * 8.0 / (micros / 1e6));
        });
        var data = new byte[MaxMessage];
        Random.Shared.NextBytes(data);
        var size = 1 << 13;
        var watch = Stopwatch.StartNew();
        try
        {
            while (watch.Elapsed < Length && socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(data.AsMemory(0, size), WebSocketMessageType.Binary, true, limit.Token);
                progress.BytesUp += size;
                if (size < MaxMessage && size < progress.BytesUp / 16) size *= 2;
                progress.Up = seen ?? (long)(progress.BytesUp * 8 / watch.Elapsed.TotalSeconds);
                progress.Percent = 50 + (int)Math.Min(49, watch.Elapsed / Length * 50);
                progress.Report();
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Der Server darf früher schließen, sobald das Ergebnis feststeht.
        }
        var elapsed = watch.Elapsed;
        try { if (socket.State == WebSocketState.Open) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token); }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException) { }
        await reader;
        if (elapsed.TotalSeconds < 1 || progress.BytesUp == 0) throw new InvalidOperationException("Der Messserver von M-Lab hat die Messung abgebrochen.");
        progress.Up = seen ?? (long)(progress.BytesUp * 8 / elapsed.TotalSeconds);
    }

    // ---- Mehrere Verbindungen ----

    /// <summary>Alle Verbindungen gehen zum selben Server und gehören dort zu einer Messung.</summary>
    internal static Uri StreamUrl(Uri url, int streams)
        => new($"{url}{(url.Query.Length > 1 ? "&" : "?")}streams={streams}&cc=bbr&bytes=0&duration={(int)Length.TotalMilliseconds}&client_name=bastion-rmm&client_version={Uri.EscapeDataString(InventoryCollector.AgentVersion)}");

    private static async Task<ClientWebSocket[]> ConnectManyAsync(Uri url, int streams, CancellationToken ct)
    {
        var target = StreamUrl(url, streams);
        var connecting = Enumerable.Range(0, streams).Select(_ => ConnectAsync(target, Multi, ct)).ToArray();
        try { return await Task.WhenAll(connecting); }
        catch
        {
            foreach (var c in connecting) if (c.IsCompletedSuccessfully) c.Result.Dispose();
            throw;
        }
    }

    private static async Task DownloadManyAsync(Uri url, int streams, SpeedProgress progress, CancellationToken ct)
    {
        var sockets = await ConnectManyAsync(url, streams, ct);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Give);
            var watch = Stopwatch.StartNew();
            var rtt = new double[streams];
            var readers = Task.WhenAll(sockets.Select((socket, i) => Task.Run(() => ReadAsync(socket, limit.Token, ct, n => Interlocked.Add(ref progress.BytesDown, n),
                text => { if (Number(text, "MinRTT") is > 0 and var micros) rtt[i] = micros / 1000.0; }), CancellationToken.None)));
            // Der Server beendet jede Verbindung nach der gewünschten Zeit. Es zählt nur, solange alle laufen.
            while (!readers.IsCompleted && watch.Elapsed < Length)
            {
                await Task.WhenAny(readers, Task.Delay(200, ct));
                progress.Down = (long)(Interlocked.Read(ref progress.BytesDown) * 8 / watch.Elapsed.TotalSeconds);
                if (rtt.Where(r => r > 0).DefaultIfEmpty().Min() is > 0 and var best) progress.LatencyMs = Math.Round(best, 1);
                progress.Percent = (int)Math.Min(50, watch.Elapsed / Length * 50);
                progress.Report();
            }
            ct.ThrowIfCancellationRequested();
            if (watch.Elapsed.TotalSeconds < 1 || progress.BytesDown == 0) throw new InvalidOperationException("Der Messserver von M-Lab hat die Messung abgebrochen.");
            await limit.CancelAsync();
            await readers;
        }
        finally { foreach (var s in sockets) s.Dispose(); }
    }

    private static async Task UploadManyAsync(Uri url, int streams, SpeedProgress progress, CancellationToken ct)
    {
        var sockets = await ConnectManyAsync(url, streams, ct);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Give);
            // Was der Server je Verbindung empfangen hat, nicht was hier abgeschickt wurde.
            var seen = new double[streams];
            var watch = Stopwatch.StartNew();
            var data = new byte[1 << 20];
            Random.Shared.NextBytes(data);
            var work = Task.WhenAll(sockets.Select((socket, i) => Task.Run(async () =>
            {
                var reader = ReadAsync(socket, limit.Token, ct, _ => { }, text => { if (ReceivedRate(text) is { } rate) Volatile.Write(ref seen[i], rate); });
                var (size, sent) = (1 << 10, 0L);
                try
                {
                    while (watch.Elapsed < Length && socket.State == WebSocketState.Open)
                    {
                        await socket.SendAsync(data.AsMemory(0, size), WebSocketMessageType.Binary, true, limit.Token);
                        sent += size;
                        Interlocked.Add(ref progress.BytesUp, size);
                        if (size < data.Length && size < sent / 16) size *= 2;
                    }
                    if (socket.State == WebSocketState.Open) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token);
                }
                catch (Exception ex) when (ex is WebSocketException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
                await reader;
            }, CancellationToken.None)));
            var running = TimeSpan.Zero;
            while (!work.IsCompleted)
            {
                await Task.WhenAny(work, Task.Delay(200, ct));
                running = watch.Elapsed < Length ? watch.Elapsed : Length;
                progress.Up = seen.All(s => s > 0) ? (long)seen.Sum() : (long)(Interlocked.Read(ref progress.BytesUp) * 8 / watch.Elapsed.TotalSeconds);
                progress.Percent = 50 + (int)Math.Min(49, watch.Elapsed / Length * 50);
                progress.Report();
            }
            await work;
            if (running.TotalSeconds < 1 || progress.BytesUp == 0) throw new InvalidOperationException("Der Messserver von M-Lab hat die Messung abgebrochen.");
            if (seen.Any(s => s > 0)) progress.Up = (long)seen.Sum();
        }
        finally { foreach (var s in sockets) s.Dispose(); }
    }

    /// <summary>Bit pro Sekunde aus einer Nachricht von throughput1.</summary>
    internal static double? ReceivedRate(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("Application", out var app) && app.ValueKind == JsonValueKind.Object
                && app.TryGetProperty("BytesReceived", out var b) && b.TryGetInt64(out var bytes) && root.TryGetProperty("ElapsedTime", out var t) && t.TryGetInt64(out var micros) && micros > 0 ? bytes * 8.0 / (micros / 1e6) : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Liest bis zum Ende der Messung. Binäre Nachrichten sind Messdaten, Textnachrichten der Stand aus Sicht des Servers.</summary>
    private static async Task ReadAsync(ClientWebSocket socket, CancellationToken limit, CancellationToken ct, Action<int> count, Action<string> text)
    {
        var buffer = new byte[128 * 1024];
        var note = new MemoryStream();
        try
        {
            while (socket.State is WebSocketState.Open or WebSocketState.CloseSent)
            {
                var part = await socket.ReceiveAsync(buffer.AsMemory(), limit);
                if (part.MessageType == WebSocketMessageType.Close) return;
                count(part.Count);
                if (part.MessageType != WebSocketMessageType.Text) continue;
                if (note.Length < 64 * 1024) note.Write(buffer, 0, part.Count);
                if (!part.EndOfMessage) continue;
                text(Encoding.UTF8.GetString(note.GetBuffer(), 0, (int)note.Length));
                note.SetLength(0);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
    }

    /// <summary>Zahl aus dem Teil „TCPInfo“ einer Nachricht des Servers.</summary>
    internal static long? Number(string json, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("TCPInfo", out var info) && info.ValueKind == JsonValueKind.Object
                && info.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : null;
        }
        catch (JsonException) { return null; }
    }
}
