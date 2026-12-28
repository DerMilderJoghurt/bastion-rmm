using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Remote;

/// <summary>
/// Ein offener Tunnel „URL im Agentennetz“: eine Relay-Verbindung zum Agent, über die beliebig viele
/// HTTP-Anfragen laufen. Zugriff nur über das zufällige Token in der Adresse (/tunnel/{token}/…).
/// </summary>
public sealed class TunnelSession
{
    public required string Token { get; init; }
    public required Guid RelaySessionId { get; init; }
    public required Guid AgentId { get; init; }
    public Guid? UserId { get; init; }
    public required string UserName { get; init; }
    public required string DeviceName { get; init; }
    public required Uri Target { get; init; }
    /// <summary>Netzwerkgeräte, deren Weboberfläche beim Öffnen gesperrt war. Die Seite darf auch über einen Link nicht dorthin.</summary>
    public IReadOnlySet<string> LockedHosts { get; set; } = new HashSet<string>();
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset LastUsedUtc { get; set; }

    internal TaskCompletionSource<WebSocket> Agent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationTokenSource Ended { get; } = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly ConcurrentDictionary<uint, Channel<(byte Type, byte[] Data)>> _responses = new();
    private int _nextId;

    /// <summary>Namen der Cookies, die das Gerät mit HttpOnly gesetzt hat. Skripte der Seite sollen sie auch im Tunnel nicht sehen.</summary>
    internal ConcurrentDictionary<string, byte> HttpOnlyCookies { get; } = new(StringComparer.Ordinal);

    /// <summary>Seite des Geräts, die zuletzt im Tunnel aufging.</summary>
    internal Uri? LastPage { get; set; }

    private readonly ConcurrentDictionary<string, byte> _problems = new(StringComparer.Ordinal);

    /// <summary>Oberflächen fragen manches alle paar Sekunden ab: jeden Fehler nur einmal ins Log, höchstens 100 je Tunnel.</summary>
    internal bool IsNewProblem(string text) => _problems.Count < 100 && _problems.TryAdd(text, 0);

    /// <summary>
    /// Der Agent weist Anfragen über <see cref="RemoteTunnelProtocol.MaxConcurrent"/> sofort ab. Browser schicken über HTTP/2 aber leicht
    /// hundert auf einmal (Synology DSM), deshalb warten überzählige hier. Etwas Abstand zur Grenze: Der Agent zählt eine Anfrage
    /// noch kurz mit, nachdem ihr Ende hier angekommen ist.
    /// </summary>
    internal const int MaxActive = RemoteTunnelProtocol.MaxConcurrent - 8;
    private readonly SemaphoreSlim _active = new(MaxActive, MaxActive);

    public bool Connected => Agent.Task.IsCompletedSuccessfully && !Ended.IsCancellationRequested;
    public string Prefix => $"/tunnel/{Token}";

    internal async Task SendAsync(byte type, uint id, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var socket = await Agent.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        var buffer = new byte[5 + payload.Length];
        buffer[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), id);
        payload.CopyTo(buffer.AsMemory(5));
        await _send.WaitAsync(ct);
        try { await socket.SendAsync(buffer, WebSocketMessageType.Binary, true, ct); }
        finally { _send.Release(); }
    }

    /// <summary>
    /// Neue Anfrage: liefert Nummer und den Kanal, auf dem die Antwortteile ankommen. Wartet, solange zu viele laufen.
    /// Jede Anfrage muss mit <see cref="End"/> enden.
    /// </summary>
    internal async Task<(uint Id, ChannelReader<(byte Type, byte[] Data)> Reader)> BeginAsync(CancellationToken ct)
    {
        await _active.WaitAsync(ct);
        var id = (uint)Interlocked.Increment(ref _nextId);
        // Begrenzt: ein langsamer Browser bremst den Agent (bis ca. 4 MB Puffer pro Anfrage).
        var channel = Channel.CreateBounded<(byte, byte[])>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true });
        _responses[id] = channel;
        return (id, channel.Reader);
    }

    internal void End(uint id)
    {
        _responses.TryRemove(id, out _);
        _active.Release();
    }

    /// <summary>Dem Agent sagen, dass die Antwort nicht mehr gebraucht wird.</summary>
    internal async Task CancelAsync(uint id)
    {
        if (!Connected) return;
        try { await SendAsync(RemoteTunnelProtocol.Cancel, id, ReadOnlyMemory<byte>.Empty, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
    }

    /// <summary>Liest die Antworten des Agents und verteilt sie auf die wartenden Anfragen, bis die Verbindung endet.</summary>
    internal async Task RunAsync(WebSocket socket, ILogger logger)
    {
        Agent.TrySetResult(socket);
        var ct = Ended.Token;
        var buffer = new byte[RemoteTunnelProtocol.ChunkSize + 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > RemoteTunnelProtocol.ChunkSize * 4) throw new InvalidDataException("Nachricht zu groß.");
                } while (!result.EndOfMessage);
                var data = message.ToArray();
                if (data.Length < 5) continue;
                var id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(1));
                if (!_responses.TryGetValue(id, out var channel)) continue;
                var item = (data[0], data[5..]);
                // Wartet, wenn der Browser langsam liest; nach 60 s ohne Fortschritt wird die Anfrage verworfen.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(TimeSpan.FromSeconds(60));
                try { await channel.Writer.WriteAsync(item, wait.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    _responses.TryRemove(id, out _);
                    channel.Writer.TryComplete();
                    _ = SendAsync(RemoteTunnelProtocol.Cancel, id, ReadOnlyMemory<byte>.Empty, CancellationToken.None);
                }
                if (item.Item1 is RemoteTunnelProtocol.ResponseEnd or RemoteTunnelProtocol.Error) channel.Writer.TryComplete();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or InvalidDataException) { }
        finally
        {
            Ended.Cancel();
            foreach (var c in _responses.Values) c.Writer.TryComplete();
            logger.LogInformation("Tunnel {Token} zu {Target} beendet", Token[..6], Target.Authority);
        }
    }
}

