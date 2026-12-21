using System.Buffers.Binary;

namespace Bastion.Agent.Remote;

/// <summary>
/// Nachrichten über einen Datenstrom (Named Pipe / Unix-Socket): je Nachricht u32 Länge (Little Endian) + Inhalt.
/// So bleiben die Nachrichtengrenzen zwischen Dienst und Sitzungs-Helfer erhalten.
/// </summary>
public sealed class FramedStream(Stream stream, int maxMessageBytes = FramedStream.DefaultMaxBytes)
{
    public const int DefaultMaxBytes = 64 * 1024 * 1024;

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task WriteAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)message.Length);
        await _writeLock.WaitAsync(ct);
        try
        {
            await stream.WriteAsync(header, ct);
            await stream.WriteAsync(message, ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>Liest die nächste Nachricht, oder null, wenn die Gegenseite den Strom geschlossen hat.</summary>
    public async Task<byte[]?> ReadAsync(CancellationToken ct)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(header, ct))
            return null;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > maxMessageBytes)
            throw new InvalidDataException($"Nachricht zu groß ({length} Bytes).");
        var body = new byte[length];
        if (length > 0 && !await ReadExactlyOrEndAsync(body, ct))
            throw new EndOfStreamException("Verbindung mitten in einer Nachricht beendet.");
        return body;
    }

    private async Task<bool> ReadExactlyOrEndAsync(byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("Verbindung mitten in einer Nachricht beendet.");
            }
            read += n;
        }
        return true;
    }
}
