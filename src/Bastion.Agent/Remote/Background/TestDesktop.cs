using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Background;

/// <summary>Nachgestellte Arbeitsfläche für die Entwicklung ohne Windows (BASTION_REMOTE_TESTPATTERN=1): Jeder Start legt ein einfaches Fenster an.</summary>
internal sealed class TestDesktop : IBackgroundDesktop
{
    private const int Width = 1600, Height = 900, Bar = 32;
    private sealed class Pane { public ulong Id; public string Title = ""; public int X, Y, W = 720, H = 420; public string Text = ""; }

    private readonly List<Pane> _panes = [];
    private readonly byte[] _backdrop = new byte[Width * Height * 4], _pixels = new byte[Width * Height * 4];
    private ulong _next = 1;
    private (Pane Pane, int Dx, int Dy)? _drag;

    public TestDesktop()
    {
        if (Environment.GetEnvironmentVariable("BASTION_BACKGROUND_FAIL") is { Length: > 0 } reason) throw new InvalidOperationException(reason);
        Backdrop.Paint(_backdrop, Width, Height);
    }

    public bool DrawCursor { get; set; }
    public BackgroundLoad Load => new(4, _panes.Count > 0 && _panes[0].Text.Contains("hängt", StringComparison.Ordinal));
    public bool SyncDesktop() => false;

    public ScreenFrame Capture()
    {
        _backdrop.CopyTo(_pixels, 0);
        for (var i = _panes.Count - 1; i >= 0; i--)
        {
            var p = _panes[i];
            Fill(p.X, p.Y, p.W, p.H, 12, 12, 12);
            Fill(p.X, p.Y, p.W, Bar, i == 0 ? (byte)223 : (byte)243, 236, 235);
            Fill(p.X + 12, p.Y + 11, Math.Min(p.W - 80, p.Title.Length * 7), 10, 60, 90, 120);
            Fill(p.X + p.W - 30, p.Y + 10, 12, 12, 200, 60, 60);
            for (var line = 0; line * 60 < p.Text.Length && line < 20; line++) Fill(p.X + 14, p.Y + Bar + 14 + line * 18, Math.Min(60, p.Text.Length - line * 60) * 8, 8, 220, 220, 220);
        }
        return new ScreenFrame(_pixels, Width, Height, Width * 4);
    }

    private void Fill(int x0, int y0, int w, int h, byte r, byte g, byte b)
    {
        for (var y = Math.Max(0, y0); y < Math.Min(Height, y0 + h); y++)
        for (var x = Math.Max(0, x0); x < Math.Min(Width, x0 + w); x++)
        {
            var i = (y * Width + x) * 4;
            (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = (b, g, r);
        }
    }

    public IReadOnlyList<BackgroundWindow> Windows() => _panes.Select((p, i) => new BackgroundWindow(p.Id, p.Title, p.Title, i == 0, false, false)).ToList();

    public void Activate(ulong id) { if (_panes.Find(p => p.Id == id) is { } pane) { _panes.Remove(pane); _panes.Insert(0, pane); } }
    public void Close(ulong id) => _panes.RemoveAll(p => p.Id == id);

    public void Start(BackgroundStart start)
    {
        if (start.CommandLine.Contains("fehlt", StringComparison.Ordinal)) throw new InvalidOperationException("Das Programm gibt es auf dem Gerät nicht.");
        var n = _panes.Count;
        _panes.Insert(0, new Pane { Id = _next++, Title = Path.GetFileName(start.CommandLine.Split('"', ' ').Last(x => x.Length > 0)), X = 90 + n * 60 % 700, Y = 70 + n * 50 % 380, Text = start.CommandLine });
    }

    public void MouseMove(int x, int y) { if (_drag is var (pane, dx, dy)) (pane.X, pane.Y) = (x - dx, y - dy); }

    public void MouseButton(int button, bool down, int x, int y)
    {
        if (!down) { _drag = null; return; }
        if (_panes.Find(p => x >= p.X && x < p.X + p.W && y >= p.Y && y < p.Y + p.H) is not { } pane) return;
        Activate(pane.Id);
        if (y >= pane.Y + Bar) return;
        if (x > pane.X + pane.W - 40) Close(pane.Id); else _drag = (pane, x - pane.X, y - pane.Y);
    }

    public void MouseWheel(int vertical, int horizontal) { }
    public void Key(string code, bool down) { if (down && code.StartsWith("Key", StringComparison.Ordinal)) TypeText(code[3..].ToLowerInvariant()); }
    public void TypeText(string text) { if (_panes.Count > 0) _panes[0].Text += text; }
    public void Dispose() { }
}
