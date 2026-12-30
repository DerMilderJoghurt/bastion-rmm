using System.Diagnostics;
using System.IO.Pipes;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Bastion.Agent.Interface;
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
    /// <summary>Der Helfer endete, weil der Bildschirm gewechselt hat (Linux: abgemeldet oder Benutzerwechsel), und soll neu starten.</summary>
    bool WantsRestart => false;
}

/// <summary>Startet den Sitzungs-Helfer im richtigen Kontext (Windows: Konsolensitzung).</summary>
public interface IHelperLauncher
{
    /// <param name="sessionId">Windows-Sitzung, <c>null</c> = aktive Konsole.</param>
    /// <param name="background">Hintergrundmodus: verborgene Arbeitsfläche statt des Bildschirms.</param>
    IHelperProcess Launch(string pipeName, uint? sessionId = null, bool background = false);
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
    Bastion.Agent.Interface.RemoteVisitors visitors,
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
            finally { Interlocked.Decrement(ref _active); Bastion.Agent.Platform.MemoryRelief.Soon(); }
        }, CancellationToken.None);
    }

    private async Task RunAsync(RemoteDesktopRequest request, CancellationToken stoppingToken)
    {
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        logger.LogInformation("Fernwartung {Session} angefordert von {User}", request.SessionId, request.RequestedBy);

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        socket.Options.SetRequestHeader(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        socket.Options.RemoteCertificateValidationCallback = certificateValidator.Callback;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            await socket.ConnectAsync(RelayUri(state.ServerUrl, request.SessionId), connectTimeout.Token);
        }

        using var ws = new ViewerLink(socket, MaxViewerMessage);
        if (request.Sealed)
            try
            {
                using var identity = RemoteSeal.Identity(options.Value.DataDirectory);
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                // Zeigt der Browser dem Techniker erst eine Warnung, braucht der Zeit zum Lesen.
                patience.CancelAfter(TimeSpan.FromMinutes(5));
                await ws.HandshakeAsync(request.SessionId, identity, patience.Token);
                logger.LogInformation("Fernwartung {Session}: {State}", request.SessionId, ws.Code.Length > 0 ? "Ende-zu-Ende verschlüsselt" : "ohne Ende-zu-Ende-Verschlüsselung, der Browser kann es nicht");
            }
            catch (Exception ex) when (ex is CryptographicException or WebSocketException or OperationCanceledException or InvalidDataException)
            {
                logger.LogWarning("Fernwartung {Session}: Verschlüsselung nicht aufgebaut: {Message}", request.SessionId, ex.Message);
                await CloseAsync(socket);
                return;
            }

        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var ct = session.Token;
        var link = new HelperLink();
        // Der Benutzer am Gerät kann die Fernwartung im Agent-Fenster beenden (ab 0.53.0).
        ActiveRemoteSessions.Entry? entry = null;
        entry = active.Add(new(request.SessionId, request.RequestedBy, DateTimeOffset.UtcNow, () => link.TargetSession, () =>
        {
            entry!.EndedByUser = true;
            entry.Shown = false;
            _ = EndByUserAsync(ws, session);
        }, request.ViewOnly, request.User) { Shown = false, Code = ws.Code });
        // Ein Leser für den Browser über alle Helfer hinweg: Beim Sitzungswechsel startet nur der Helfer neu.
        var fromViewer = SocketToHelperAsync(ws, link, request, entry, ct);
        try
        {
            while (!ct.IsCancellationRequested && !fromViewer.IsCompleted)
            {
                link.Restart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // Vor jedem Start, auch beim Wechsel in die Sitzung eines anderen Benutzers.
                if (!await AllowedAsync(entry, ws, fromViewer, ct)) break;
                entry.Shown = true;
                if (!await RunHelperAsync(request, ws, link, entry, fromViewer, ct)) break;
                if (!link.Restart.Task.IsCompleted) break; // Helfer beendet, nicht wegen Sitzungswechsel
            }
            logger.LogInformation("Fernwartung {Session} beendet", request.SessionId);
        }
        finally
        {
            session.Cancel();
            Recording(entry, false);
            Locked(entry, false, "");
            active.Remove(entry);
            visitors.Ended(entry);
            await CloseAsync(socket);
        }
    }

    /// <summary>Fragt den Benutzer am Gerät, falls es der Server verlangt. Schließt der Techniker vorher die Seite, verschwindet die Frage.</summary>
    private async Task<bool> AllowedAsync(ActiveRemoteSessions.Entry entry, ViewerLink ws, Task fromViewer, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var asking = visitors.AllowAsync(entry, text => ws.TrySendAsync(FrameEncoder.StatusMessage(text), ct), stop.Token);
        if (await Task.WhenAny(asking, fromViewer) != asking)
        {
            await stop.CancelAsync();
            try { await asking; } catch (OperationCanceledException) { }
            return false;
        }
        if (await asking is not { } reason) return true;
        await ws.TrySendAsync(FrameEncoder.StatusMessage(reason), ct);
        return false;
    }

    private static async Task EndByUserAsync(ViewerLink ws, CancellationTokenSource session)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await ws.TrySendAsync(FrameEncoder.StatusMessage("Der Benutzer am Gerät hat die Fernwartung beendet."), limit.Token);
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
    private async Task<bool> RunHelperAsync(RemoteDesktopRequest request, ViewerLink ws, HelperLink link, ActiveRemoteSessions.Entry entry, Task fromViewer, CancellationToken ct)
    {
        var pipeName = PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        await using var pipe = HelperDoor.Open(pipeName);

        IHelperProcess helper;
        try
        {
            helper = launcher.Launch(pipeName, link.TargetSession);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Sitzungs-Helfer ließ sich nicht starten: {Message}", ex.Message);
            await ws.TrySendAsync(FrameEncoder.StatusMessage(ex is Mac.NobodyThereException ? ex.Message : $"Fernwartung konnte nicht gestartet werden: {ex.Message}"), ct);
            await SendSessionsAsync(ws, link, ct);
            if (OperatingSystem.IsMacOS() && ex is Mac.NobodyThereException)
            {
                while (!fromViewer.IsCompleted && MacConsole.User() is null) await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(3), ct), fromViewer);
                return !fromViewer.IsCompleted && link.Restart.TrySetResult();
            }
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
                    acceptTimeout.CancelAfter(TimeSpan.FromSeconds(OperatingSystem.IsMacOS() ? 40 : 20)); // der erste Start prüft dort die Signatur
                    await pipe.WaitAsync(helper, acceptTimeout.Token);
                }

                var framed = new FramedStream(pipe.Stream);
                link.Pipe = framed;
                await SendSessionsAsync(ws, link, ct);
                await Task.WhenAny(PipeToSocketAsync(framed, ws, helper, entry, ct), fromViewer, link.Restart.Task);
                if (!fromViewer.IsCompleted && !link.Restart.Task.IsCompleted && await helper.WaitForExitAsync(TimeSpan.FromSeconds(2)) && helper.WantsRestart)
                {
                    await ws.TrySendAsync(FrameEncoder.StatusMessage("Der Bildschirm wechselt, einen Moment …"), ct);
                    await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(2), ct), fromViewer);
                    link.Restart.TrySetResult();
                }
                return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await ws.TrySendAsync(FrameEncoder.StatusMessage("Der Sitzungs-Helfer hat sich nicht gemeldet."), CancellationToken.None);
                return false;
            }
            finally
            {
                if (!link.Restart.Task.IsCompleted || fromViewer.IsCompleted) await LockAfterAsync(request, link.Pipe);
                link.Pipe = null;
                Locked(entry, false, ""); // die Sperre endet mit dem Helfer
                // Erst die Pipe schließen: Der Helfer merkt das, stellt Auflösung, Hintergrundbild und
                // Animationen zurück und beendet sich. Nur wenn er hängt, wird er abgeschossen.
                await pipe.DisposeAsync();
                if (!await helper.WaitForExitAsync(TimeSpan.FromSeconds(5)))
                    helper.Kill();
            }
        }
    }

    /// <summary>
    /// Nach der letzten Fernwartung den Bildschirm sperren, falls der Server das verlangt (ab 0.77.0). Das kann nur der Helfer, er läuft in der Sitzung.
    /// Wer nur zugesehen hat, konnte auch nichts entsperren.
    /// </summary>
    private async Task LockAfterAsync(RemoteDesktopRequest request, FramedStream? pipe)
    {
        if (request.User?.LockAfter != true || request.ViewOnly || active.All.Any(e => e.Id != request.SessionId && !e.ViewOnly)) return;
        try
        {
            if (pipe is null) throw new IOException("Der Sitzungs-Helfer läuft nicht mehr.");
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await pipe.WriteAsync(new byte[] { RemoteDesktopProtocol.LockScreen }, limit.Token);
            // Erst lesen lassen, dann schließen: Sonst verwirft Windows, was noch in der Pipe steht.
            await Task.Delay(400, CancellationToken.None);
            logger.LogInformation("Fernwartung {Session}: Bildschirm gesperrt", request.SessionId);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogWarning("Fernwartung {Session}: Bildschirm ließ sich nicht sperren: {Message}", request.SessionId, ex.Message);
        }
    }

    private static async Task SendSessionsAsync(ViewerLink ws, HelperLink link, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var list = new RemoteSessionList(WindowsSessions.List(), link.TargetSession);
            await ws.TrySendAsync(HelperSession.TextMessage(RemoteDesktopProtocol.Sessions,
                System.Text.Json.JsonSerializer.Serialize(list, HelperSession.JsonOptions)), ct);
        }
        catch (Exception) { }
    }

    private async Task PipeToSocketAsync(FramedStream pipe, ViewerLink ws, IHelperProcess helper, ActiveRemoteSessions.Entry entry, CancellationToken ct)
    {
        try
        {
            while (await pipe.ReadAsync(ct) is { } message)
            {
                if (OperatingSystem.IsMacOS() && helper is Mac.MacHelper mac && message is [DesktopHelper.RestartMessage]) { mac.WantsRestart = true; return; }
                if (message is [RemoteDesktopProtocol.InputLockState, var state, ..])
                    Locked(entry, state == RemoteDesktopProtocol.InputLockOn, System.Text.Encoding.UTF8.GetString(message.AsSpan(2)));
                await ws.SendAsync(message, ct);
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException) { }
    }

    /// <summary>Hält fest, was der Techniker macht: für die Meldung am Gerät und für das Protokoll am Server.</summary>
    private void Recording(ActiveRemoteSessions.Entry entry, bool on)
    {
        if (entry.Recording == on) return;
        entry.Recording = on;
        logger.LogInformation("Fernwartung {Session}: Aufnahme {State}", entry.Id, on ? "gestartet" : "beendet");
        visitors.Report(entry, on ? RemoteAnswers.RecordStarted : RemoteAnswers.RecordStopped, "");
    }

    private void Locked(ActiveRemoteSessions.Entry entry, bool on, string reason)
    {
        if (entry.InputLocked == on) return;
        entry.InputLocked = on;
        logger.LogInformation("Fernwartung {Session}: Eingabe am Gerät {State}. {Reason}", entry.Id, on ? "gesperrt" : "wieder frei", reason);
        visitors.Report(entry, on ? RemoteAnswers.InputLocked : RemoteAnswers.InputFree, reason);
    }

    private async Task SocketToHelperAsync(ViewerLink ws, HelperLink link, RemoteDesktopRequest request, ActiveRemoteSessions.Entry entry, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (await ws.ReceiveAsync(ct) is not { } buffer) return;
                var count = buffer.Count;
                if (count == 0 || !request.Allows(buffer[0])) continue;
                switch (buffer[0])
                {
                    case RemoteDesktopProtocol.CtrlAltDel:
                        // Der Helfer erfährt es vorher: Dann hält er eine Eingabesperre, statt sie für einen Hilferuf des Benutzers zu halten.
                        if (link.Pipe is { } helper) try { await helper.WriteAsync(buffer[..1], ct); } catch (IOException) { }
                        SendCtrlAltDel();
                        continue;
                    case RemoteDesktopProtocol.Record when count >= 2:
                        Recording(entry, buffer[1] != 0);
                        await ws.SendAsync([RemoteDesktopProtocol.RecordState, buffer[1] != 0 ? (byte)1 : (byte)0], ct);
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
                    try { await pipe.WriteAsync(buffer, ct); }
                    catch (IOException) { } // Helfer startet gerade neu
                }
            }
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or InvalidDataException) { }
        catch (CryptographicException ex) { logger.LogWarning("Fernwartung {Session} abgebrochen: {Message}", entry.Id, ex.Message); }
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

