using System.Diagnostics;
using System.IO.Pipes;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Remote;

/// <summary>Ein gestarteter Sitzungs-Helfer.</summary>
public interface IHelperProcess : IDisposable
{
    int ProcessId { get; }
    void Kill();
}

/// <summary>Startet den Sitzungs-Helfer im richtigen Kontext (Windows: Konsolensitzung).</summary>
public interface IHelperLauncher
{
    IHelperProcess Launch(string pipeName);
}

/// <summary>
/// Dienstseite der Fernwartung: baut auf Anforderung des Servers den Relay-WebSocket auf, startet den
/// Sitzungs-Helfer und reicht Nachrichten zwischen beiden durch. Strg+Alt+Entf löst der Dienst selbst aus,
/// weil Windows das nur Diensten erlaubt.
/// </summary>
public sealed class RemoteDesktopHost(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    ServerCertificateValidator certificateValidator,
    IHelperLauncher launcher,
    ILogger<RemoteDesktopHost> logger)
{
    public const string PipePrefix = "bastion-rd-";
    private const int MaxSessions = 4;
    private const int MaxViewerMessage = 64 * 1024;

    private int _active;

    public void Start(RemoteDesktopRequest request, CancellationToken stoppingToken)
    {
        if (Interlocked.Increment(ref _active) > MaxSessions)
        {
            Interlocked.Decrement(ref _active);
            logger.LogWarning("Fernwartung {Session} abgelehnt: zu viele gleichzeitige Sitzungen", request.SessionId);
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await RunAsync(request, stoppingToken); }
            catch (Exception ex) { logger.LogWarning("Fernwartung {Session} fehlgeschlagen: {Message}", request.SessionId, ex.Message); }
            finally { Interlocked.Decrement(ref _active); }
        }, CancellationToken.None);
    }

    private async Task RunAsync(RemoteDesktopRequest request, CancellationToken stoppingToken)
    {
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        logger.LogInformation("Fernwartung {Session} angefordert von {User}", request.SessionId, request.RequestedBy);

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        ws.Options.SetRequestHeader(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        ws.Options.RemoteCertificateValidationCallback = certificateValidator.Callback;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            await ws.ConnectAsync(RelayUri(state.ServerUrl, request.SessionId), connectTimeout.Token);
        }

        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = session.Token;
        var pipeName = PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        IHelperProcess helper;
        try
        {
            helper = launcher.Launch(pipeName);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Sitzungs-Helfer ließ sich nicht starten: {Message}", ex.Message);
            await SendAsync(ws, FrameEncoder.StatusMessage($"Fernwartung konnte nicht gestartet werden: {ex.Message}"), ct);
            await CloseAsync(ws);
            return;
        }

        using (helper)
        {
            try
            {
                using (var acceptTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    acceptTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                    await pipe.WaitForConnectionAsync(acceptTimeout.Token);
                }
                // Nur genau der eben gestartete Prozess darf an der Pipe hängen.
                if (OperatingSystem.IsWindows() && WindowsSessionLauncher.ClientProcessId(pipe) != helper.ProcessId)
                    throw new InvalidOperationException("Unerwarteter Prozess an der Pipe.");

                var framed = new FramedStream(pipe);
                var toViewer = PipeToSocketAsync(framed, ws, ct);
                var toHelper = SocketToPipeAsync(ws, framed, ct);
                await Task.WhenAny(toViewer, toHelper);
                logger.LogInformation("Fernwartung {Session} beendet", request.SessionId);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                await SendAsync(ws, FrameEncoder.StatusMessage("Der Sitzungs-Helfer hat sich nicht gemeldet."), CancellationToken.None);
            }
            finally
            {
                session.Cancel();
                helper.Kill();
                await CloseAsync(ws);
            }
        }
    }

    private static async Task PipeToSocketAsync(FramedStream pipe, ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (await pipe.ReadAsync(ct) is { } message)
                await ws.SendAsync(message, WebSocketMessageType.Binary, true, ct);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException) { }
    }

    private async Task SocketToPipeAsync(ClientWebSocket ws, FramedStream pipe, CancellationToken ct)
    {
        var buffer = new byte[MaxViewerMessage];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var count = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    if (count == buffer.Length)
                        throw new InvalidDataException("Nachricht vom Browser zu groß.");
                    result = await ws.ReceiveAsync(buffer.AsMemory(count), ct);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    count += result.Count;
                } while (!result.EndOfMessage);

                if (count == 0) continue;
                if (buffer[0] == RemoteDesktopProtocol.CtrlAltDel)
                {
                    SendCtrlAltDel();
                    continue;
                }
                await pipe.WriteAsync(buffer.AsMemory(0, count), ct);
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or InvalidDataException) { }
    }

    private void SendCtrlAltDel()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            WindowsSessionLauncher.SendSecureAttentionSequence();
            logger.LogInformation("Strg+Alt+Entf ausgelöst");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Strg+Alt+Entf fehlgeschlagen: {Message}", ex.Message);
        }
    }

    internal Uri RelayUri(string serverUrl, Guid sessionId)
    {
        var server = new Uri(serverUrl);
        if (server.Scheme != Uri.UriSchemeHttps && !(server.Scheme == Uri.UriSchemeHttp && options.Value.AllowInsecureHttp))
            throw new InvalidOperationException("ServerUrl muss https:// verwenden.");
        var builder = new UriBuilder(new Uri(server, string.Format(AgentProtocol.RelayAgentPathFormat, sessionId)))
        {
            Scheme = server.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
        };
        return builder.Uri;
    }

    private static async Task SendAsync(ClientWebSocket ws, byte[] message, CancellationToken ct)
    {
        try { await ws.SendAsync(message, WebSocketMessageType.Binary, true, ct); } catch (Exception) { }
    }

    private static async Task CloseAsync(ClientWebSocket ws)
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

/// <summary>Helfer als normaler Kindprozess (Linux/macOS; dort folgt die Bildaufnahme später).</summary>
public sealed class ChildProcessLauncher : IHelperLauncher
{
    public IHelperProcess Launch(string pipeName)
    {
        var (file, prefix) = SelfCommand();
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in prefix) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(DesktopHelper.Command);
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Prozess startet nicht.");
        return new ChildHelper(process);
    }

    /// <summary>Programmdatei des Agents. In der Entwicklung läuft er über "dotnet bastion-agent.dll".</summary>
    internal static (string File, string[] Prefix) SelfCommand()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("Programmpfad unbekannt.");
        var name = Path.GetFileNameWithoutExtension(path);
        if (string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
            return (path, [Path.Combine(AppContext.BaseDirectory, "bastion-agent.dll")]);
        return (path, []);
    }

    private sealed class ChildHelper(Process process) : IHelperProcess
    {
        public int ProcessId => process.Id;
        public void Kill() { try { if (!process.HasExited) process.Kill(); } catch (Exception) { } }
        public void Dispose() => process.Dispose();
    }
}
