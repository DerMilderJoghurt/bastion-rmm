using System.Diagnostics;
using System.IO.Compression;
using Bastion.Agent.Actions;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Agent.Services;

/// <summary>
/// Schickt das Log Stück für Stück an den Server (ab 0.80.0), damit es sich auch lesen lässt, wenn das Gerät aus ist. Wo es weitergeht, sagt der Server: Der Agent
/// merkt sich nichts, und nach einer Unterbrechung fehlt und doppelt sich keine Zeile. Einen Fehler dabei schreibt er nicht ins Log, sonst käme er nie zur Ruhe.
/// </summary>
/// <param name="send">Übergibt ein Stück; ohne Stück nur die Frage, wo es weitergeht.</param>
internal sealed class LogUpload(LogBuffer log, Func<AgentLogPart?, CancellationToken, Task<AgentLogReply>> send)
{
    /// <summary>Alles auf einmal wäre für einen Server mit vielen Geräten zu viel. Warnungen und Fehler kommen bald, das Übrige gesammelt.</summary>
    internal static readonly TimeSpan Usual = TimeSpan.FromMinutes(5), Urgent = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _one = new(1, 1);
    private AgentLogReply? _known;

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            // Nach einem Neustart des Servers kommen alle Agents zugleich.
            await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5, 45)), ct);
            while (true)
            {
                log.TakeUrgent();
                await SendAsync(ct);
                var since = Stopwatch.StartNew();
                while (since.Elapsed < Usual && !(since.Elapsed >= Urgent && log.IsUrgent)) await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
        catch (HubException) { } // Server vor 0.74.0
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or IOException) { } // Verbindung weg, nach dem nächsten Verbinden geht es weiter
    }

    /// <summary>Schickt alles, was der Server noch nicht hat.</summary>
    public async Task SendAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            // Beim ersten Mal und solange der Server keine Logs will, nur nachfragen.
            if (_known is not { On: true }) _known = await send(null, ct);
            while (_known.On && log.Next(_known.Position, AgentLogPart.MaxText) is { } next)
            {
                var before = _known.Position;
                _known = await send(new AgentLogPart(before, next.To, Pack(next.Text)), ct);
                if (_known.Position == before) break; // nicht angenommen, beim nächsten Mal wieder
                await Task.Delay(100, ct);
            }
        }
        finally { _one.Release(); }
    }

    internal static byte[] Pack(ReadOnlySpan<byte> text)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal)) gzip.Write(text);
        return buffer.ToArray();
    }
}
