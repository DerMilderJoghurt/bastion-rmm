using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace Bastion.Server.Credentials;

/// <summary>Der Tunnel kam nicht zustande. Die Meldung ist für den Benutzer gedacht.</summary>
public sealed class TunnelException(string message) : Exception(message);

/// <summary>
/// Eine TCP-Verbindung vom Server über den Agent zu SSH oder RDP (ab 0.113.0). Der Server spricht dabei dasselbe Protokoll wie Bastion Connect
/// (<see cref="RemoteNetProtocol"/>), der Agent braucht dafür nichts Neues. Das Gegenstück ist ein Port auf 127.0.0.1, der genau eine Verbindung annimmt.
/// </summary>
public sealed class NetTunnel : IAsyncDisposable
{
    private const uint Flow = 1;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Channel<byte[]?> _inbox = Channel.CreateUnbounded<byte[]?>();
    private readonly SemaphoreSlim _credit = new(0), _sending = new(1, 1);
    private readonly RemoteSessionStore _sessions;
    private readonly RemoteSession _session;
    private readonly TaskCompletionSource<string?> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _window = RemoteNetProtocol.Window;

    public int Port { get; private set; }

    private NetTunnel(RemoteSessionStore sessions, RemoteSession session) => (_sessions, _session) = (sessions, session);

    /// <param name="host">Ziel hinter dem Gerät, null = das Gerät selbst.</param>
    /// <param name="scope">Auftrag an den Agent, null = genau dieses Ziel.</param>
    public static async Task<NetTunnel> OpenAsync(RemoteSessionStore sessions, IHubContext<AgentHub, IAgentHubClient> hub, AgentEntity agent, string user, string mode, int port, string? host, string? scope, CancellationToken ct)
    {
        // Ohne Benutzer: Zeiten und Protokoll führt die Sitzung des Browsers.
        var session = sessions.Create(agent.Id, user, kind: RemoteChannelKinds.Net, deviceName: agent.Hostname);
        session.TryClaimViewer();
        var tunnel = new NetTunnel(sessions, session);
        session.Handler = tunnel.RunAsync;
        try
        {
            await hub.Clients.Group(AgentHub.GroupFor(agent.Id)).StartChannel(new RemoteChannelRequest(session.Id, RemoteChannelKinds.Net, user, scope ?? ConnectModes.Scope(mode, port, host)));
            var socket = await session.Agent.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            var open = new byte[12];
            open[0] = RemoteNetProtocol.Open;
            BinaryPrimitives.WriteUInt32LittleEndian(open.AsSpan(1), Flow);
            open[5] = RemoteNetProtocol.Tcp;
            if (host is not null) IPAddress.Parse(host).GetAddressBytes().CopyTo(open, 6);
            BinaryPrimitives.WriteUInt16BigEndian(open.AsSpan(10), (ushort)port);
            await tunnel.SendAsync(socket, open, ct);
            if (await tunnel._opened.Task.WaitAsync(TimeSpan.FromSeconds(20), ct) is { } problem)
                throw new TunnelException($"{ConnectModes.Label(mode)} ist auf {(host ?? "dem Gerät")} nicht erreichbar (Port {port}){(problem.Length > 0 ? ": " + problem : ".")}");
            tunnel._listener.Start(1);
            tunnel.Port = ((IPEndPoint)tunnel._listener.LocalEndpoint).Port;
            _ = tunnel.BridgeAsync(socket, session.Ended.Token);
            return tunnel;
        }
        catch (Exception ex)
        {
            await tunnel.DisposeAsync();
            throw ex switch
            {
                TimeoutException => new TunnelException("Das Gerät hat nicht rechtzeitig geantwortet."),
                WebSocketException or InvalidOperationException or ObjectDisposedException => new TunnelException("Die Verbindung zum Gerät ist abgerissen."),
                OperationCanceledException when !ct.IsCancellationRequested => new TunnelException("Die Verbindung zum Gerät ist abgerissen."),
                _ => ex,
            };
        }
    }

