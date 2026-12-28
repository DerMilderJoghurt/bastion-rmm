using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// „URL im Agentennetz öffnen“: nimmt HTTP-Anfragen vom Server entgegen, stellt sie an das Ziel im lokalen Netz
/// und schickt die Antworten zurück. Der Agent folgt keinen Weiterleitungen und speichert keine Cookies;
/// das erledigt der Browser über den Server. Zertifikate der Ziele werden nicht geprüft (Geräte im LAN haben meist
/// selbstsignierte Zertifikate).
/// </summary>
public sealed class TunnelChannel(ChannelSocket socket, Uri target, ILogger<TunnelChannel> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<uint, Pending> _requests = new();

    private int _failed;

    private sealed class Pending(CancellationTokenSource cts)
    {
        public Pipe Body { get; } = new(new PipeOptions(pauseWriterThreshold: 1024 * 1024, resumeWriterThreshold: 512 * 1024));
        public CancellationTokenSource Cts { get; } = cts;
    }

    /// <summary>Kopfzeilen, die nicht weitergereicht werden (Hop-by-Hop oder vom Agent selbst gesetzt).</summary>
    private static readonly HashSet<string> SkipRequest = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Keep-Alive", "Proxy-Connection", "Transfer-Encoding", "TE", "Trailer", "Upgrade",
        "Accept-Encoding", "Cookie2",
    };

    public static HttpMessageInvoker CreateClient() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        // Mehr öffnet auch ein Browser nicht. Kleine Geräte lehnen weitere Verbindungen ab, dann fehlen einzelne Skripte und Stylesheets.
        MaxConnectionsPerServer = 6,
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
    });

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var client = CreateClient();
        logger.LogInformation("Tunnel zu {Target} geöffnet", target);
        try
        {
            while (!session.IsCancellationRequested)
            {
                var msg = await socket.ReceiveAsync(RemoteTunnelProtocol.ChunkSize + 64 * 1024, session.Token);
                if (msg is null) break;
                if (msg.Length < 5) continue;
                var id = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(1));
                switch (msg[0])
                {
                    case RemoteTunnelProtocol.RequestHead:
                        var head = JsonSerializer.Deserialize<TunnelRequestHead>(msg.AsSpan(5), Json);
                        if (head is null || _requests.Count >= RemoteTunnelProtocol.MaxConcurrent)
                        {
                            await socket.SendAsync(RemoteTunnelProtocol.Error, "Zu viele gleichzeitige Anfragen."u8.ToArray(), session.Token, id);
                            break;
                        }
                        var pending = new Pending(CancellationTokenSource.CreateLinkedTokenSource(session.Token));
                        if (!head.HasBody) pending.Body.Writer.Complete();
                        _requests[id] = pending;
                        _ = HandleAsync(client, id, head, pending);
                        break;
                    case RemoteTunnelProtocol.RequestBody:
                        if (_requests.TryGetValue(id, out var p))
                        {
                            // Wartet, wenn das Ziel langsam liest (Gegendruck über die Pipe).
                            try { await p.Body.Writer.WriteAsync(msg.AsMemory(5), p.Cts.Token); } catch (Exception) { }
                        }
                        break;
                    case RemoteTunnelProtocol.RequestEnd:
                        if (_requests.TryGetValue(id, out var e)) await e.Body.Writer.CompleteAsync();
                        break;
                    case RemoteTunnelProtocol.Cancel:
                        if (_requests.TryRemove(id, out var c)) c.Cts.Cancel();
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException or InvalidDataException or JsonException) { }
        finally
        {
            session.Cancel();
            foreach (var r in _requests.Values) r.Cts.Cancel();
            logger.LogInformation("Tunnel zu {Target} geschlossen", target);
        }
    }

    private async Task HandleAsync(HttpMessageInvoker client, uint id, TunnelRequestHead head, Pending pending)
    {
        var ct = pending.Cts.Token;
        // Anderer Host (z. B. Umleitung von example.org auf www.example.org): gleiche Rechte wie das Tunnelziel,
        // der Benutzer könnte ihn ebenso direkt eingeben.
        var origin = head.Origin is { } o && Uri.TryCreate(o, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u : target;
        try
        {
            var path = head.Path.StartsWith('/') ? head.Path : "/" + head.Path;
            using var request = new HttpRequestMessage(new HttpMethod(head.Method), new Uri(origin, path));
            if (head.HasBody) request.Content = new StreamContent(pending.Body.Reader.AsStream());
            foreach (var h in head.Headers)
            {
                if (h.Length != 2 || SkipRequest.Contains(h[0])) continue;
                // Länge mitgeben: viele Geräte-Webserver können kein „chunked“.
                if (h[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    if (request.Content is not null && long.TryParse(h[1], out var length)) request.Content.Headers.ContentLength = length;
                    continue;
                }
                if (!request.Headers.TryAddWithoutValidation(h[0], h[1]))
                    request.Content?.Headers.TryAddWithoutValidation(h[0], h[1]);
            }
            using var response = await client.SendAsync(request, ct);

            var headers = new List<string[]>();
            foreach (var h in response.Headers)
                foreach (var v in h.Value) headers.Add([h.Key, v]);
            foreach (var h in response.Content.Headers)
                foreach (var v in h.Value) headers.Add([h.Key, v]);
            var json = JsonSerializer.SerializeToUtf8Bytes(new TunnelResponseHead((int)response.StatusCode, headers), Json);
            await socket.SendAsync(RemoteTunnelProtocol.ResponseHead, json, ct, id);

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[RemoteTunnelProtocol.ChunkSize];
            int n;
            while ((n = await body.ReadAsync(buffer, ct)) > 0)
                await socket.SendAsync(RemoteTunnelProtocol.ResponseBody, buffer.AsMemory(0, n), ct, id);
            await socket.SendAsync(RemoteTunnelProtocol.ResponseEnd, ReadOnlyMemory<byte>.Empty, ct, id);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var text = ex switch
            {
                HttpRequestException { InnerException: System.Net.Sockets.SocketException se } => $"{origin.Authority} nicht erreichbar: {se.Message}",
                HttpRequestException hre => $"{origin.Authority}: {hre.Message}",
                TaskCanceledException => $"{origin.Authority} antwortet nicht.",
                _ => ex.Message,
            };
            // Höchstens 20 je Tunnel, ohne die Angaben hinter „?“: Dort können Tokens stehen.
            if (Interlocked.Increment(ref _failed) <= 20)
                logger.LogInformation("Tunnel: {Method} {Path} nicht geladen: {Reason}", head.Method, head.Path.Split('?')[0], text);
            try { await socket.SendAsync(RemoteTunnelProtocol.Error, System.Text.Encoding.UTF8.GetBytes(text), CancellationToken.None, id); }
            catch (Exception) { }
        }
        finally
        {
            _requests.TryRemove(id, out _);
            await pending.Body.Reader.CompleteAsync();
        }
    }
}
