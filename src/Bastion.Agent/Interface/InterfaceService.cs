using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Agent.Remote.Windows;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Interface;

/// <summary>
/// Startet das Agent-Fenster (Symbol neben der Uhr) in jeder Sitzung, in der jemand arbeitet, und spricht mit ihm über eine
/// Named Pipe (ab 0.53.0), auf dem Mac in der Menüleiste und unter Linux in der Leiste des Desktops, dort über einen Socket. Das Fenster ist Teil von Bastion Connect, damit es für VPN und Agent nur ein Symbol gibt.
/// </summary>
public sealed class InterfaceService(InterfaceRequests requests, ILogger<InterfaceService> logger) : BackgroundService
{
    public const string PipeName = "bastion-agent-ui";
    private const int MaxClients = 512, MaxRequest = 16 * 1024; // eine Nachricht im Chat hat bis zu 2000 Zeichen
    private static readonly Version PanelVersion = new(1, 3, 1);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<uint, int> _connected = new();
    private readonly Dictionary<uint, (int Tries, DateTime Next)> _starts = [];
    private int _clients;

    private static bool Supported
        => OperatingSystem.IsWindows() || UnixLinks.HasDesktop();

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => !Supported ? Task.CompletedTask
            : OperatingSystem.IsWindows() ? Task.WhenAll(ListenAsync(stoppingToken), KeepPanelsAsync(stoppingToken))
            : Task.WhenAll(ListenUnixAsync(stoppingToken), OperatingSystem.IsMacOS() ? KeepMacPanelAsync(stoppingToken) : OperatingSystem.IsLinux() ? KeepLinuxPanelAsync(stoppingToken) : Task.CompletedTask);

