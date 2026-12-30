using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Remote.Video;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote;

/// <summary>
/// Sitzungs-Helfer: eigener Prozess in der Benutzersitzung (Windows: als SYSTEM in der Konsolensitzung,
/// damit auch Anmelde- und UAC-Bildschirm sichtbar sind). Nimmt den Bildschirm auf, spielt Eingaben ab und
/// spricht nur mit dem Agent-Dienst über eine lokale Pipe. Netzwerk macht ausschließlich der Dienst.
/// </summary>
public static class DesktopHelper
{
    public const string Command = "remote-helper";

    /// <summary>Nachricht an den Dienst statt an den Browser: Der Bildschirm wechselt, bitte neu starten (Mac, dort kommt der Rückgabewert nicht an).</summary>
    internal const byte RestartMessage = 0xFF;

    public static int Run(string[] args)
    {
        if (OperatingSystem.IsMacOS() && args.Contains(Mac.MacPermissions.CheckArgument)) return Mac.MacPermissions.Missing(false) is null ? 0 : 1;
        var pipeName = ArgValue(args, "--pipe");
        if (string.IsNullOrEmpty(pipeName) || !pipeName.StartsWith(RemoteDesktopHost.PipePrefix, StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Aufruf: bastion-agent remote-helper --pipe <name>");
            return 2;
        }

        if (OperatingSystem.IsWindows())
            WindowsDesktop.MakeDpiAware();

        using var pipe = Connect(pipeName);
        var framed = new FramedStream(pipe);

        if (args.Contains(BackgroundArgument)) return RunBackground(framed);

        void Tell(string text) => framed.WriteAsync(FrameEncoder.StatusMessage(text), CancellationToken.None).GetAwaiter().GetResult();
        void Notice(string text) => framed.WriteAsync(HelperSession.TextMessage(RemoteDesktopProtocol.Notice, text), CancellationToken.None).GetAwaiter().GetResult();
        var (capture, input, unavailable) = CreateBackend(Tell, Notice);
        using (capture)
        {
            var code = 0;
            if (capture is null || input is null) code = WaitForScreen(framed, unavailable!, Tell);
            else
            {
                var (display, tweaks, clipboard) = CreateExtras(capture, input);
                try { new HelperSession(framed, capture, input, display, tweaks, clipboard, blocker: Blocker(capture)).Run(); }
                catch (Mac.ScreenGoneException) { code = ChildProcessLauncher.RestartCode; }
            }
            if (code != 0 && OperatingSystem.IsMacOS()) framed.WriteAsync(new[] { RestartMessage }, CancellationToken.None).GetAwaiter().GetResult();
            return code;
        }
    }

    /// <summary>Hintergrundmodus: verborgene Arbeitsfläche statt des Bildschirms (ab 0.74.0).</summary>
    public const string BackgroundArgument = "--background";

    private static int RunBackground(FramedStream framed)
    {
        try
        {
            using Background.IBackgroundDesktop desktop = OperatingSystem.IsWindows() ? new Background.HiddenDesktop()
                : TestPatternCapture.Enabled ? new Background.TestDesktop() : throw new PlatformNotSupportedException("Den Hintergrundmodus gibt es nur unter Windows.");
            new HelperSession(framed, desktop, desktop, background: desktop).Run();
            return 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            framed.WriteAsync(HelperSession.TextMessage(BackgroundProtocol.Failed, ex.Message), CancellationToken.None).GetAwaiter().GetResult();
            return 1;
        }
    }

    private static Stream Connect(string pipeName)
    {
        if (OperatingSystem.IsMacOS()) return Mac.MacLauncher.Connect(pipeName);
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        pipe.Connect(15_000);
        return pipe;
    }

    /// <summary>
    /// Zeigt, warum es kein Bild gibt, und bleibt offen, bis der Browser trennt. Kommt der Bildschirm inzwischen (jemand
    /// meldet sich an, eine Freigabe wurde erteilt), startet der Dienst den Helfer neu.
    /// </summary>
    private static int WaitForScreen(FramedStream framed, string reason, Action<string> tell)
    {
        tell(reason);
        var closed = Task.Run(async () => { while (await framed.ReadAsync(CancellationToken.None) is not null) { } });
        while (!closed.Wait(TimeSpan.FromSeconds(3)))
        {
            if (OperatingSystem.IsMacOS() && !TestPatternCapture.Enabled)
            {
                if (!Mac.MacNative.OnConsole() || Mac.MacPermissions.GrantedMeanwhile()) return ChildProcessLauncher.RestartCode;
                continue;
            }
            var (capture, input, now) = CreateBackend(tell, tell);
            (input as IDisposable)?.Dispose();
            capture?.Dispose();
            if (capture is not null && input is not null) return ChildProcessLauncher.RestartCode;
            if (now is null || now == reason) continue;
            tell(reason = now);
        }
        return 0;
    }

    private static (IScreenCapture? Capture, IInputInjector? Input, string? Reason) CreateBackend(Action<string> tell, Action<string> notice)
    {
        if (OperatingSystem.IsWindows())
            return (new WindowsScreenCapture(), new WindowsInputInjector(), null);
        if (OperatingSystem.IsLinux() && !TestPatternCapture.Enabled)
            return CreateLinuxBackend(tell);
        if (TestPatternCapture.Enabled)
        {
            var pattern = new TestPatternCapture();
            return (pattern, new TestPatternInput(pattern), null);
        }
        if (OperatingSystem.IsMacOS()) return CreateMacBackend(tell, notice);
        return (null, null, "Bildschirm-Fernwartung gibt es auf diesem System nicht.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static (IScreenCapture?, IInputInjector?, string?) CreateMacBackend(Action<string> tell, Action<string> notice)
    {
        try
        {
            if (Mac.MacPermissions.Missing(true) is { } missing) return (null, null, missing);
            var screen = new Mac.MacScreen();
            var input = new Mac.MacInput(screen, notice);
            input.Check();
            return (screen, input, null);
        }
        catch (InvalidOperationException ex) { return (null, null, ex.Message); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static (IScreenCapture?, IInputInjector?, string?) CreateLinuxBackend(Action<string> tell)
    {
        try
        {
            if (Linux.WaylandUser.Active() is { } user)
            {
                var wayland = Linux.WaylandScreen.Open(user, tell);
                return (wayland, wayland, null);
            }
            if (Linux.UserRights.Current != 0) Linux.X11.Leave(); // vorher lief Wayland, für X11 braucht es wieder root
            if (Linux.LinuxDesktop.ActiveX() is not { } server) return (null, null, "Auf dem Gerät läuft gerade keine grafische Oberfläche.");
            var screen = new Linux.X11Screen(server);
            return (screen, new Linux.X11Input(screen), null);
        }
        catch (DllNotFoundException ex) { return (null, null, $"Dem Gerät fehlt eine Bibliothek: {ex.Message.Split('\n')[0]}"); }
        catch (InvalidOperationException ex) { return (null, null, ex.Message); }
    }

    private static (IDisplayControl?, IDesktopTweaks?, IClipboardAccess?) CreateExtras(IScreenCapture capture, IInputInjector input)
    {
        if (OperatingSystem.IsWindows())
            return (new WindowsDisplayControl(), new WindowsDesktopTweaks(), new WindowsClipboard());
        if (OperatingSystem.IsLinux() && capture is Linux.X11Screen screen)
            return (screen, null, new Linux.X11Clipboard(screen.Server.Display));
        if (OperatingSystem.IsLinux() && capture is Linux.WaylandScreen wayland)
            return (wayland, null, wayland.Clipboard);
        if (OperatingSystem.IsMacOS() && capture is Mac.MacScreen mac)
            return (mac, null, new Mac.MacClipboard());
        if (capture is TestPatternCapture pattern)
            return (pattern, pattern, pattern);
        return (null, null, null);
    }

    /// <summary>Linux sperrt der Dienst selbst (Bastion.Agent.Go/unix/screen). Auf dem Mac geht es nicht verlässlich: Kennwortfelder umgehen jede Sperre.</summary>
    private static IInputBlocker? Blocker(IScreenCapture capture)
        => OperatingSystem.IsWindows() ? new WindowsInputBlocker() : capture is TestPatternCapture ? new TestPatternBlocker() : null;

    internal static string? ArgValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Schleife des Helfers: Eingaben abspielen, Bildschirm aufnehmen, geänderte Bereiche senden.</summary>
internal sealed class HelperSession(
    FramedStream pipe,
    IScreenCapture capture,
    IInputInjector input,
    IDisplayControl? display = null,
    IDesktopTweaks? tweaks = null,
    IClipboardAccess? clipboard = null,
    Background.IBackgroundDesktop? background = null,
    IInputBlocker? blocker = null)
{
    /// <summary>So viele Bilder dürfen unbestätigt unterwegs sein. Verhindert Stau bei langsamer Leitung.</summary>
    private const int MaxInFlight = 2;

    private readonly InputLockKeeper? _lock = blocker is null ? null : new(blocker);
    private TimeSpan _refusedAt = TimeSpan.FromSeconds(-10);

    private readonly ConcurrentQueue<byte[]> _inputQueue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly FrameEncoder _encoder = new();
    private readonly ViewTransform _view = new();
    private int _inFlight;
    private volatile int _maxFps = 20;
    private volatile int _maxHeight;
    private volatile bool _refresh = true;
    private volatile int _requestedCodec = RemoteVideoCodec.Jpeg;
    private volatile int _bitrateKbps;
    private int _settingsVersion;
    private bool _screenGone;

    // Video (nur vom Aufnahme-Thread benutzt).
    private IVideoEncoder? _video;
    private int _videoSettings = -1;
    private volatile bool _drawCursor = true;
    private byte _activeCodec = RemoteVideoCodec.Jpeg;
    private readonly HashSet<byte> _failedCodecs = [];
    private bool _needKey = true;
    private int _tail;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _sendAllowedAt;

    // Nur vom Aufnahme-Thread benutzt.
    private int _monitor = -1;
    private IReadOnlyList<RemoteMonitor> _monitors = [];
    private bool _clipboardSync;
    private long _clipboardSeq;
    private bool _displayInfoDirty = true;
    private volatile bool _attached;
    private string? _windows;
    private BackgroundSpeed? _speed;
    private static readonly TimeSpan QuickInterval = TimeSpan.FromMilliseconds(1000.0 / 30);

    public void Run()
    {
        var reader = Task.Run(ReadLoopAsync);
        // Aufnahme und Eingaben auf einem eigenen Thread: unter Windows hängt der Desktop am Thread.
        var thread = new Thread(Loop) { IsBackground = true, Name = "Fernwartung" };
        thread.Start();
        thread.Join();
        if (_screenGone) throw new Mac.ScreenGoneException();
        reader.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (await pipe.ReadAsync(_stop.Token) is { } msg)
            {
                if (msg.Length == 0) continue;
                switch (msg[0])
                {
                    case RemoteDesktopProtocol.FrameAck:
                        if (Interlocked.Decrement(ref _inFlight) < 0) Interlocked.Exchange(ref _inFlight, 0);
                        break;
                    case RemoteDesktopProtocol.Settings when msg.Length >= 3:
                        _encoder.Quality = Math.Clamp((int)msg[1], 10, 95);
                        _maxFps = Math.Clamp((int)msg[2], 1, 90);
                        if (msg.Length >= 5)
                        {
                            var maxHeight = BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(3));
                            _maxHeight = maxHeight is > 0 and < 240 ? 240 : maxHeight;
                        }
                        if (msg.Length >= 6)
                            _requestedCodec = msg[5] is >= RemoteVideoCodec.Jpeg and <= RemoteVideoCodec.Av1 ? msg[5] : RemoteVideoCodec.Jpeg;
                        if (msg.Length >= 8)
                            _bitrateKbps = Math.Min(RemoteVideoCodec.MaxKbps, BinaryPrimitives.ReadUInt16LittleEndian(msg.AsSpan(6)) * 100);
                        _drawCursor = msg.Length < 9 || (msg[8] & RemoteDesktopProtocol.SettingsHideCursor) == 0;
                        Interlocked.Increment(ref _settingsVersion);
                        _refresh = true;
                        break;
                    case RemoteDesktopProtocol.RefreshFull:
                        _refresh = true;
                        break;
                    case Background.BackgroundPipe.Attach when background is not null:
                        // Der vorige Betrachter hat seine letzten Bilder nicht mehr bestätigt.
                        Interlocked.Exchange(ref _inFlight, 0);
                        _attached = true;
                        break;
                    case RemoteDesktopProtocol.InputLock when msg.Length >= 2 && msg[1] == RemoteDesktopProtocol.InputLockAlive:
                        _lock?.Alive();
                        break;
                    default:
                        _inputQueue.Enqueue(msg);
                        break;
                }
                _wake.Set();
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            _stop.Cancel();
            _wake.Set();
        }
    }

    private void Loop()
    {
        var lastFrame = Stopwatch.StartNew();
        var lastClipboard = Stopwatch.StartNew();
        var lastMonitors = Stopwatch.StartNew();
        var lastWindows = Stopwatch.StartNew();
        var lastInput = Stopwatch.StartNew();
        var lastSpeed = Stopwatch.StartNew();
        var captures = 0;
        var lastError = "";
        int width = 0, height = 0;
        // Hängt dieser Thread, etwa weil die Leitung steht, kann nur ein anderer die Sperre lösen. Reicht das Abbrechen nicht, endet der
        // Prozess, und Windows gibt die Eingabe selbst frei.
        using var guard = _lock is null ? null : new Timer(_ =>
        {
            if (_lock.Hangs(InputLockKeeper.Overdue)) _stop.Cancel();
            if (_lock.Hangs(InputLockKeeper.Hopeless)) Environment.Exit(1);
        }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        try
        {
            if (_lock is not null) SendLock(_lock.State());
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var switched = capture.SyncDesktop();
                    if (switched)
                    {
                        _refresh = true;
                        _displayInfoDirty = true;
                    }
                    if (_lock?.Tick(switched) is { } state) SendLock(state);

                    while (_inputQueue.TryDequeue(out var msg))
                    {
                        // Im Hintergrundmodus fragt jede Mausbewegung das Fenster darunter, deshalb zählt von mehreren hintereinander nur die letzte.
                        if (background is not null && msg[0] == RemoteDesktopProtocol.MouseMove && _inputQueue.TryPeek(out var next) && next[0] == RemoteDesktopProtocol.MouseMove) continue;
                        ApplyInput(msg);
                        if (input.TakeRefused() && _clock.Elapsed - _refusedAt > TimeSpan.FromSeconds(10))
                        {
                            _refusedAt = _clock.Elapsed;
                            TrySend(TextMessage(RemoteDesktopProtocol.Notice, "Maus und Tastatur kommen gerade nicht an. Vermutlich hat eine andere Fernwartung oder ein anderes Fenster die Eingabe am Gerät gesperrt."));
                        }
                        lastInput.Restart();
                    }

                    // Monitore immer wieder einlesen: Jemand kann einen an- oder abstecken, die Auflösung oder die Anordnung ändern.
                    if (display is not null && (_displayInfoDirty || lastMonitors.Elapsed > TimeSpan.FromSeconds(1)))
                    {
                        lastMonitors.Restart();
                        var monitors = display.Monitors();
                        if (monitors.Count == 0) monitors = _monitors; // beim Umschalten nennt das System kurz keinen
                        if (_displayInfoDirty || !monitors.SequenceEqual(_monitors))
                        {
                            _monitor = Follow(_monitor, _monitors, monitors);
                            _monitors = monitors;
                            SendDisplayInfo();
                        }
                    }
                    else if (display is null && _displayInfoDirty)
                    {
                        SendDisplayInfo();
                    }

                    if (_attached)
                    {
                        _attached = false;
                        width = height = 0;
                        _windows = null;
                        _speed = null;
                        _refresh = _displayInfoDirty = true;
                    }
                    if (background is not null && lastWindows.Elapsed > TimeSpan.FromMilliseconds(300))
                    {
                        lastWindows.Restart();
                        var windows = JsonSerializer.Serialize(background.Windows(), JsonOptions);
                        if (windows != _windows) Send(TextMessage(BackgroundProtocol.Windows, _windows = windows));
                    }

                    if (_clipboardSync && clipboard is not null && lastClipboard.Elapsed > TimeSpan.FromMilliseconds(400))
                    {
                        lastClipboard.Restart();
                        PollClipboard();
                    }

                    if (background is not null && lastSpeed.Elapsed >= TimeSpan.FromSeconds(1))
                    {
                        var load = background.Load;
                        var speed = new BackgroundSpeed((int)Math.Round(captures / lastSpeed.Elapsed.TotalSeconds), load.Milliseconds, load.Hung);
                        if (speed != _speed) Send(TextMessage(BackgroundProtocol.Speed, JsonSerializer.Serialize(_speed = speed, JsonOptions)));
                        captures = 0;
                        lastSpeed.Restart();
                    }

                    var interval = TimeSpan.FromMilliseconds(1000.0 / _maxFps);
                    // Kurz nach einer Eingabe soll man ihre Wirkung sofort sehen, auch bei niedriger Bildrate.
                    if (background is not null && lastInput.Elapsed < TimeSpan.FromMilliseconds(700) && interval > QuickInterval) interval = QuickInterval;
                    var busy = Volatile.Read(ref _inFlight) + (_video?.Pending ?? 0);
                    if (busy < MaxInFlight && lastFrame.Elapsed >= interval && _clock.Elapsed >= _sendAllowedAt)
                    {
                        lastFrame.Restart();
                        captures++;
                        var selected = _monitor >= 0 && _monitor < _monitors.Count ? _monitors[_monitor] : null;
                        capture.DrawCursor = _drawCursor;
                        var frame = _view.Apply(capture.Capture(), selected, _maxHeight);
                        // Nach einer Fehlermeldung die Bildgröße erneut schicken: der Browser blendet die Meldung dann aus.
                        if (frame.Width != width || frame.Height != height || lastError != "")
                        {
                            width = frame.Width;
                            height = frame.Height;
                            Send(FrameEncoder.ScreenInfoMessage(width, height));
                            _refresh = true;
                        }
                        if (_refresh)
                        {
                            _encoder.Reset();
                            _refresh = false;
                            _needKey = true;
                        }
                        var rects = _encoder.Diff(frame);
                        if (EnsureVideo(frame))
                        {
                            // Nach der letzten Änderung noch etwa eine Sekunde weiter kodieren:
                            // der Encoder verfeinert das Bild, bis es scharf ist.
                            if (rects.Count > 0 || _needKey) _tail = Math.Max(2, _maxFps);
                            if (_tail > 0)
                            {
                                _tail--;
                                try
                                {
                                    _video!.Submit(frame, _needKey);
                                    _needKey = false;
                                }
                                catch (Exception ex) when (ex is not OutOfMemoryException)
                                {
                                    VideoFailed(ex);
                                }
                            }
                        }
                        else if (rects.Count > 0)
                        {
                            Interlocked.Increment(ref _inFlight);
                            var message = _encoder.EncodeMessage(frame, rects);
                            Send(message);
                            Pace(message.Length);
                        }
                        lastError = "";
                    }
                    DrainVideo();

                    var wait = interval - lastFrame.Elapsed;
                    _wake.WaitOne(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(5));
                }
                catch (Mac.ScreenGoneException)
                {
                    _screenGone = true;
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (_stop.IsCancellationRequested) break;
                    // Z. B. Desktop kurz nicht erreichbar beim Wechsel zum Sperrbildschirm: melden und weiter versuchen.
                    if (ex.Message != lastError)
                    {
                        lastError = ex.Message;
                        TrySend(FrameEncoder.StatusMessage($"Bildschirm nicht verfügbar: {ex.Message}"));
                    }
                    _refresh = true;
                    _wake.WaitOne(TimeSpan.FromSeconds(1));
                }
            }
        }
        finally
        {
            _lock?.End();
            _video?.Dispose();
            // Änderungen am Gerät immer zurücknehmen, auch wenn der Browser einfach weg ist.
            try { display?.RestoreModes(); } catch (Exception) { }
            try { if (tweaks?.Active == true) tweaks.Restore(); } catch (Exception) { }
            (input as IDisposable)?.Dispose();
            (clipboard as IDisposable)?.Dispose();
        }
    }

    private int EffectiveBitrateKbps(int width, int height)
        => _bitrateKbps > 0 ? _bitrateKbps : VideoEncoders.AutoBitrateKbps(width, height, _maxFps);

    /// <summary>Bei fester Bitrate nicht schneller senden, als die Bitrate erlaubt (gilt auch für JPEG).</summary>
    private void Pace(int bytes)
    {
        var kbps = _bitrateKbps;
        if (kbps <= 0) return;
        var now = _clock.Elapsed;
        var start = _sendAllowedAt > now ? _sendAllowedAt : now;
        _sendAllowedAt = start + TimeSpan.FromSeconds(bytes * 8.0 / (kbps * 1000.0));
    }

    /// <summary>Video-Encoder passend zu Einstellungen und Bildgröße bereitstellen. false = JPEG senden.</summary>
    private bool EnsureVideo(ScreenFrame frame)
    {
        var want = (byte)_requestedCodec;
        if (want == RemoteVideoCodec.Jpeg || _failedCodecs.Contains(want) || !VideoEncoders.Available.Contains(want))
        {
            if (_video is not null || _activeCodec != RemoteVideoCodec.Jpeg) SwitchToJpeg();
            return false;
        }
        var version = Volatile.Read(ref _settingsVersion);
        if (_video is { } v && v.Codec == want && v.Options.Width == frame.Width && v.Options.Height == frame.Height && _videoSettings == version)
            return true;

        _video?.Dispose();
        _video = null;
        try
        {
            _video = VideoEncoders.Create(want, new VideoEncoderOptions(frame.Width, frame.Height, _maxFps,
                EffectiveBitrateKbps(frame.Width, frame.Height)), () => _wake.Set());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            VideoFailed(ex);
            return false;
        }
        _videoSettings = version;
        _needKey = true;
        if (_activeCodec != want)
        {
            _activeCodec = want;
            _displayInfoDirty = true;
        }
        return true;
    }

    private void SwitchToJpeg()
    {
        _video?.Dispose();
        _video = null;
        _activeCodec = RemoteVideoCodec.Jpeg;
        _displayInfoDirty = true;
        // Der Browser zeigt noch das letzte Videobild: einmal komplett neu schicken.
        _encoder.Reset();
        _refresh = true;
    }

    private void VideoFailed(Exception ex)
    {
        var codec = _video?.Codec ?? (byte)_requestedCodec;
        _failedCodecs.Add(codec);
        SwitchToJpeg();
        TrySend(TextMessage(RemoteDesktopProtocol.Notice,
            $"{RemoteVideoCodec.Name(codec).ToUpperInvariant()} geht auf diesem Gerät nicht ({ex.Message}). Weiter mit JPEG."));
    }

    private void DrainVideo()
    {
        if (_video is null) return;
        while (_video.TryTake(out var v))
        {
            var o = _video.Options;
            var msg = new byte[7 + v.Data.Length];
            msg[0] = RemoteDesktopProtocol.VideoFrame;
            msg[1] = _video.Codec;
            msg[2] = (byte)(v.Keyframe ? 1 : 0);
            BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(3), (ushort)((o.Width + 1) & ~1));
            BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(5), (ushort)((o.Height + 1) & ~1));
            v.Data.CopyTo(msg, 7);
            Interlocked.Increment(ref _inFlight);
            Send(msg);
            Pace(msg.Length);
        }
    }

    private void ApplyInput(byte[] m)
    {
        var s = m.AsSpan();
        switch (m[0])
        {
            case RemoteDesktopProtocol.MouseMove when m.Length >= 5:
            {
                var (x, y) = _view.ToSource(BinaryPrimitives.ReadInt16LittleEndian(s[1..]), BinaryPrimitives.ReadInt16LittleEndian(s[3..]));
                input.MouseMove(x, y);
                break;
            }
            case RemoteDesktopProtocol.MouseButton when m.Length >= 7:
            {
                var (x, y) = _view.ToSource(BinaryPrimitives.ReadInt16LittleEndian(s[3..]), BinaryPrimitives.ReadInt16LittleEndian(s[5..]));
                input.MouseButton(m[1], m[2] != 0, x, y);
                break;
            }
            case RemoteDesktopProtocol.MouseWheel when m.Length >= 5:
                input.MouseWheel(BinaryPrimitives.ReadInt16LittleEndian(s[1..]), BinaryPrimitives.ReadInt16LittleEndian(s[3..]));
                break;
            case RemoteDesktopProtocol.Key when m.Length >= 3 && m.Length >= 3 + m[2]:
                input.Key(Encoding.ASCII.GetString(m, 3, m[2]), m[1] != 0);
                break;
            case RemoteDesktopProtocol.TypeText:
                input.TypeText(Text(m));
                break;
            case RemoteDesktopProtocol.TypeKeys:
            {
                var text = Text(m);
                input.TypeKeys(text.Length > RemoteDesktopProtocol.MaxTypeKeysChars ? text[..RemoteDesktopProtocol.MaxTypeKeysChars] : text);
                break;
            }
            case RemoteDesktopProtocol.ClipboardSet when clipboard is not null:
                clipboard.SetText(Text(m));
                _clipboardSeq = clipboard.Sequence; // eigene Änderung nicht zurückschicken
                break;
            case RemoteDesktopProtocol.ClipboardSync when m.Length >= 2:
                _clipboardSync = m[1] != 0 && clipboard is not null;
                if (_clipboardSync) _clipboardSeq = clipboard!.Sequence;
                break;
            case RemoteDesktopProtocol.SelectMonitor when m.Length >= 2:
                _monitor = (sbyte)m[1];
                _refresh = true;
                _displayInfoDirty = true;
                break;
            case RemoteDesktopProtocol.SetResolution when m.Length >= 7 && display is { CanChangeResolution: true }:
            {
                var w = BinaryPrimitives.ReadUInt16LittleEndian(s[1..]);
                var h = BinaryPrimitives.ReadUInt16LittleEndian(s[3..]);
                var hz = BinaryPrimitives.ReadUInt16LittleEndian(s[5..]);
                var ok = w == 0 ? Try(display.RestoreModes) : display.SetMode(_monitor, new RemoteDisplayMode(w, h, hz));
                if (!ok) TrySend(FrameEncoder.StatusMessage("Die Auflösung ließ sich nicht ändern."));
                _refresh = true;
                _displayInfoDirty = true;
                break;
            }
            case RemoteDesktopProtocol.Declutter when m.Length >= 2 && tweaks is not null:
                if (m[1] != 0 ? !tweaks.Declutter() : !Try(tweaks.Restore))
                    TrySend(FrameEncoder.StatusMessage("Desktop ließ sich nicht entschlacken."));
                _refresh = true;
                _displayInfoDirty = true;
                break;
            case BackgroundProtocol.ActivateWindow when m.Length >= 9:
                background?.Activate(BinaryPrimitives.ReadUInt64LittleEndian(s[1..]));
                break;
            case BackgroundProtocol.CloseWindow when m.Length >= 9:
                background?.Close(BinaryPrimitives.ReadUInt64LittleEndian(s[1..]));
                break;
            case Background.BackgroundPipe.Start when background is not null:
            {
                var start = JsonSerializer.Deserialize<Background.BackgroundStart>(s[1..])!;
                string? error = null;
                try { background.Start(start); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { error = ex.Message; }
                Send(TextMessage(Background.BackgroundPipe.Started, JsonSerializer.Serialize(new Background.BackgroundStarted(start.Id, error))));
                break;
            }
            case RemoteDesktopProtocol.CtrlAltDel:
                _lock?.OwnKeys();
                break;
            case RemoteDesktopProtocol.InputLock when m.Length >= 2 && _lock is not null:
                SendLock(m[1] != 0 ? _lock.Lock() : _lock.Unlock(null));
                break;
            case RemoteDesktopProtocol.LockScreen when background is null:
                if (!input.LockScreen()) TrySend(FrameEncoder.StatusMessage("Das Gerät ließ sich nicht sperren."));
                break;
        }
    }

    private void SendLock(InputLockKeeper.Report report)
    {
        var message = TextMessage(RemoteDesktopProtocol.InputLockState, " " + report.Reason);
        message[1] = report.On ? RemoteDesktopProtocol.InputLockOn : RemoteDesktopProtocol.InputLockFree;
        Send(message);
    }

    private void PollClipboard()
    {
        var seq = clipboard!.Sequence;
        if (seq == _clipboardSeq) return;
        _clipboardSeq = seq;
        var text = clipboard.GetText();
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > RemoteDesktopProtocol.MaxClipboardChars) text = text[..RemoteDesktopProtocol.MaxClipboardChars];
        Send(TextMessage(RemoteDesktopProtocol.Clipboard, text));
    }

    /// <summary>
    /// Bleibt beim gewählten Monitor, auch wenn er durch einen neuen einen anderen Platz in der Liste bekommt. Ist er weg, geht es auf dem
    /// Hauptmonitor weiter. -1 heißt alle.
    /// </summary>
    internal static int Follow(int selected, IReadOnlyList<RemoteMonitor> before, IReadOnlyList<RemoteMonitor> now)
    {
        if (selected < 0 || now.Count == 0) return -1;
        var place = -1;
        if (selected < before.Count)
        {
            var old = before[selected];
            place = now.ToList().FindIndex(m => old.Id is null ? m.Name == old.Name : m.Id == old.Id);
        }
        else if (before.Count == 0 && selected < now.Count) place = selected;
        return place >= 0 ? place : Math.Max(0, now.ToList().FindIndex(m => m.Primary));
    }

    private void SendDisplayInfo()
    {
        _displayInfoDirty = false;
        var info = new RemoteDisplayInfo(
            _monitors, _monitor,
            display?.CanChangeResolution == true ? display.Modes(_monitor) : [],
            display?.CurrentMode(_monitor),
            display?.ResolutionChanged == true,
            display?.CanChangeResolution == true,
            tweaks is not null, tweaks?.Active == true,
            clipboard is not null,
            background is null && (OperatingSystem.IsWindows() || !TestPatternCapture.Enabled),
            ["jpeg", .. VideoEncoders.Available.Where(c => !_failedCodecs.Contains(c)).Select(RemoteVideoCodec.Name)],
            RemoteVideoCodec.Name(_activeCodec),
            _video is null ? 0 : _video.Options.BitrateKbps);
        Send(TextMessage(RemoteDesktopProtocol.DisplayInfo, JsonSerializer.Serialize(info, JsonOptions)));
    }

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static bool Try(Action action)
    {
        try { action(); return true; } catch (Exception) { return false; }
    }

    private static string Text(byte[] m)
    {
        var text = Encoding.UTF8.GetString(m, 1, m.Length - 1);
        return text.Length > RemoteDesktopProtocol.MaxClipboardChars ? text[..RemoteDesktopProtocol.MaxClipboardChars] : text;
    }

    internal static byte[] TextMessage(byte type, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var msg = new byte[1 + bytes.Length];
        msg[0] = type;
        bytes.CopyTo(msg, 1);
        return msg;
    }

    private void Send(byte[] message) => pipe.WriteAsync(message, _stop.Token).GetAwaiter().GetResult();

    private void TrySend(byte[] message)
    {
        try { Send(message); } catch (Exception) { }
    }
}
