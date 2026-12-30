using System.Net.WebSockets;
using System.Security.Cryptography;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote;

/// <summary>Verbindung zum Browser über das Relay, auf Wunsch Ende-zu-Ende verschlüsselt.</summary>
internal sealed class ViewerLink(ClientWebSocket socket, int maxMessage) : IDisposable
{
    private readonly byte[] _buffer = new byte[maxMessage + RemoteSeal.Overhead];
    private readonly SemaphoreSlim _sending = new(1, 1);
    private RemoteSeal? _seal;

    /// <summary>Leer = nicht verschlüsselt.</summary>
    public string Code => _seal?.Code ?? "";

    public async Task HandshakeAsync(Guid session, ECDsa identity, CancellationToken ct)
        => _seal = await RemoteSeal.AcceptAsync(session, identity, async () => (await ReceiveAsync(ct))?.ToArray(), message => SendAsync(message, ct));

    public async Task SendAsync(byte[] message, CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try { await socket.SendAsync(_seal is null ? message : _seal.Seal(message), WebSocketMessageType.Binary, true, ct); }
        finally { _sending.Release(); }
    }

    /// <summary>Meldungen an den Techniker: Kommen sie nicht an, ist es nicht schlimm.</summary>
    public async Task TrySendAsync(byte[] message, CancellationToken ct)
    {
        try { await SendAsync(message, ct); } catch (Exception) { }
    }

    /// <summary>Die nächste Nachricht. Sie gilt nur bis zum nächsten Aufruf. null = der Browser ist weg.</summary>
    public async Task<ArraySegment<byte>?> ReceiveAsync(CancellationToken ct)
    {
        var count = 0;
        ValueWebSocketReceiveResult result;
        do
        {
            if (count == _buffer.Length) throw new InvalidDataException("Nachricht vom Browser zu groß.");
            result = await socket.ReceiveAsync(_buffer.AsMemory(count), ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            count += result.Count;
        } while (!result.EndOfMessage);
        return new ArraySegment<byte>(_buffer, 0, count) is var message && _seal is null ? message : _seal!.Open(message);
    }

    public void Dispose() => _seal?.Dispose(); // _sending bleibt: Eine letzte Meldung kann noch warten
}
