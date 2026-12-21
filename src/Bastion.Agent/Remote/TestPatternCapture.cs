namespace Bastion.Agent.Remote;

/// <summary>
/// Bewegtes Testbild für die Entwicklung auf Systemen ohne Bildaufnahme (Linux/macOS vorerst).
/// Nur aktiv, wenn die Umgebungsvariable BASTION_REMOTE_TESTPATTERN=1 gesetzt ist.
/// </summary>
public sealed class TestPatternCapture(int width = 1280, int height = 720) : IScreenCapture
{
    private readonly byte[] _pixels = new byte[width * height * 4];
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private int _cursorX = width / 2, _cursorY = height / 2;

    public static bool Enabled => Environment.GetEnvironmentVariable("BASTION_REMOTE_TESTPATTERN") == "1";

    public ScreenFrame Capture()
    {
        var stride = width * 4;
        // Hintergrund: ruhiger Farbverlauf in Kacheln, damit die Erkennung geänderter Bereiche greift.
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = y * stride + x * 4;
            _pixels[i] = (byte)(40 + x * 80 / width);
            _pixels[i + 1] = (byte)(30 + y * 60 / height);
            _pixels[i + 2] = 25;
            _pixels[i + 3] = 255;
        }
        // Wandernder Balken = Bewegung.
        var pos = (int)(_clock.Elapsed.TotalSeconds * 200) % Math.Max(1, width - 120);
        Fill(pos, height / 3, 120, 80, 20, 184, 166);
        // Fadenkreuz an der zuletzt gemeldeten Mausposition.
        Fill(_cursorX - 10, _cursorY - 1, 21, 3, 255, 255, 255);
        Fill(_cursorX - 1, _cursorY - 10, 3, 21, 255, 255, 255);
        return new ScreenFrame(_pixels, width, height, stride);
    }

    public void MoveCursor(int x, int y) { _cursorX = x; _cursorY = y; }

    private void Fill(int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (var y = Math.Max(0, y0); y < Math.Min(height, y0 + h); y++)
        for (var x = Math.Max(0, x0); x < Math.Min(width, x0 + w); x++)
        {
            var i = (y * width + x) * 4;
            _pixels[i] = b; _pixels[i + 1] = g; _pixels[i + 2] = r; _pixels[i + 3] = 255;
        }
    }

    public bool SyncDesktop() => false;
    public void Dispose() { }
}

/// <summary>Eingaben für das Testbild: bewegt nur das Fadenkreuz.</summary>
public sealed class TestPatternInput(TestPatternCapture capture) : IInputInjector
{
    public void MouseMove(int x, int y) => capture.MoveCursor(x, y);
    public void MouseButton(int button, bool down, int x, int y) => capture.MoveCursor(x, y);
    public void MouseWheel(int vertical, int horizontal) { }
    public void Key(string code, bool down) { }
}
