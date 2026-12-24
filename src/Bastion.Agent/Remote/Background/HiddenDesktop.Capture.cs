using System.Runtime.InteropServices;
using Bastion.Agent.Remote.Windows;
using static Bastion.Agent.Remote.Background.HiddenNative;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Bild der verborgenen Arbeitsfläche. Windows setzt sie nicht selbst zusammen, ein Abgriff des Bildschirms bliebe schwarz. Deshalb zeichnet
/// sich jedes Fenster einzeln (<see cref="WindowPainter"/>), und hier entsteht aus den fertigen Bildern das Gesamtbild.
/// </summary>
internal sealed partial class HiddenDesktop
{
    /// <summary>So lange wartet das Gesamtbild auf das vordere Fenster, damit es seinen neuesten Stand zeigt.</summary>
    private const int Patience = 25;
    private const int MaxPainters = 64;

    private readonly Dictionary<IntPtr, WindowPainter> _painters = [];
    private readonly AutoResetEvent _painted = new(false);
    private byte[] _backdrop = [], _buffer = [];
    private int _width, _height;
    private long _input = long.MinValue / 2;
    /// <summary>Woraus das letzte Gesamtbild entstand. Ist alles gleich, bleibt es stehen.</summary>
    private List<(IntPtr Window, int Version, bool Blank, RECT Outer, RECT Visible)> _scene = [];
    private WindowPainter? _front;

    public bool DrawCursor { get; set; }

    public BackgroundLoad Load => new((int)Math.Round(_front?.Pace.Cost ?? 0), _front is { } f && (f.Pace.Hung || f.Stuck));

    public ScreenFrame Capture()
    {
        var w = GetSystem(SM_CXSCREEN, 1024);
        var h = GetSystem(SM_CYSCREEN, 768);
        if (_width != w || _height != h)
        {
            (_width, _height) = (w, h);
            _backdrop = new byte[w * h * 4];
            _buffer = new byte[w * h * 4];
            Backdrop.Paint(_backdrop, w, h);
            _backdrop.CopyTo(_buffer, 0);
            _scene = [];
        }

        var windows = TopLevel();
        var shown = Visible(windows);
        Request(shown);
        foreach (var gone in _painters.Keys.Except(windows).ToList())
        {
            _painters[gone].Stop();
            _painters.Remove(gone);
        }

        var scene = shown.Select(s => (s.Window, s.Painter.Version, s.Painter.Blank, s.Outer, s.Visible)).ToList();
        if (!scene.SequenceEqual(_scene))
        {
            _scene = scene;
            _backdrop.CopyTo(_buffer, 0);
            for (var i = shown.Count - 1; i >= 0; i--) Compose(shown[i]);
        }
        return new ScreenFrame(_buffer, w, h, w * 4);
    }

    private readonly record struct Pane(IntPtr Window, WindowPainter Painter, RECT Outer, RECT Visible, bool Covered);

