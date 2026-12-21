using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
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

    public static int Run(string[] args)
    {
        var pipeName = ArgValue(args, "--pipe");
        if (string.IsNullOrEmpty(pipeName) || !pipeName.StartsWith(RemoteDesktopHost.PipePrefix, StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Aufruf: bastion-agent remote-helper --pipe <name>");
            return 2;
        }

        if (OperatingSystem.IsWindows())
            WindowsDesktop.MakeDpiAware();

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        pipe.Connect(15_000);
        var framed = new FramedStream(pipe);

        var (capture, input, unavailable) = CreateBackend();
        using (capture)
        {
            if (capture is null)
            {
                framed.WriteAsync(FrameEncoder.StatusMessage(unavailable!), CancellationToken.None).GetAwaiter().GetResult();
                // Offen bleiben, bis der Browser trennt, damit die Meldung sichtbar bleibt.
                while (framed.ReadAsync(CancellationToken.None).GetAwaiter().GetResult() is not null) { }
                return 0;
            }
            new HelperSession(framed, capture, input!).Run();
        }
        return 0;
    }

    private static (IScreenCapture? Capture, IInputInjector? Input, string? Reason) CreateBackend()
    {
        if (OperatingSystem.IsWindows())
            return (new WindowsScreenCapture(), new WindowsInputInjector(), null);
        if (TestPatternCapture.Enabled)
        {
            var pattern = new TestPatternCapture();
            return (pattern, new TestPatternInput(pattern), null);
        }
        return (null, null, "Bildschirm-Fernwartung gibt es vorerst nur für Windows. Linux und macOS folgen.");
    }

    internal static string? ArgValue(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Schleife des Helfers: Eingaben abspielen, Bildschirm aufnehmen, geänderte Bereiche senden.</summary>
internal sealed class HelperSession(FramedStream pipe, IScreenCapture capture, IInputInjector input)
{
    /// <summary>So viele Bilder dürfen unbestätigt unterwegs sein. Verhindert Stau bei langsamer Leitung.</summary>
    private const int MaxInFlight = 2;

    private readonly ConcurrentQueue<byte[]> _inputQueue = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private readonly FrameEncoder _encoder = new();
    private int _inFlight;
    private volatile int _maxFps = 20;
    private volatile bool _refresh = true;

    public void Run()
    {
        var reader = Task.Run(ReadLoopAsync);
        // Aufnahme und Eingaben auf einem eigenen Thread: unter Windows hängt der Desktop am Thread.
        var thread = new Thread(Loop) { IsBackground = true, Name = "Fernwartung" };
        thread.Start();
        thread.Join();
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
                        _maxFps = Math.Clamp((int)msg[2], 1, 30);
                        break;
                    case RemoteDesktopProtocol.RefreshFull:
                        _refresh = true;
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
        var lastError = "";
        int width = 0, height = 0;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                if (capture.SyncDesktop())
                    _refresh = true;

                while (_inputQueue.TryDequeue(out var msg))
                    ApplyInput(msg);

                var interval = TimeSpan.FromMilliseconds(1000.0 / _maxFps);
                if (Volatile.Read(ref _inFlight) < MaxInFlight && lastFrame.Elapsed >= interval)
                {
                    lastFrame.Restart();
                    var frame = capture.Capture();
                    if (frame.Width != width || frame.Height != height)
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
                    }
                    var rects = _encoder.Diff(frame);
                    if (rects.Count > 0)
                    {
                        Interlocked.Increment(ref _inFlight);
                        Send(_encoder.EncodeMessage(frame, rects));
                    }
                    lastError = "";
                }

                var wait = interval - lastFrame.Elapsed;
                _wake.WaitOne(wait > TimeSpan.Zero ? wait : TimeSpan.FromMilliseconds(5));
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

    private void ApplyInput(byte[] m)
    {
        var s = m.AsSpan();
        switch (m[0])
        {
            case RemoteDesktopProtocol.MouseMove when m.Length >= 5:
                input.MouseMove(BinaryPrimitives.ReadUInt16LittleEndian(s[1..]), BinaryPrimitives.ReadUInt16LittleEndian(s[3..]));
                break;
            case RemoteDesktopProtocol.MouseButton when m.Length >= 7:
                input.MouseButton(m[1], m[2] != 0, BinaryPrimitives.ReadUInt16LittleEndian(s[3..]), BinaryPrimitives.ReadUInt16LittleEndian(s[5..]));
                break;
            case RemoteDesktopProtocol.MouseWheel when m.Length >= 5:
                input.MouseWheel(BinaryPrimitives.ReadInt16LittleEndian(s[1..]), BinaryPrimitives.ReadInt16LittleEndian(s[3..]));
                break;
            case RemoteDesktopProtocol.Key when m.Length >= 3 && m.Length >= 3 + m[2]:
                input.Key(System.Text.Encoding.ASCII.GetString(m, 3, m[2]), m[1] != 0);
                break;
        }
    }

    private void Send(byte[] message) => pipe.WriteAsync(message, _stop.Token).GetAwaiter().GetResult();

    private void TrySend(byte[] message)
    {
        try { Send(message); } catch (Exception) { }
    }
}