/// <summary>Offene Tunnel im Speicher. Ungenutzte Tunnel schließen nach 15 Minuten, jeder spätestens nach 8 Stunden.</summary>
public sealed class TunnelStore : IDisposable
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromHours(8);
    private readonly ConcurrentDictionary<string, TunnelSession> _tunnels = new(StringComparer.Ordinal);
    private readonly TimeProvider time;
    private readonly ITimer _cleanup;

    /// <summary>Räumt auch von selbst auf: Nach „In eigenem Tab öffnen“ ist kein Fenster mehr da, das den Tunnel schließt.</summary>
    public TunnelStore(TimeProvider time)
    {
        this.time = time;
        _cleanup = time.CreateTimer(_ => Cleanup(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public void Dispose() => _cleanup.Dispose();

    public TunnelSession Create(Guid relaySessionId, Guid agentId, Guid? userId, string userName, string deviceName, Uri target)
    {
        Cleanup();
        var now = time.GetUtcNow();
        var tunnel = new TunnelSession
        {
            // 192 Bit Zufall, URL-tauglich. Das Token ist der Zugriffsschlüssel.
            Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_'),
            RelaySessionId = relaySessionId, AgentId = agentId, UserId = userId, UserName = userName, DeviceName = deviceName,
            Target = target, CreatedUtc = now, LastUsedUtc = now,
        };
        _tunnels[tunnel.Token] = tunnel;
        return tunnel;
    }

    public TunnelSession? Find(string token)
    {
        Cleanup();
        return _tunnels.TryGetValue(token, out var t) && !t.Ended.IsCancellationRequested ? t : null;
    }

    public TunnelSession? FindByRelay(Guid relaySessionId) => _tunnels.Values.FirstOrDefault(t => t.RelaySessionId == relaySessionId);

    public void Touch(TunnelSession tunnel) => tunnel.LastUsedUtc = time.GetUtcNow();

    public void Close(TunnelSession tunnel)
    {
        _tunnels.TryRemove(tunnel.Token, out _);
        try { tunnel.Ended.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Offene Tunnel eines Benutzers zu einem Gerät, der neueste zuerst.</summary>
    public IReadOnlyList<TunnelSession> ForUser(Guid? userId, Guid agentId)
    {
        Cleanup();
        return _tunnels.Values.Where(t => t.UserId == userId && t.AgentId == agentId && t.Connected).OrderByDescending(t => t.CreatedUtc).ToList();
    }

    private void Cleanup()
    {
        var now = time.GetUtcNow();
        foreach (var t in _tunnels.Values)
        {
            var neverConnected = !t.Agent.Task.IsCompleted && now - t.CreatedUtc > RemoteSessionStore.PairingTimeout;
            if (t.Ended.IsCancellationRequested || neverConnected || now - t.LastUsedUtc > IdleTimeout || now - t.CreatedUtc > MaxLifetime)
                Close(t);
        }
    }
}