    // ---- Symbol in jeder Sitzung ----
    [SupportedOSPlatform("windows")]
    private async Task KeepPanelsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { if (requests.Enabled && OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), PanelVersion)) await StartMissingAsync(); }
            catch (Exception ex) { logger.LogDebug(ex, "Agent-Fenster nicht geprüft"); }
            try { PanelShortcuts.KeepWindows(requests.Enabled && requests.Config!.Desktop, requests.Enabled && requests.Config!.StartMenu, requests.Config?.Title); }
            catch (Exception ex) { Once(ex.Message); }
            await Task.Delay(CheckInterval, ct).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    private string? _shortcutProblem;
    /// <summary>Geprüft wird alle paar Sekunden, ins Log kommt derselbe Fehler nur einmal.</summary>
    private void Once(string problem)
    {
        if (_shortcutProblem == problem) return;
        _shortcutProblem = problem;
        logger.LogWarning("Verknüpfung zum Agent-Fenster: {Message}", problem);
    }

    [SupportedOSPlatform("windows")]
    private async Task StartMissingAsync()
    {
        if (AgentToolPaths.Find("connect", OwnComputer.ProgramFile) is not { } tool) return;
        var sessions = WindowsSessions.List().Where(s => s.User.Length > 0 && s.State == "Aktiv").Select(s => s.Id).ToList();
        foreach (var gone in _starts.Keys.Except(sessions).ToList()) _starts.Remove(gone);
        foreach (var id in sessions)
        {
            if (_connected.GetValueOrDefault(id) > 0) { _starts.Remove(id); continue; }
            var (tries, next) = _starts.GetValueOrDefault(id);
            if (DateTime.UtcNow < next) continue;
            _starts[id] = (tries + 1, DateTime.UtcNow + Pause(tries));
            try { await new WindowsUserSession(id).RunAsync(tool, ["panel"], null); }
            catch (Exception ex) { logger.LogInformation("Agent-Fenster in Sitzung {Session} nicht gestartet: {Message}", id, ex.Message); }
        }
    }

    /// <summary>Meldet sich das Fenster nicht, folgt der nächste Versuch immer später, höchstens nach zehn Minuten.</summary>
    internal static TimeSpan Pause(int tries) => TimeSpan.FromSeconds(Math.Min(600, 20 * Math.Pow(2, Math.Min(tries, 6))));

    // ---- Symbol in der Menüleiste vom Mac (ab 0.60.0) ----
    private static readonly Version MacPanelVersion = new(1, 5, 0);

    /// <summary>Läuft das Programm schon, etwa wegen eines VPNs, ändert „open“ nichts: Es fragt dann selbst beim Agent nach.</summary>
    [SupportedOSPlatform("macos")]
    private async Task KeepMacPanelAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (requests.Enabled && MacConsole.User() is { } uid && UnixLinks.MacAppVersion() is { } version && version >= MacPanelVersion) await StartMacPanelAsync(uid);
            }
            catch (Exception ex) { logger.LogDebug(ex, "Agent-Fenster nicht geprüft"); }
            await Task.Delay(CheckInterval, ct).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    /// <summary>Soll jetzt ein Versuch laufen? Zählt ihn gleich mit.</summary>
    private bool Due(uint uid)
    {
        foreach (var gone in _starts.Keys.Where(k => k != uid).ToList()) _starts.Remove(gone);
        if (_connected.GetValueOrDefault(uid) > 0) { _starts.Remove(uid); return false; }
        var (tries, next) = _starts.GetValueOrDefault(uid);
        if (DateTime.UtcNow < next) return false;
        _starts[uid] = (tries + 1, DateTime.UtcNow + Pause(tries));
        return true;
    }

    [SupportedOSPlatform("macos")]
    private async Task StartMacPanelAsync(uint uid)
    {
        if (Due(uid) && await MacConsole.OpenAsync(uid, UnixLinks.MacApp) is { } problem) logger.LogInformation("Agent-Fenster nicht gestartet: {Message}", problem);
    }

    // ---- Symbol in der Leiste unter Linux (ab 0.61.0) ----
    private static readonly Version LinuxPanelVersion = new(1, 6, 0);

    /// <summary>Nicht jeder Desktop zeigt Symbole (GNOME nur mit einer Erweiterung), darum steht das Fenster auch im Startmenü.</summary>
    [SupportedOSPlatform("linux")]
    private async Task KeepLinuxPanelAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var tool = requests.Enabled && OwnComputer.IsAtLeast(AgentToolPaths.CurrentVersion("connect"), LinuxPanelVersion) ? AgentToolPaths.Find("connect", OwnComputer.ProgramFile) : null;
                await UnixLinks.OfferPanelAsync(tool, requests.Config?.Title);
                try { await PanelShortcuts.KeepLinuxAsync(tool, requests.Config?.Desktop == true, requests.Config?.Title); }
                catch (Exception ex) { Once(ex.Message); }
                if (tool is not null && ScreenUser.At() is { } who && Due(who.Key) && UserPrograms.In(who) is { } session)
                {
                    var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(session.File, [.. session.Args, tool, "tray"]) { UseShellExecute = false })!;
                    _ = p.WaitForExitAsync(CancellationToken.None).ContinueWith(_ => p.Dispose(), CancellationToken.None);
                }
            }
            catch (Exception ex) { logger.LogDebug(ex, "Agent-Fenster nicht geprüft"); }
            await Task.Delay(CheckInterval, ct).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    // ---- Socket unter macOS und Linux ----
    [UnsupportedOSPlatform("windows")]
    private async Task ListenUnixAsync(CancellationToken ct)
    {
        if (Environment.UserName != "root") return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var listener = UnixLinks.Listen("ui.sock");
                while (true)
                {
                    var client = await listener.AcceptAsync(ct);
                    if (Interlocked.Increment(ref _clients) > MaxClients) { Interlocked.Decrement(ref _clients); client.Dispose(); continue; }
                    _ = ServeUnixAsync(client, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
            {
                logger.LogWarning("Agent-Fenster nicht erreichbar: {Message}", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(30), ct).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
    }

    private async Task ServeUnixAsync(System.Net.Sockets.Socket client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                if (HelperSession.UserOf(client) is not { } uid || await HelperSession.AccountOfAsync(client) is not { } account) return;
                await using var stream = new System.Net.Sockets.NetworkStream(client);
                await AnswerAsync(stream, new InterfaceCaller(uid, account), ct);
            }
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { logger.LogWarning("Agent-Fenster: {Message}", ex.Message); }
        finally { Interlocked.Decrement(ref _clients); }
    }

    // ---- Pipe ----
    [SupportedOSPlatform("windows")]
    private async Task ListenAsync(CancellationToken ct)
    {
        var first = true;
        NamedPipeServerStream? pipe = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                pipe ??= Create(first);
                first = false;
                await pipe.WaitForConnectionAsync(ct);
                var client = pipe;
                // Die nächste Instanz steht bereit, bevor diese endet: So kann nie ein fremdes Programm den Namen übernehmen.
                pipe = Create(false);
                if (Interlocked.Increment(ref _clients) > MaxClients) { Interlocked.Decrement(ref _clients); await client.DisposeAsync(); continue; }
                _ = ServeAsync(client, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Verbindung des Agent-Fensters nicht angenommen");
                if (pipe is not null) { await pipe.DisposeAsync(); pipe = null; }
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { }, CancellationToken.None);
            }
        }
        if (pipe is not null) await pipe.DisposeAsync();
    }

    [SupportedOSPlatform("windows")]
    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            await using var _ = pipe;
            if (SessionOf(pipe) is { } session) await AnswerAsync(pipe, new InterfaceCaller(session, new WindowsUserSession(session).Account ?? ""), ct);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        catch (Exception ex) { logger.LogWarning("Agent-Fenster: {Message}", ex.Message); }
        finally { Interlocked.Decrement(ref _clients); }
    }

    private async Task AnswerAsync(Stream stream, InterfaceCaller caller, CancellationToken ct)
    {
        var id = caller.Session!.Value;
        bool panel = false, window = false; // Frage und Meldung zur Fernwartung kommen aus einem eigenen Prozess
        try
        {
            var reader = new LineReader(stream, MaxRequest);
            while (await reader.ReadAsync(ct) is { } line)
            {
                InterfaceRequest? r;
                try { r = JsonSerializer.Deserialize<InterfaceRequest>(line, JsonSerializerOptions.Web); }
                catch (JsonException) { return; }
                if (r?.Op == "remote") window = true;
                if (!panel && r is { Op: "state", Id: not "chat" })
                {
                    panel = true;
                    _connected.AddOrUpdate(id, 1, (_, n) => n + 1);
                }
                if (r?.Op == "chatget") { if (!await SendFileAsync(stream, r, caller, ct)) return; continue; }
                object answer = r?.Op switch
                {
                    null => new InterfaceResult(false, "denied"),
                    "chatsend" => await requests.SendChatAsync(r, caller, ct),
                    "chatwait" => await requests.WaitChatAsync(r, caller, ct),
                    "kiosk" => await requests.KioskAsync(caller, ct),
                    "kioskstart" => await requests.StartKioskAsync(r, caller, ct),
                    "home" => await requests.HomeAsync(caller, ct),
                    "report" => await requests.ReportProblemAsync(caller, ct),
                    "restartplan" => await requests.PlanRestartAsync(r, caller, ct),
                    "quiet" => await requests.QuietAsync(r, caller, ct),
                    "actions" => await requests.ActionsAsync(ct),
                    "actionstart" => await requests.StartActionAsync(r, caller, ct),
                    "chatfile" => await ReceiveFileAsync(stream, reader, r, caller, ct),
                    _ => requests.Handle(r, caller),
                };
                await WriteAsync(stream, answer, ct);
            }
        }
        finally
        {
            if (window) requests.WindowClosed(caller);
            if (panel) _connected.AddOrUpdate(id, 0, (_, n) => Math.Max(0, n - 1));
        }
    }

    private static async Task WriteAsync(Stream stream, object answer, CancellationToken ct)
        => await stream.WriteAsync((byte[])[.. JsonSerializer.SerializeToUtf8Bytes(answer, answer.GetType(), JsonSerializerOptions.Web), (byte)'\n'], ct);

    /// <summary>Erst das Ja, dann schickt das Fenster die Datei. Sie geht ohne Umweg über die Festplatte an den Server.</summary>
    private async Task<InterfaceResult> ReceiveFileAsync(Stream stream, LineReader reader, InterfaceRequest r, InterfaceCaller caller, CancellationToken ct)
    {
        if (requests.FileProblem(r, caller) is { } problem) return new(false, problem);
        await WriteAsync(stream, new InterfaceResult(true), ct);
        await using var content = reader.Raw(r.Size);
        var result = await requests.UploadChatAsync(r, caller, content, ct);
        // Hat der Server vorher abgebrochen, ist der Rest noch unterwegs. Ohne ihn wegzulesen käme die Antwort nie an.
        await content.CopyToAsync(Stream.Null, ct);
        return result;
    }

    /// <returns>false: Die Datei kam nicht vollständig, die Verbindung ist nicht mehr zu gebrauchen.</returns>
    private async Task<bool> SendFileAsync(Stream stream, InterfaceRequest r, InterfaceCaller caller, CancellationToken ct)
    {
        var (answer, client) = await requests.DownloadChatAsync(r, caller, ct);
        using (client)
        using (answer)
        {
            if (answer?.Content.Headers.ContentLength is not { } size) { await WriteAsync(stream, new InterfaceFile(false, Error: "offline"), ct); return true; }
            await WriteAsync(stream, new InterfaceFile(true, size), ct);
            try { await using var content = await answer.Content.ReadAsStreamAsync(ct); await content.CopyToAsync(stream, ct); return true; }
            catch (Exception ex) when (ex is HttpRequestException or IOException) { return false; }
        }
    }

    [SupportedOSPlatform("windows")]
    private static NamedPipeServerStream Create(bool first)
    {
        var flags = PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0);
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        // Über das Netz kommt hier niemand herein, das Verbot geht jeder Erlaubnis vor.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, flags, MaxRequest, 64 * 1024, security);
    }

    [SupportedOSPlatform("windows")]
    private static uint? SessionOf(NamedPipeServerStream pipe)
        => GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var id) && id != 0 ? id : null;

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetNamedPipeClientSessionId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint session);
}

