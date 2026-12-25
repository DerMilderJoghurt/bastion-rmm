using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Dienstseite des Hintergrundmodus. Jeder Techniker hat eine eigene Arbeitsfläche. Bricht nur seine Verbindung ab, laufen die Programme
/// darauf <see cref="BackgroundProtocol.KeepOpen"/> weiter, und beim nächsten Öffnen ist alles noch da.
/// </summary>
public sealed class BackgroundHost(AgentStateStore stateStore, ServerCertificateValidator certificateValidator, IHelperLauncher launcher, RemoteDesktopHost desktopHost,
    BackgroundTools tools, ILogger<BackgroundHost> logger)
{
    private const int MaxWorkspaces = 4, MaxMessage = 1024 * 1024 + 16;
    private readonly ConcurrentDictionary<string, Workspace> _workspaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Ist gerade eine Arbeitsfläche offen?</summary>
    public bool Any => !_workspaces.IsEmpty;

    private sealed class Workspace(string owner, HelperDoor door, IHelperProcess helper) : IAsyncDisposable
    {
        public string Owner => owner;
        public IHelperProcess Helper => helper;
        public FramedStream Pipe { get; } = new(door.Stream);
        public Viewer? Viewer;
        public CancellationTokenSource? Expiry;
        /// <summary>Endet, wenn der Helfer weg ist. Der Text sagt, warum.</summary>
        public Task<string?> Pump = Task.FromResult<string?>(null);
        public readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> Starts = new();
        public int NextStart;
        private int _disposed;
        public bool Closed => Volatile.Read(ref _disposed) == 1;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            Expiry?.Cancel();
            await door.DisposeAsync(); // der Helfer merkt das, beendet sich und mit ihm alle Programme
            if (!await helper.WaitForExitAsync(TimeSpan.FromSeconds(5))) helper.Kill();
            helper.Dispose();
            foreach (var start in Starts.Values) start.TrySetResult("Der Hintergrundmodus wurde beendet.");
        }
    }

    private sealed class Viewer(Guid session, ClientWebSocket socket)
    {
        private readonly SemaphoreSlim _send = new(1, 1);
        public Guid Session => session;
        public CancellationTokenSource Ended { get; } = new();

        public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
        {
            await _send.WaitAsync(ct);
            try { await socket.SendAsync(message, WebSocketMessageType.Binary, true, ct); }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or InvalidOperationException) { }
            finally { _send.Release(); }
        }

        public Task SendAsync(byte type, string text, CancellationToken ct) => SendAsync(HelperSession.TextMessage(type, text), ct);
    }

    public void Start(RemoteDesktopRequest request, CancellationToken stoppingToken)
        => _ = Task.Run(async () =>
        {
            try { await RunAsync(request, stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested) { logger.LogWarning("Hintergrundmodus {Session} fehlgeschlagen: {Message}", request.SessionId, ex.Message); }
        }, CancellationToken.None);

    private async Task RunAsync(RemoteDesktopRequest request, CancellationToken stoppingToken)
    {
        var state = stateStore.Load() ?? throw new InvalidOperationException("Agent ist nicht registriert.");
        logger.LogInformation("Hintergrundmodus {Session} angefordert von {User}", request.SessionId, request.RequestedBy);
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader(AgentProtocol.AgentIdHeader, state.AgentId.ToString());
        ws.Options.SetRequestHeader(AgentProtocol.AgentSecretHeader, state.AgentSecret);
        ws.Options.RemoteCertificateValidationCallback = certificateValidator.Callback;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await ws.ConnectAsync(desktopHost.RelayUri(state.ServerUrl, request.SessionId), limit.Token);
        }

        var viewer = new Viewer(request.SessionId, ws);
        Workspace? workspace = null;
        try
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, viewer.Ended.Token);
            try { workspace = await OpenAsync(request.RequestedBy, viewer, session.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Hintergrundmodus ließ sich nicht starten: {Message}", ex.Message);
                await viewer.SendAsync(BackgroundProtocol.Failed, ex.Message, session.Token);
                return;
            }
            await SendStateAsync(viewer, session.Token);
            var browser = ReadBrowserAsync(ws, workspace, session.Token);
            if (await Task.WhenAny(browser, workspace.Pump) == browser)
            {
                if (await browser) await CloseAsync(workspace, "vom Techniker beendet");
                return;
            }
            // Der Helfer ist von selbst weg. Seinen eigenen Grund hat er schon geschickt.
            if (await workspace.Pump is { } reason && !workspace.Closed) await viewer.SendAsync(BackgroundProtocol.Failed, reason, session.Token);
            await CloseAsync(workspace, "Arbeitsfläche beendet");
        }
        catch (OperationCanceledException) when (viewer.Ended.IsCancellationRequested)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await viewer.SendAsync(RemoteDesktopProtocol.Status, "Der Hintergrundmodus ist jetzt in einem anderen Fenster offen.", limit.Token);
        }
        finally
        {
            if (stoppingToken.IsCancellationRequested) { if (workspace is not null) await CloseAsync(workspace, "Agent wird beendet"); }
            else if (workspace is not null) Detach(workspace, viewer);
            await CloseSocketAsync(ws);
        }
    }

    private static async Task SendStateAsync(Viewer viewer, CancellationToken ct)
    {
        TemporaryFiles.Prepare();
        await viewer.SendAsync(BackgroundProtocol.Ready, JsonSerializer.Serialize(new BackgroundReady(TemporaryFiles.Folder, BackgroundTools.Loaded()), JsonSerializerOptions.Web), ct);
    }

    /// <summary>Vorhandene Arbeitsfläche dieses Technikers weiterbenutzen oder eine neue anlegen.</summary>
    private async Task<Workspace> OpenAsync(string owner, Viewer viewer, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_workspaces.TryGetValue(owner, out var existing) && !existing.Closed && !existing.Pump.IsCompleted)
            {
                existing.Expiry?.Cancel();
                Interlocked.Exchange(ref existing.Viewer, viewer)?.Ended.Cancel();
                await existing.Pipe.WriteAsync(new[] { BackgroundPipe.Attach }, ct);
                return existing;
            }
            if (_workspaces.Count >= MaxWorkspaces) throw new InvalidOperationException("Auf dem Gerät laufen schon vier Arbeitsflächen im Hintergrund.");

            var name = RemoteDesktopHost.PipePrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var door = HelperDoor.Open(name);
            IHelperProcess? helper = null;
            try
            {
                helper = launcher.Launch(name, null, background: true);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(20));
                try { await door.WaitAsync(helper, limit.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("Das Hilfsprogramm für den Hintergrundmodus hat sich nicht gemeldet."); }
            }
            catch
            {
                await door.DisposeAsync();
                helper?.Kill();
                helper?.Dispose();
                throw;
            }
            var workspace = new Workspace(owner, door, helper) { Viewer = viewer };
            workspace.Pump = PumpAsync(workspace);
            _workspaces[owner] = workspace;
            return workspace;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Nachrichten des Helfers an den gerade verbundenen Betrachter weiterreichen. Ohne Betrachter fallen sie weg.</summary>
    private static async Task<string?> PumpAsync(Workspace workspace)
    {
        var told = false;
        try
        {
            while (await workspace.Pipe.ReadAsync(CancellationToken.None) is { } message)
            {
                if (message.Length == 0) continue;
                if (message[0] == BackgroundPipe.Started)
                {
                    var done = JsonSerializer.Deserialize<BackgroundStarted>(message.AsSpan(1))!;
                    if (workspace.Starts.TryRemove(done.Id, out var waiting)) waiting.TrySetResult(done.Error);
                    continue;
                }
                told |= message[0] == BackgroundProtocol.Failed;
                if (Volatile.Read(ref workspace.Viewer) is { } viewer)
                    try { await viewer.SendAsync(message, viewer.Ended.Token); } catch (OperationCanceledException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        return told ? null : "Die Arbeitsfläche ist weg. Vermutlich hat sich der Benutzer abgemeldet oder das Gerät startet neu.";
    }

    /// <summary>True, wenn der Techniker beenden will. False, wenn nur die Verbindung weg ist.</summary>
    private static async Task<bool> ReadBrowserAsync(ClientWebSocket ws, Workspace workspace, CancellationToken ct)
    {
        var buffer = new byte[MaxMessage];
        try
        {
            while (true)
            {
                var count = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    if (count == buffer.Length) return false;
                    result = await ws.ReceiveAsync(buffer.AsMemory(count), ct);
                    if (result.MessageType == WebSocketMessageType.Close) return false;
                    count += result.Count;
                } while (!result.EndOfMessage);
                if (count == 0) continue;
                if (buffer[0] == BackgroundProtocol.End) return true;
                if (BackgroundPipe.FromBrowser(buffer[0])) await workspace.Pipe.WriteAsync(buffer.AsMemory(0, count), ct);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException) { return false; }
    }

    private void Detach(Workspace workspace, Viewer viewer)
    {
        if (Interlocked.CompareExchange(ref workspace.Viewer, null, viewer) != viewer || workspace.Closed) return;
        var expiry = workspace.Expiry = new CancellationTokenSource();
        logger.LogInformation("Hintergrundmodus: Verbindung getrennt, die Programme bleiben {Minutes} Minuten offen", BackgroundProtocol.KeepOpen.TotalMinutes);
        _ = Task.Delay(BackgroundProtocol.KeepOpen, expiry.Token).ContinueWith(async t =>
        {
            if (t.IsCompletedSuccessfully && workspace.Viewer is null) await CloseAsync(workspace, "niemand hat sich wieder verbunden");
        }, TaskScheduler.Default);
    }

    private async Task CloseAsync(Workspace workspace, string why)
    {
        if (workspace.Closed) return;
        _workspaces.TryRemove(new KeyValuePair<string, Workspace>(workspace.Owner, workspace));
        await workspace.DisposeAsync();
        logger.LogInformation("Hintergrundmodus geschlossen: {Why}", why);
    }

    private static async Task CloseSocketAsync(ClientWebSocket ws)
    {
        if (ws.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) return;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Sitzung beendet", limit.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    // ---- Programme starten ----
    /// <summary>Auftrag vom Server. Lädt das Werkzeug bei Bedarf und startet es auf der Arbeitsfläche dieser Sitzung.</summary>
    public async Task<AgentActionResult> LaunchAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!Guid.TryParse(args.GetValueOrDefault("session"), out var session) || args.GetValueOrDefault("launch") is not { } json
            || JsonSerializer.Deserialize<BackgroundLaunch>(json, JsonSerializerOptions.Web) is not { } launch) return new(false, "Der Auftrag ist unvollständig.");
        var workspace = _workspaces.Values.FirstOrDefault(w => w.Viewer?.Session == session && !w.Closed);
        if (workspace is null) return new(false, "Der Hintergrundmodus ist nicht mehr offen.");
        var work = StartAsync(workspace, launch);
        // Ein großes Werkzeug über eine langsame Leitung dauert länger, als der Server wartet. Dann geht es hier weiter, und der Browser erfährt das Ende über die Sitzung.
        if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(35))) != work) return new(true, $"{launch.Name} wird noch geladen.");
        return await work is { } error ? new(false, error) : new(true, $"{launch.Name} gestartet.");
    }

    private int _refreshing;

    /// <summary>„Tools aktualisieren“ (ab 0.78.0): nacheinander und im Hintergrund, auch wenn der Techniker die Seite inzwischen schließt.</summary>
    public AgentActionResult Refresh(IReadOnlyDictionary<string, string> args, Action<string, bool, string?> report)
    {
        if (!Guid.TryParse(args.GetValueOrDefault("session"), out var session) || args.GetValueOrDefault("tools") is not { } json
            || JsonSerializer.Deserialize<List<BackgroundLaunch>>(json, JsonSerializerOptions.Web) is not { Count: > 0 } list) return new(false, "Der Auftrag ist unvollständig.");
        if (Interlocked.Exchange(ref _refreshing, 1) == 1) return new(false, "Auf dem Gerät werden gerade schon Tools aktualisiert.");
        var job = Guid.NewGuid().ToString("N")[..12];
        _ = Task.Run(async () =>
        {
            List<BackgroundRefreshed> results = [];
            void Tell(int done, string? name, bool finished)
            {
                if (_workspaces.Values.FirstOrDefault(w => w.Viewer?.Session == session)?.Viewer is { } viewer)
                    _ = viewer.SendAsync(BackgroundProtocol.Refresh, JsonSerializer.Serialize(new BackgroundRefresh(done, list.Count, name, finished, finished ? results : []), JsonSerializerOptions.Web), CancellationToken.None);
            }
            try
            {
                for (var i = 0; i < list.Count; i++)
                {
                    Tell(i, list[i].Name, false);
                    if (await tools.RefreshAsync(list[i], CancellationToken.None) is { } result) results.Add(result);
                }
                foreach (var r in results.Where(r => r.State == "failed")) logger.LogWarning("Tools aktualisieren: {Tool}: {Message}", r.Name, r.Message);
                report(job, results.All(r => r.State != "failed"), Summary(results));
            }
            catch (Exception ex) { logger.LogWarning(ex, "Tools aktualisieren fehlgeschlagen"); report(job, false, ex.Message); }
            finally { Volatile.Write(ref _refreshing, 0); Tell(list.Count, null, true); }
        });
        return new(true, "Tools werden aktualisiert.", AgentActions.JobPrefix + job);
    }

    /// <summary>„3 aktualisiert, 5 schon aktuell, 1 läuft gerade, 1 fehlgeschlagen (ProcMon: …)“</summary>
    internal static string Summary(IReadOnlyList<BackgroundRefreshed> results)
    {
        int Count(string state) => results.Count(r => r.State == state);
        var parts = new List<string>();
        if (Count("updated") is > 0 and var updated) parts.Add($"{updated} aktualisiert");
        if (Count("current") is > 0 and var current) parts.Add($"{current} schon aktuell");
        if (Count("running") is > 0 and var running) parts.Add($"{running} läuft gerade (übersprungen)");
        if (Count("failed") is > 0 and var failed) parts.Add($"{failed} fehlgeschlagen ({string.Join("; ", results.Where(r => r.State == "failed").Take(3).Select(r => $"{r.Name}: {r.Message}"))})");
        return parts.Count == 0 ? "Keines der Tools ist geladen." : string.Join(", ", parts);
    }

    private async Task<string?> StartAsync(Workspace workspace, BackgroundLaunch launch)
    {
        void Tell(string state, string? message = null)
        {
            if (workspace.Viewer is { } viewer) _ = viewer.SendAsync(BackgroundProtocol.Progress, JsonSerializer.Serialize(new BackgroundProgress(launch.Name, state, message, launch.Id), JsonSerializerOptions.Web), CancellationToken.None);
        }
        string? error;
        try
        {
            var start = await ResolveAsync(launch, () => Tell("loading"));
            var id = Interlocked.Increment(ref workspace.NextStart);
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.Starts[id] = done;
            var body = JsonSerializer.SerializeToUtf8Bytes(start with { Id = id });
            var message = new byte[1 + body.Length];
            message[0] = BackgroundPipe.Start;
            body.CopyTo(message, 1);
            await workspace.Pipe.WriteAsync(message, CancellationToken.None);
            error = await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (error is not null) error = $"{launch.Name} startet nicht: {error}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ObjectDisposedException) { error = ex.Message; }
        catch (TimeoutException) { error = $"{launch.Name} startet nicht: Die Arbeitsfläche antwortet nicht."; }
        if (error is null) logger.LogInformation("Hintergrundmodus: {Program} gestartet", launch.Name);
        else logger.LogWarning("Hintergrundmodus: {Message}", error);
        Tell(error is null ? "started" : "failed", error);
        return error;
    }

    private async Task<BackgroundStart> ResolveAsync(BackgroundLaunch launch, Action loading)
    {
        var system = OperatingSystem.IsWindows() ? Environment.SystemDirectory : @"C:\Windows\System32";
        switch (launch.Kind)
        {
            case "builtin":
                return new(0, CommandLines.BuiltIn(launch.Target, system, Channels.ShellChannel.FindPwsh())
                    ?? throw new InvalidOperationException(launch.Target == "pwsh" ? "PowerShell 7 ist noch nicht auf dem Gerät. Der Agent lädt sie im Hintergrund." : "Dieses Werkzeug kennt der Agent nicht."), system);
            case "command":
                return new(0, CommandLines.Command(launch.Target, system), system);
            case "file":
            {
                if (OperatingSystem.IsWindows() && !File.Exists(launch.Target)) throw new InvalidOperationException("Diese Datei gibt es auf dem Gerät nicht.");
                var line = CommandLines.File(launch.Target, launch.Arguments, system) ?? throw new InvalidOperationException("Diese Art von Datei lässt sich hier nicht ausführen.");
                return new(0, line, Path.GetDirectoryName(launch.Target), launch.DeleteAfter && TemporaryFiles.Contains(launch.Target) ? launch.Target : null);
            }
            case "tool":
            {
                var program = await tools.PrepareAsync(launch, loading, CancellationToken.None);
                var folder = Path.GetDirectoryName(program);
                if (OperatingSystem.IsWindows() && launch.MicrosoftSigned) BackgroundTools.AcceptEula(launch.Name);
                if (!launch.Console) return new(0, CommandLines.Quote(program) + (launch.Arguments is { Length: > 0 } a ? " " + a : ""), folder);
                // Kommandozeilenprogramme: Eingabeaufforderung im Ordner des Werkzeugs, seine Hilfe steht gleich da.
                return new(0, CommandLines.Terminal($"{CommandLines.Quote(system + "\\cmd.exe")} /k \"{launch.Target} {launch.Arguments}\"", system), folder);
            }
            default: throw new InvalidOperationException("Diesen Auftrag kennt der Agent nicht.");
        }
    }
}
