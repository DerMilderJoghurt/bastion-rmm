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
    /// <summary>Wartet, bis der Helfer von selbst endet. False, wenn die Zeit abläuft.</summary>
    Task<bool> WaitForExitAsync(TimeSpan timeout);
}

/// <summary>Startet den Sitzungs-Helfer im richtigen Kontext (Windows: Konsolensitzung).</summary>
public interface IHelperLauncher
{
    /// <param name="sessionId">Windows-Sitzung, <c>null</c> = aktive Konsole.</param>
    IHelperProcess Launch(string pipeName, uint? sessionId = null);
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
    Bastion.Agent.Interface.ActiveRemoteSessions active,
    ILogger<RemoteDesktopHost> logger)
{
    public const string PipePrefix = "bastion-rd-";
    private const int MaxSessions = 4;
    // Zwischenablage und getippter Text dürfen etwas größer sein (UTF-8, bis 256 K Zeichen).
    private const int MaxViewerMessage = 1024 * 1024 + 16;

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
        var link = new HelperLink();
        // Der Benutzer am Gerät kann die Fernwartung im Agent-Fenster beenden (ab 0.53.0).
        using var listed = active.Add(request.SessionId, request.RequestedBy, () => link.TargetSession, () => _ = EndByUserAsync(ws, session));
        // Ein Leser für den Browser über alle Helfer hinweg: Beim Sitzungswechsel startet nur der Helfer neu.
        var fromViewer = SocketToHelperAsync(ws, link, ct);
        try
        {
            while (!ct.IsCancellationRequested && !fromViewer.IsCompleted)
            {
                link.Restart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!await RunHelperAsync(request, ws, link, fromViewer, ct)) break;
                if (!link.Restart.Task.IsCompleted) break; // Helfer beendet, nicht wegen Sitzungswechsel
            }
            logger.LogInformation("Fernwartung {Session} beendet", request.SessionId);
        }
        finally
        {
            session.Cancel();
            await CloseAsync(ws);
        }
    }

    private static async Task EndByUserAsync(ClientWebSocket ws, CancellationTokenSource session)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendAsync(ws, FrameEncoder.StatusMessage("Der Benutzer am Gerät hat die Fernwartung beendet."), limit.Token);
            await session.CancelAsync();
        }
        catch (ObjectDisposedException) { } // war gerade schon zu Ende
    }

    /// <summary>Verbindung zum aktuell laufenden Helfer, damit der Browser-Leser weiß, wohin.</summary>
    private sealed class HelperLink
    {
        public volatile FramedStream? Pipe;
        public uint? TargetSession;
        public TaskCompletionSource Restart = new();
    }

    /// <summary>Startet einen Helfer in der Zielsitzung und pumpt dessen Nachrichten zum Browser.</summary>
    private async Task<bool> RunHelperAsync(RemoteDesktopRequest request, ClientWebSocket ws, HelperLink link, Task fromViewer, CancellationToken ct)
    {
        var pipeName = PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        IHelperProcess helper;
        try
        {
            helper = launcher.Launch(pipeName, link.TargetSession);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Sitzungs-Helfer ließ sich nicht starten: {Message}", ex.Message);
            await SendAsync(ws, FrameEncoder.StatusMessage($"Fernwartung konnte nicht gestartet werden: {ex.Message}"), ct);
            await SendSessionsAsync(ws, link, ct);
            // Offen bleiben, damit der Browser eine andere Sitzung wählen kann.
            await Task.WhenAny(link.Restart.Task, fromViewer);
            return link.Restart.Task.IsCompleted;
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
                link.Pipe = framed;
                await SendSessionsAsync(ws, link, ct);
                await Task.WhenAny(PipeToSocketAsync(framed, ws, ct), fromViewer, link.Restart.Task);
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await SendAsync(ws, FrameEncoder.StatusMessage("Der Sitzungs-Helfer hat sich nicht gemeldet."), CancellationToken.None);
                return false;
            }
            finally
            {
                link.Pipe = null;
                // Erst die Pipe schließen: Der Helfer merkt das, stellt Auflösung, Hintergrundbild und
                // Animationen zurück und beendet sich. Nur wenn er hängt, wird er abgeschossen.
                await pipe.DisposeAsync();
                if (!await helper.WaitForExitAsync(TimeSpan.FromSeconds(5)))
                    helper.Kill();
            }
        }
    }

    private static async Task SendSessionsAsync(ClientWebSocket ws, HelperLink link, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var list = new RemoteSessionList(WindowsSessions.List(), link.TargetSession);
            await SendAsync(ws, HelperSession.TextMessage(RemoteDesktopProtocol.Sessions,
                System.Text.Json.JsonSerializer.Serialize(list, HelperSession.JsonOptions)), ct);
        }
        catch (Exception) { }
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

    private async Task SocketToHelperAsync(ClientWebSocket ws, HelperLink link, CancellationToken ct)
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
                switch (buffer[0])
                {
                    case RemoteDesktopProtocol.CtrlAltDel:
                        SendCtrlAltDel();
                        continue;
                    case RemoteDesktopProtocol.SelectSession when count >= 5:
                    {
                        var id = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(1));
                        link.TargetSession = id == uint.MaxValue ? null : id;
                        logger.LogInformation("Fernwartung: Wechsel zu Sitzung {Session}", link.TargetSession?.ToString() ?? "Konsole");
                        link.Restart.TrySetResult();
                        continue;
                    }
                }
                if (link.Pipe is { } pipe)
                {
                    try { await pipe.WriteAsync(buffer.AsMemory(0, count), ct); }
                    catch (IOException) { } // Helfer startet gerade neu
                }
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
    public IHelperProcess Launch(string pipeName, uint? sessionId = null)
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
        public async Task<bool> WaitForExitAsync(TimeSpan timeout)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                await process.WaitForExitAsync(cts.Token);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (InvalidOperationException) { return true; }
        }
        public void Dispose() => process.Dispose();
    }
}
