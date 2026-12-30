using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote;

/// <summary>
/// Bewegtes Testbild für die Entwicklung auf Systemen ohne Bildaufnahme (Linux/macOS vorerst).
/// Nur aktiv, wenn die Umgebungsvariable BASTION_REMOTE_TESTPATTERN=1 gesetzt ist. Spielt zwei Monitore (oder so viele, wie in der Datei
/// BASTION_REMOTE_TESTMONITORS steht, auch während der Sitzung änderbar),
/// Auflösungen, Zwischenablage und „Desktop entschlacken“ nach, damit sich die Oberfläche testen lässt.
/// </summary>
public sealed class TestPatternCapture : IScreenCapture, IDisplayControl, IDesktopTweaks, IClipboardAccess
{
    private static readonly RemoteDisplayMode[] AllModes = [new(2560, 720, 60), new(1920, 540, 60), new(1280, 360, 30)];
    private static readonly RemoteDisplayMode Original = AllModes[0];

    private byte[] _pixels = [];
    private int _width, _height;
    private RemoteDisplayMode _mode = Original;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private int _cursorX = 640, _cursorY = 360;
    private string _clipboard = "";

    public static bool Enabled => Environment.GetEnvironmentVariable("BASTION_REMOTE_TESTPATTERN") == "1";

    public ScreenFrame Capture()
    {
        if (_width != _mode.Width || _height != _mode.Height)
        {
            _width = _mode.Width;
            _height = _mode.Height;
            _pixels = new byte[_width * _height * 4];
        }
        var stride = _width * 4;
        // Hintergrund: ruhiger Farbverlauf, beim „Entschlacken“ einfarbig.
        for (var y = 0; y < _height; y++)
        for (var x = 0; x < _width; x++)
        {
            var i = y * stride + x * 4;
            var second = x >= _width / 2;
            _pixels[i] = Active ? (byte)45 : (byte)(40 + x * 80 / _width);
            _pixels[i + 1] = Active ? (byte)45 : (byte)(30 + y * 60 / _height + (second ? 40 : 0));
            _pixels[i + 2] = Active ? (byte)45 : (byte)25;
            _pixels[i + 3] = 255;
        }
        // Wandernder Balken = Bewegung.
        var pos = (int)(_clock.Elapsed.TotalSeconds * 200) % Math.Max(1, _width - 120);
        Fill(pos, _height / 3, 120, 80, 20, 184, 166);
        // Fadenkreuz an der zuletzt gemeldeten Mausposition.
        if (DrawCursor)
        {
            Fill(_cursorX - 10, _cursorY - 1, 21, 3, 255, 255, 255);
            Fill(_cursorX - 1, _cursorY - 10, 3, 21, 255, 255, 255);
        }
        return new ScreenFrame(_pixels, _width, _height, stride);
    }

    public bool DrawCursor { get; set; } = true;

    public void MoveCursor(int x, int y) { _cursorX = x; _cursorY = y; }

    private void Fill(int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (var y = Math.Max(0, y0); y < Math.Min(_height, y0 + h); y++)
        for (var x = Math.Max(0, x0); x < Math.Min(_width, x0 + w); x++)
        {
            var i = (y * _width + x) * 4;
            _pixels[i] = b; _pixels[i + 1] = g; _pixels[i + 2] = r; _pixels[i + 3] = 255;
        }
    }

    public bool SyncDesktop() => false;
    public void Dispose() { }

    // ---- Monitore nebeneinander ----
    public IReadOnlyList<RemoteMonitor> Monitors()
    {
        var count = 2;
        if (Environment.GetEnvironmentVariable("BASTION_REMOTE_TESTMONITORS") is { Length: > 0 } file && File.Exists(file)
            && int.TryParse(File.ReadAllText(file), out var wanted)) count = Math.Clamp(wanted, 1, 6);
        var width = _mode.Width / count;
        return Enumerable.Range(0, count).Select(i => new RemoteMonitor(i, $"Testmonitor {i + 1}", i * width, 0, width, _mode.Height, i == 0)).ToList();
    }

    public bool CanChangeResolution => true;
    public IReadOnlyList<RemoteDisplayMode> Modes(int monitor) => AllModes;
    public RemoteDisplayMode? CurrentMode(int monitor) => _mode;
    public bool ResolutionChanged => _mode != Original;

    public bool SetMode(int monitor, RemoteDisplayMode mode)
    {
        if (!AllModes.Contains(mode)) return false;
        _mode = mode;
        return true;
    }

    public void RestoreModes() => _mode = Original;

    // ---- Desktop entschlacken ----
    public bool Active { get; private set; }
    public bool Declutter() { Active = true; return true; }
    public void Restore() => Active = false;

    // ---- Zwischenablage ----
    public long Sequence { get; private set; }
    public string? GetText() => _clipboard;
    public void SetText(string text) { _clipboard = text; Sequence++; }
}

/// <summary>Eingaben für das Testbild: bewegt das Fadenkreuz; getippter Text landet in der Zwischenablage.</summary>
public sealed class TestPatternInput(TestPatternCapture capture) : IInputInjector
{
    public void MouseMove(int x, int y) => capture.MoveCursor(x, y);
    public void MouseButton(int button, bool down, int x, int y) => capture.MoveCursor(x, y);
    public void MouseWheel(int vertical, int horizontal) { }
    public void Key(string code, bool down) { }
    public void TypeText(string text) => capture.SetText("Getippt: " + text);
}

/// <summary>Eingabesperre fürs Testbild: tut nichts, zeigt aber den ganzen Ablauf.</summary>
public sealed class TestPatternBlocker : IInputBlocker
{
    public bool Blocked { get; private set; }
    public string? Block(bool renew) { Blocked = true; return null; }
    public void Release() => Blocked = false;
    public bool KeepsAfterSwitch(bool ownKeys) => ownKeys;
}