    private async Task SendAsync(WebSocket socket, ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try { await socket.SendAsync(message, WebSocketMessageType.Binary, true, ct); }
        finally { _sending.Release(); }
    }

    private static byte[] Frame(byte type, ReadOnlySpan<byte> body)
    {
        var frame = new byte[5 + body.Length];
        frame[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1), Flow);
        body.CopyTo(frame.AsSpan(5));
        return frame;
    }

    /// <summary>Liest alles, was vom Agent kommt. Läuft, bis eine Seite endet.</summary>
    private async Task RunAsync(WebSocket socket)
    {
        var ct = _session.Ended.Token;
        var buffer = new byte[RemoteNetProtocol.ChunkSize * 2];
        try
        {
            while (true)
            {
                var length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    if (length == buffer.Length) return;
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
                    if (part.MessageType == WebSocketMessageType.Close) return;
                    length += part.Count;
                } while (!part.EndOfMessage);
                if (length < 5) continue;
                var body = buffer.AsMemory(5, length - 5);
                switch (buffer[0])
                {
                    case RemoteNetProtocol.Opened: _opened.TrySetResult(null); break;
                    case RemoteNetProtocol.AgentData: _inbox.Writer.TryWrite(body.ToArray()); break;
                    case RemoteNetProtocol.AgentEof: _inbox.Writer.TryWrite(null); break;
                    case RemoteNetProtocol.AgentWindow when body.Length >= 4: Interlocked.Add(ref _window, BinaryPrimitives.ReadInt32LittleEndian(body.Span)); _credit.Release(); break;
                    case RemoteNetProtocol.AgentClose: _opened.TrySetResult(Encoding.UTF8.GetString(body.Span)); return;
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            _opened.TrySetResult("Die Verbindung zum Gerät ist abgerissen.");
            _inbox.Writer.TryComplete();
        }
    }

    private async Task BridgeAsync(WebSocket socket, CancellationToken ct)
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), ct);
            _listener.Stop();
            client.NoDelay = true;
            var stream = client.GetStream();
            async Task ToAgent()
            {
                var buffer = new byte[RemoteNetProtocol.ChunkSize];
                while (await stream.ReadAsync(buffer, ct) is > 0 and var n)
                {
                    for (var at = 0; at < n;)
                    {
                        int room;
                        while ((room = Volatile.Read(ref _window)) <= 0) await _credit.WaitAsync(ct);
                        var size = Math.Min(room, n - at);
                        Interlocked.Add(ref _window, -size);
                        await SendAsync(socket, Frame(RemoteNetProtocol.ClientData, buffer.AsSpan(at, size)), ct);
                        at += size;
                    }
                }
                await SendAsync(socket, Frame(RemoteNetProtocol.ClientEof, []), ct);
            }
            async Task ToClient()
            {
                var consumed = 0;
                await foreach (var data in _inbox.Reader.ReadAllAsync(ct))
                {
                    if (data is null) { client.Client.Shutdown(SocketShutdown.Send); continue; }
                    await stream.WriteAsync(data, ct);
                    if ((consumed += data.Length) < RemoteNetProtocol.Window / 4) continue;
                    var report = new byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(report, consumed);
                    consumed = 0;
                    await SendAsync(socket, Frame(RemoteNetProtocol.ClientWindow, report), ct);
                }
            }
            var up = ToAgent();
            // Hört der Agent auf, ist Schluss. Hört nur unsere Seite auf, darf der Rest noch ankommen.
            await await Task.WhenAny(ToClient(), Fails(up));
        }
        catch (Exception ex) when (ex is IOException or SocketException or WebSocketException or OperationCanceledException or TimeoutException or ObjectDisposedException) { }
        finally { await DisposeAsync(); }
    }

    /// <summary>Wird nur bei einem Fehler fertig.</summary>
    private static async Task Fails(Task task)
    {
        await task;
        await Task.Delay(Timeout.Infinite, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
    }

    public ValueTask DisposeAsync()
    {
        try { _listener.Stop(); } catch (SocketException) { }
        _sessions.Remove(_session);
        return ValueTask.CompletedTask;
    }
}