    /// <summary>Alle sichtbaren Fenster, das vorderste zuerst.</summary>
    private List<Pane> Visible(List<IntPtr> windows)
    {
        var list = new List<Pane>();
        var solid = new List<TileRect>();
        foreach (var hwnd in windows)
        {
            if (!Shown(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var outer) || outer.Width is <= 0 or > 16384 || outer.Height is <= 0 or > 16384) continue;
            if (outer.Left >= _width || outer.Top >= _height || outer.Right <= 0 || outer.Bottom <= 0)
            {
                // Auf einem zweiten Bildschirm aufgegangen: hereinholen, sonst wäre es hier nie zu sehen.
                if (Title(hwnd).Length > 0 && hwnd != _drag?.Window) SetWindowPos(hwnd, IntPtr.Zero, 60, 60, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
                continue;
            }
            if (!_painters.TryGetValue(hwnd, out var painter))
            {
                if (_painters.Count >= MaxPainters) continue;
                _painters[hwnd] = painter = new WindowPainter(hwnd, _desktop, _painted);
            }
            var visible = VisibleFrame(hwnd, outer);
            var area = new TileRect(visible.Left, visible.Top, visible.Width, visible.Height);
            list.Add(new Pane(hwnd, painter, outer, visible, PaintPace.Covered(area, solid)));
            // Durch halb durchsichtige Fenster und solche mit eigener Form sieht man das dahinter.
            if (((uint)GetWindowLong(hwnd, GWL_EXSTYLE) & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) == 0 && GetWindowRgnBox(hwnd, out _) == 0) solid.Add(area);
        }
        return list;
    }

    /// <summary>Fordert von jedem Fenster ein neues Bild an, das an der Reihe ist, und wartet kurz auf das vordere.</summary>
    private void Request(List<Pane> panes)
    {
        var now = Environment.TickCount64;
        // Das vorderste und das dahinter, denn vorn liegt oft nur ein Menü oder ein Hinweis.
        bool InFront(int i) => i < 2 || panes[i].Window == _active;
        for (var i = 0; i < panes.Count; i++)
        {
            var p = panes[i];
            if (!p.Covered && !p.Painter.Busy && p.Painter.Pace.Due(now, InFront(i), now - _input)) p.Painter.Request();
        }
        _front = panes.FirstOrDefault(p => p.Window == _active) is { Painter: not null } active ? active.Painter : panes.Count > 0 ? panes[0].Painter : null;
        var until = now + Patience;
        while (_front is { Busy: true, Stuck: false } && until - Environment.TickCount64 is > 0 and var left) _painted.WaitOne((int)left);
    }

    private void Compose(Pane p)
    {
        if (p.Painter.Blank) { FillPlaceholder(p.Visible); return; }
        p.Painter.Read((pixels, width, height) => PaintPace.Copy(pixels, width, height, p.Visible.Left - p.Outer.Left, p.Visible.Top - p.Outer.Top,
            _buffer, _width, _height, new TileRect(p.Visible.Left, p.Visible.Top, p.Visible.Width, p.Visible.Height)));
    }

    /// <summary>Fenster ohne Bild: eine graue Fläche mit Rand statt eines schwarzen Lochs. Den Grund zeigt die Fensterleiste im Browser.</summary>
    private void FillPlaceholder(RECT area)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(_buffer.AsSpan());
        int left = Math.Max(0, area.Left), right = Math.Min(_width, area.Right);
        for (var y = Math.Max(0, area.Top); y < Math.Min(_height, area.Bottom) && left < right; y++)
        {
            var row = pixels.Slice(y * _width + left, right - left);
            row.Fill(y == area.Top || y == area.Bottom - 1 ? 0xFF55636Eu : 0xFF262F36u);
            row[0] = row[^1] = 0xFF55636Eu;
        }
    }

    private static int GetSystem(int index, int fallback) => Native.GetSystemMetrics(index) is > 0 and < ushort.MaxValue and var n ? n : fallback;

    /// <summary>
    /// Der Teil des Fensters, den man wirklich sieht. Seit Windows 10 gehört zum Fenster ein unsichtbarer Rand zum Anfassen, der beim
    /// Zeichnen schwarz bliebe.
    /// </summary>
    private static RECT VisibleFrame(IntPtr hwnd, RECT outer)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) == 0 && frame.Width > 0 && frame.Height > 0
            && frame.Left >= outer.Left && frame.Top >= outer.Top && frame.Right <= outer.Right && frame.Bottom <= outer.Bottom
            && (frame.Left, frame.Top, frame.Right, frame.Bottom) != (outer.Left, outer.Top, outer.Right, outer.Bottom)) return frame;
        var style = (uint)GetWindowLong(hwnd, GWL_STYLE);
        if ((style & WS_THICKFRAME) == 0 || (style & WS_CAPTION) != WS_CAPTION) return outer;
        // Auf einer verborgenen Arbeitsfläche weiß DWM den sichtbaren Rahmen nicht immer. Dann zählt die Breite des Rands laut Windows, eine Linie bleibt sichtbar.
        var x = Math.Max(0, Native.GetSystemMetrics(SM_CXSIZEFRAME) + Native.GetSystemMetrics(SM_CXPADDEDBORDER) - 1);
        var y = Math.Max(0, Native.GetSystemMetrics(SM_CYSIZEFRAME) + Native.GetSystemMetrics(SM_CXPADDEDBORDER) - 1);
        return new RECT { Left = outer.Left + x, Top = outer.Top + (IsZoomed(hwnd) ? y : 0), Right = outer.Right - x, Bottom = outer.Bottom - y };
    }

    private void ReleasePainters()
    {
        foreach (var painter in _painters.Values) painter.Stop();
        _painters.Clear();
    }
}
