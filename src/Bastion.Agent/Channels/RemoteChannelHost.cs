using System.Net.WebSockets;
using Bastion.Agent.Remote;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Baut für Remote-Shell und Dateibrowser den Relay-WebSocket auf und übergibt ihn an den passenden Handler.
/// Läuft im Dienst selbst (Windows: SYSTEM, Linux/macOS: root), nicht in der Benutzersitzung.
/// </summary>
public sealed class RemoteChannelHost(
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    RemoteDesktopHost desktopHost,
    ILoggerFactory loggers)
{
    private const int MaxChannels = 12;
    private int _active;
    private readonly ILogger _logger = loggers.CreateLogger<RemoteChannelHost>();

    public void Start(RemoteChannelRequest request, CancellationToken stoppingToken)
    {
        if (Interlocked.Increment(ref _active) > MaxChannels)
        {
            Interlocked.Decrement(ref _active);
            _logger.LogWarning("Kanal {Session} abgelehnt: zu viele gleichzeitige Kanäle", request.SessionId);
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await RunAsync(request, stoppingToken); }
            catch (Exception ex) { _logger.LogWarning("Kanal {Kind} {Session} fehlgeschlagen: {Message}", request.Kind, request.SessionId, ex.Message); }
            finally { Interlocked.Decrement(ref _active); Bastion.Agent.Platform.MemoryRelief.Soon(); }
        }, CancellationToken.None);
    }

    private async Task RunAsync(RemoteChannelRequest request, CancellationToken stoppingToken)
    {
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        _logger.LogInformation("{Kind} {Session} angefordert von {User}", request.Kind switch { RemoteChannelKinds.Shell => "Remote-Shell", RemoteChannelKinds.Tunnel => "Tunnel", RemoteChannelKinds.Console => "VM-Konsole", RemoteChannelKinds.Net => "Netzverbindung", _ => "Dateibrowser" },
            request.SessionId, request.RequestedBy);

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        ws.Options.SetRequestHeader(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        ws.Options.RemoteCertificateValidationCallback = certificateValidator.Callback;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            await ws.ConnectAsync(desktopHost.RelayUri(state.ServerUrl, request.SessionId), connectTimeout.Token);
        }

        var channel = new ChannelSocket(ws);
        try
        {
            switch (request.Kind)
            {
                case RemoteChannelKinds.Shell:
                    await new ShellChannel(channel, request.Option, loggers.CreateLogger<ShellChannel>()).RunAsync(stoppingToken);
                    break;
                case RemoteChannelKinds.Files:
                    if (RemoteFilesProtocol.AccountOf(request.Option) is { } account)
                    {
                        UserFiles? user = null;
                        var problem = "Dateien in der Sitzung eines Benutzers gibt es nur unter Windows.";
                        try { if (OperatingSystem.IsWindows()) user = UserFiles.Open(account); } catch (InvalidOperationException ex) { problem = ex.Message; }
                        if (user is null || !OperatingSystem.IsWindows())
                        {
                            // Der Grund kommt als Antwort im Browser an, sonst stünde dort nur „Verbindung beendet“.
                            _logger.LogWarning("Dateibrowser {Session} als {Account}: {Problem}", request.SessionId, account, problem);
                            await new FilesChannel(channel, loggers.CreateLogger<FilesChannel>(), problem: problem).RunAsync(stoppingToken);
                            break;
                        }
                        using var own = user;
                        _logger.LogInformation("Dateibrowser {Session} läuft mit den Rechten von {Account}", request.SessionId, user.Account);
                        await user.RunAsync(ct => new FilesChannel(channel, new ServiceLogger<FilesChannel>(loggers.CreateLogger<FilesChannel>()), user).RunAsync(ct), stoppingToken);
                        break;
                    }
                    await new FilesChannel(channel, loggers.CreateLogger<FilesChannel>()).RunAsync(stoppingToken);
                    break;
                case RemoteChannelKinds.Tunnel:
                    var target = RemoteTunnelProtocol.NormalizeTarget(request.Option)
                                 ?? throw new InvalidOperationException("Ungültiges Tunnel-Ziel.");
                    await new TunnelChannel(channel, target, loggers.CreateLogger<TunnelChannel>()).RunAsync(stoppingToken);
                    break;
                case RemoteChannelKinds.Net:
                    var scope = NetScope.Parse(request.Option) ?? throw new InvalidOperationException("Ungültige Netzverbindung.");
                    await new NetChannel(channel, scope, loggers.CreateLogger<NetChannel>()).RunAsync(stoppingToken);
                    break;
                case RemoteChannelKinds.Console:
                    await new ConsoleChannel(channel, request.Option, loggers.CreateLogger<ConsoleChannel>()).RunAsync(stoppingToken);
                    break;
            }
        }
        finally
        {
            await channel.CloseAsync();
            _logger.LogInformation("Kanal {Session} beendet", request.SessionId);
        }
    }
}

/// <summary>WebSocket mit Sendesperre (mehrere Aufgaben dürfen senden) und ganzen Nachrichten beim Empfang.</summary>
public sealed class ChannelSocket(WebSocket ws)
{
    private readonly SemaphoreSlim _send = new(1, 1);

    /// <param name="ct">Bricht das Warten auf die Reihe ab, ohne <paramref name="line"/> auch das Senden selbst.</param>
    /// <param name="line">Bricht nur das Senden ab. Ein halb gesendetes Paket beendet nämlich die ganze Verbindung, deshalb gehört
    /// hierher das Ende der Sitzung und nicht das Abbrechen einer einzelnen Übertragung.</param>
    public async Task SendAsync(byte type, ReadOnlyMemory<byte> payload, CancellationToken ct, uint? id = null, CancellationToken? line = null)
    {
        var header = id is null ? 1 : 5;
        var buffer = new byte[header + payload.Length];
        buffer[0] = type;
        if (id is { } v) System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(1), v);
        payload.CopyTo(buffer.AsMemory(header));
        await _send.WaitAsync(ct);
        try { await ws.SendAsync(buffer, WebSocketMessageType.Binary, true, line ?? ct); }
        finally { _send.Release(); }
    }

    /// <summary>Nachricht ohne Typ-Byte (VM-Konsole: roher RFB-Strom bzw. Text).</summary>
    public async Task SendRawAsync(ReadOnlyMemory<byte> payload, WebSocketMessageType type, CancellationToken ct)
    {
        await _send.WaitAsync(ct);
        try { await ws.SendAsync(payload, type, true, ct); }
        finally { _send.Release(); }
    }

    public Task SendTextAsync(byte type, string text, CancellationToken ct)
        => SendAsync(type, System.Text.Encoding.UTF8.GetBytes(text), ct);

    /// <summary>Nächste ganze Nachricht oder null, wenn die Verbindung endet. Zu große Nachrichten beenden die Verbindung.</summary>
    public async Task<byte[]?> ReceiveAsync(int maxSize, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, result.Count);
            if (message.Length > maxSize) throw new InvalidDataException("Nachricht zu groß.");
            if (result.EndOfMessage) return message.ToArray();
        }
    }

    public async Task CloseAsync()
    {
        if (ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Sitzung beendet", timeout.Token);
        }
        catch (Exception) { }
    }
}
