using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Services;

namespace Bastion.Agent.Network;

/// <summary>
/// Messung mit Measurement Lab über das offene Protokoll ndt7 (github.com/m-lab/ndt-server/blob/main/spec/ndt7-protocol.md). M-Lab erlaubt
/// das ausdrücklich in eigenen Programmen, höchstens 40 Messungen am Tag je Anschluss und nur mit Zustimmung (measurementlab.net/aup).
/// </summary>
internal sealed class Ndt7Client(Uri? locate = null, bool trustAnyHost = false)
{
    private const string Protocol = "net.measurementlab.ndt.v7", DownKey = "wss:///ndt/v7/download", UpKey = "wss:///ndt/v7/upload";
    private const int MaxMessage = 1 << 24;
    private static readonly Uri Locate = new("https://locate.measurementlab.net/v2/nearest/ndt/ndt7?client_name=bastion-rmm");
    /// <summary>Eine Richtung dauert zehn Sekunden, nach dreizehn darf jede Seite abbrechen.</summary>
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(10), Give = TimeSpan.FromSeconds(13);

    internal sealed record Server(Uri Download, Uri Upload, string? Place);

    public async Task RunAsync(SpeedProgress progress, CancellationToken ct)
    {
        var server = await FindAsync(ct);
        progress.Place = server.Place;
        progress.Phase = "download";
        progress.Report();
        await DownloadAsync(server.Download, progress, ct);
        progress.Phase = "upload";
        progress.Percent = 50;
        progress.Report();
        await UploadAsync(server.Upload, progress, ct);
    }

    private async Task<Server> FindAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"bastion-rmm/{InventoryCollector.AgentVersion}");
        using var answer = await http.GetAsync(locate ?? Locate, ct);
        if (answer.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("M-Lab hat gerade keinen freien Messserver, oder von diesem Anschluss wurde heute schon zu oft gemessen. Bitte später noch einmal versuchen.");
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"M-Lab nennt keinen Messserver (Fehler {(int)answer.StatusCode}).");
        return Parse(await answer.Content.ReadAsStringAsync(ct), trustAnyHost) ?? throw new InvalidOperationException("M-Lab nennt keinen Messserver, den der Agent nutzen kann.");
    }

    internal static Server? Parse(string json, bool trustAnyHost = false)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return null;
        foreach (var r in results.EnumerateArray())
        {
            if (!r.TryGetProperty("urls", out var urls) || Url(urls, DownKey) is not { } down || Url(urls, UpKey) is not { } up) continue;
            string? Part(string name) => r.TryGetProperty("location", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var place = string.Join(", ", new[] { Part("city"), Part("country") }.Where(p => !string.IsNullOrEmpty(p)));
            return new(down, up, place.Length is 0 or > 100 ? null : place);
        }
        return null;

        Uri? Url(JsonElement urls, string key)
            => urls.TryGetProperty(key, out var v) && Uri.TryCreate(v.GetString(), UriKind.Absolute, out var uri)
               && (trustAnyHost || uri.Scheme == "wss" && (uri.Host.EndsWith(".measurement-lab.org", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".measurementlab.net", StringComparison.OrdinalIgnoreCase))) ? uri : null;
    }

    private static async Task<ClientWebSocket> ConnectAsync(Uri url, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol(Protocol);
        socket.Options.SetRequestHeader("User-Agent", $"bastion-rmm/{InventoryCollector.AgentVersion}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try { await socket.ConnectAsync(url, limit.Token); return socket; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { socket.Dispose(); throw new InvalidOperationException("Der Messserver von M-Lab antwortet nicht."); }
        catch { socket.Dispose(); throw; }
    }

    private static async Task DownloadAsync(Uri url, SpeedProgress progress, CancellationToken ct)
    {
        using var socket = await ConnectAsync(url, ct);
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
        using var socket = await ConnectAsync(url, ct);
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
