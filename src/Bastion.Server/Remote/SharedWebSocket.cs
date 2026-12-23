using System.Net.WebSockets;

namespace Bastion.Server.Remote;

/// <summary>
/// WebSocket, auf dem neben den durchgereichten Daten auch der Server selbst senden darf. Eine Nachricht kann in mehreren Teilen
/// durchlaufen, dazwischen darf nichts anderes kommen.
/// </summary>
internal sealed class SharedWebSocket(WebSocket inner) : WebSocket
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private bool _midMessage;

    /// <summary>Sendet eine ganze Nachricht neben dem durchgereichten Strom.</summary>
    public async Task SendWholeAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try { await inner.SendAsync(message, WebSocketMessageType.Binary, true, ct); }
        finally { _turn.Release(); }
    }

    /// <summary>Für den durchgereichten Strom, also immer nur von einer Stelle aus.</summary>
    public override async ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken ct)
    {
        if (!_midMessage) await _turn.WaitAsync(ct);
        _midMessage = !endOfMessage;
        try { await inner.SendAsync(buffer, messageType, endOfMessage, ct); }
        finally { if (endOfMessage) _turn.Release(); }
    }

    public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken ct)
        => SendAsync((ReadOnlyMemory<byte>)buffer, messageType, endOfMessage, ct).AsTask();

    public override WebSocketCloseStatus? CloseStatus => inner.CloseStatus;
    public override string? CloseStatusDescription => inner.CloseStatusDescription;
    public override WebSocketState State => inner.State;
    public override string? SubProtocol => inner.SubProtocol;
    public override void Abort() => inner.Abort();
    public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) => inner.CloseAsync(status, description, ct);
    public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken ct) => inner.CloseOutputAsync(status, description, ct);
    public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken ct) => inner.ReceiveAsync(buffer, ct);
    public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken ct) => inner.ReceiveAsync(buffer, ct);
    public override void Dispose() => inner.Dispose();
}