/// <summary>Liest Zeilen begrenzter Länge. Eine zu lange Zeile beendet die Verbindung.</summary>
internal sealed class LineReader(Stream stream, int max)
{
    private readonly byte[] _buffer = new byte[max];
    private int _length;
    private Stream Source => stream;

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            var end = Array.IndexOf(_buffer, (byte)'\n', 0, _length);
            if (end >= 0)
            {
                var line = System.Text.Encoding.UTF8.GetString(_buffer, 0, end);
                _length -= end + 1;
                Buffer.BlockCopy(_buffer, end + 1, _buffer, 0, _length);
                return line;
            }
            if (_length == max) return null;
            var read = await stream.ReadAsync(_buffer.AsMemory(_length), ct);
            if (read == 0) return null;
            _length += read;
        }
    }

    /// <summary>Die nächsten Bytes sind keine Zeilen, sondern der Inhalt einer Datei.</summary>
    public Stream Raw(long size) => new RawStream(this, size);

    private sealed class RawStream(LineReader reader, long left) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken ct = default)
        {
            var count = (int)Math.Min(left, target.Length);
            if (count == 0) return 0;
            if (reader._length > 0)
            {
                count = Math.Min(count, reader._length);
                reader._buffer.AsMemory(0, count).CopyTo(target);
                reader._length -= count;
                Buffer.BlockCopy(reader._buffer, count, reader._buffer, 0, reader._length);
            }
            else if ((count = await reader.Source.ReadAsync(target[..count], ct)) == 0) throw new EndOfStreamException();
            left -= count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