/// <summary>Eingang für genau einen Helfer: eine Named Pipe, auf dem Mac ein Socket, weil der Helfer dort dem Benutzer gehört.</summary>
internal abstract class HelperDoor : IAsyncDisposable
{
    public abstract Stream Stream { get; }
    /// <summary>Wartet auf den Helfer. Nur genau der eben gestartete Prozess darf hier hängen.</summary>
    public abstract Task WaitAsync(IHelperProcess helper, CancellationToken ct);
    public abstract ValueTask DisposeAsync();

    public static HelperDoor Open(string name) => OperatingSystem.IsMacOS() ? new MacDoor(name) : new PipeDoor(name);

    private sealed class PipeDoor(string name) : HelperDoor
    {
        private readonly NamedPipeServerStream _pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        public override Stream Stream => _pipe;
        public override async Task WaitAsync(IHelperProcess helper, CancellationToken ct)
        {
            await _pipe.WaitForConnectionAsync(ct);
            if (OperatingSystem.IsWindows() && WindowsSessionLauncher.ClientProcessId(_pipe) != helper.ProcessId)
                throw new InvalidOperationException("Unerwarteter Prozess an der Pipe.");
        }
        public override ValueTask DisposeAsync() => _pipe.DisposeAsync();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private sealed class MacDoor(string name) : HelperDoor
    {
        private readonly uint? _user = MacConsole.User();
        private readonly System.Net.Sockets.Socket? _listener = MacConsole.User() is { } uid ? Mac.MacLauncher.Listen(name, uid) : null; // vor dem Start da
        private Stream? _stream;
        public override Stream Stream => _stream ?? throw new InvalidOperationException("Noch kein Helfer verbunden.");

        public override async Task WaitAsync(IHelperProcess helper, CancellationToken ct)
        {
            while (_listener is not null && _user is { } uid)
            {
                var client = await _listener.AcceptAsync(ct);
                if (Mac.MacLauncher.HelperAt(client, uid) is { } pid)
                {
                    if (helper is Mac.MacHelper mac) mac.ProcessId = pid;
                    _stream = new System.Net.Sockets.NetworkStream(client, ownsSocket: true);
                    return;
                }
                client.Dispose(); // ein fremdes Programm des Benutzers
            }
            throw new Mac.NobodyThereException();
        }

        public override async ValueTask DisposeAsync()
        {
            _listener?.Dispose();
            File.Delete(Bastion.Agent.Channels.UnixLinks.PathOf(name + ".sock"));
            if (_stream is not null) await _stream.DisposeAsync();
        }
    }
}

/// <summary>Helfer als normaler Kindprozess (Linux). Er sucht sich den sichtbaren Bildschirm selbst.</summary>
public sealed class ChildProcessLauncher : IHelperLauncher
{
    public const int RestartCode = 75;

    public IHelperProcess Launch(string pipeName, uint? sessionId = null, bool background = false)
    {
        var (file, prefix) = SelfCommand();
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in prefix) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(DesktopHelper.Command);
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        if (background) psi.ArgumentList.Add(DesktopHelper.BackgroundArgument);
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
        public bool WantsRestart { get { try { return process.HasExited && process.ExitCode == RestartCode; } catch (InvalidOperationException) { return false; } } }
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
