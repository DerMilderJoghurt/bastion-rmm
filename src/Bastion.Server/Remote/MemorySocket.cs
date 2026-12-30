using System.Net.WebSockets;
using System.Threading.Channels;

namespace Bastion.Server.Remote;

/// <summary>
/// Zwei WebSockets, die im Speicher miteinander verbunden sind (ab 0.113.0). Damit läuft eine Sitzung, deren Gegenseite der Server selbst ist,
/// durch dasselbe Relay wie alle anderen: mit Zeiten, Protokoll und Trennen von außen.
/// </summary>
internal sealed class MemorySocket : WebSocket
{
    private sealed record Part(ReadOnlyMemory<byte> Data, WebSocketMessageType Type, bool End);

    private readonly ChannelReader<Part> _in;
    private readonly ChannelWriter<Part> _out;
    private Part? _rest;
    private WebSocketState _state = WebSocketState.Open;

    private MemorySocket(ChannelReader<Part> read, ChannelWriter<Part> write) => (_in, _out) = (read, write);

    public static (WebSocket A, WebSocket B) Pair()
    {
        // Volle Puffer bremsen den Schreibenden, wie bei einer echten Verbindung.
        var (one, two) = (Channel.CreateBounded<Part>(64), Channel.CreateBounded<Part>(64));
        return (new MemorySocket(one.Reader, two.Writer), new MemorySocket(two.Reader, one.Writer));
    }

    public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken ct)
    {
        if (_rest is null)
        {
            try { _rest = await _in.ReadAsync(ct); }
            catch (ChannelClosedException) { _state = WebSocketState.Closed; return new(0, WebSocketMessageType.Close, true); }
        }
        var (data, type, end) = _rest;
        var n = Math.Min(buffer.Length, data.Length);
        data[..n].CopyTo(buffer);
        _rest = n < data.Length ? new(data[n..], type, end) : null;
        return new(n, type, end && _rest is null);
    }

    public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct)
        => await ReceiveAsync(buffer.AsMemory(), ct) is var r ? new(r.Count, r.MessageType, r.EndOfMessage) : null!;

    public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct)
    {
        try { await _out.WriteAsync(new(buffer.ToArray(), type, end), ct); }
        catch (ChannelClosedException) { throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely); }
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken ct) => SendAsync(buffer.AsMemory(), type, end, ct).AsTask();

    public override Task CloseOutputAsync(WebSocketCloseStatus status, string? text, CancellationToken ct)
    {
        _out.TryComplete();
        _state = WebSocketState.Closed;
        return Task.CompletedTask;
    }
    public override Task CloseAsync(WebSocketCloseStatus status, string? text, CancellationToken ct) => CloseOutputAsync(status, text, ct);
    public override void Abort() => Dispose();
    public override void Dispose() { _out.TryComplete(); _state = WebSocketState.Closed; }

    public override WebSocketState State => _state;
    public override WebSocketCloseStatus? CloseStatus => null;
    public override string? CloseStatusDescription => null;
    public override string? SubProtocol => null;
}
