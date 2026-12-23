using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Bastion.Agent.Remote.Windows;
using static Bastion.Agent.Remote.Background.HiddenNative;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Bild der verborgenen Arbeitsfläche. Windows setzt sie nicht selbst zusammen, ein Abgriff des Bildschirms bliebe schwarz. Deshalb zeichnet
/// sich jedes Fenster einzeln (PrintWindow), und hier entsteht daraus das Gesamtbild.
/// </summary>
internal sealed partial class HiddenDesktop
{
    /// <summary>Speicherbild mit eigenem Zeichenkontext.</summary>
    private sealed class Bitmap : IDisposable
    {
        public IntPtr Dc { get; }
        public IntPtr Bits { get; }
        public int Width { get; }
        public int Height { get; }
        private readonly IntPtr _bitmap, _old;

        public Bitmap(int width, int height)
        {
            var header = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            if (Dc == IntPtr.Zero) throw new Win32Exception();
            _bitmap = Native.CreateDIBSection(Dc, ref header, 0, out var bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero) { var error = new Win32Exception(); Native.DeleteDC(Dc); throw error; }
            _old = Native.SelectObject(Dc, _bitmap);
            (Bits, Width, Height) = (bits, width, height);
        }

        public unsafe Span<byte> Pixels => new((void*)Bits, Width * Height * 4);

        public void Dispose()
        {
            Native.SelectObject(Dc, _old);
            Native.DeleteDC(Dc);
            Native.DeleteObject(_bitmap);
        }
    }

    private sealed class Surface(Bitmap image) : IDisposable
    {
        public Bitmap Image { get; } = image;
        public bool Blank { get; set; }
        /// <summary>Welche Art zu zeichnen bei diesem Fenster ein Bild liefert.</summary>
        public uint? Mode { get; set; }
        public long NextRedraw { get; set; }
        public void Dispose() => Image.Dispose();
    }

    /// <summary>Öfter als so zeichnen sich die Fenster nicht neu, sonst kostet es am Gerät unnötig Rechenzeit.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(80);

    private readonly Dictionary<IntPtr, Surface> _surfaces = [];
    private readonly Stopwatch _sinceCapture = Stopwatch.StartNew();
    private Bitmap? _backdrop, _screen;
    private byte[] _buffer = [];

    public bool DrawCursor { get; set; }

    public ScreenFrame Capture()
    {
        var w = GetSystem(SM_CXSCREEN, 1024);
        var h = GetSystem(SM_CYSCREEN, 768);
        if (_screen is null || _screen.Width != w || _screen.Height != h)
        {
            _screen?.Dispose();
            _backdrop?.Dispose();
            _screen = new Bitmap(w, h);
            _backdrop = new Bitmap(w, h);
            Backdrop.Paint(_backdrop.Pixels, w, h);
            _buffer = new byte[w * h * 4];
        }
        else if (_sinceCapture.Elapsed < MinInterval) return new ScreenFrame(_buffer, w, h, w * 4);
        _sinceCapture.Restart();

        Native.BitBlt(_screen.Dc, 0, 0, w, h, _backdrop!.Dc, 0, 0, Native.SRCCOPY);
        var windows = TopLevel();
        for (var i = windows.Count - 1; i >= 0; i--) Paint(windows[i], w, h);
        foreach (var gone in _surfaces.Keys.Except(windows).ToList())
        {
            _surfaces[gone].Dispose();
            _surfaces.Remove(gone);
        }
        Native.GdiFlush();
        Marshal.Copy(_screen.Bits, _buffer, 0, _buffer.Length);
        return new ScreenFrame(_buffer, w, h, w * 4);
    }

    private static int GetSystem(int index, int fallback) => Native.GetSystemMetrics(index) is > 0 and < ushort.MaxValue and var n ? n : fallback;

    private void Paint(IntPtr hwnd, int screenWidth, int screenHeight)
    {
        if (!Shown(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var outer) || outer.Width <= 0 || outer.Height <= 0 || outer.Width > 16384 || outer.Height > 16384) return;
        if (outer.Left >= screenWidth || outer.Top >= screenHeight || outer.Right <= 0 || outer.Bottom <= 0)
        {
            // Auf einem zweiten Bildschirm aufgegangen: hereinholen, sonst wäre es hier nie zu sehen.
            if (Title(hwnd).Length > 0 && hwnd != _drag?.Window) SetWindowPos(hwnd, IntPtr.Zero, 60, 60, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            return;
        }
        if (!_surfaces.TryGetValue(hwnd, out var surface) || surface.Image.Width != outer.Width || surface.Image.Height != outer.Height)
        {
            var mode = surface?.Mode;
            surface?.Dispose();
            _surfaces[hwnd] = surface = new Surface(new Bitmap(outer.Width, outer.Height)) { Mode = mode, Blank = surface?.Blank ?? false };
            RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_FRAME);
        }
        // Hängt das Programm, bleibt sein letztes Bild stehen.
        if (Responds(hwnd)) Draw(hwnd, surface);
        var visible = VisibleFrame(hwnd, outer);
        if (surface.Blank) { FillPlaceholder(_screen!, visible); return; }
        Native.BitBlt(_screen!.Dc, visible.Left, visible.Top, visible.Width, visible.Height, surface.Image.Dc, visible.Left - outer.Left, visible.Top - outer.Top, Native.SRCCOPY);
    }

    /// <summary>Fenster ohne Bild: eine graue Fläche mit Rand statt eines schwarzen Lochs. Den Grund zeigt die Fensterleiste im Browser.</summary>
    private static void FillPlaceholder(Bitmap screen, RECT area)
    {
        Native.GdiFlush();
        var pixels = MemoryMarshal.Cast<byte, uint>(screen.Pixels);
        int left = Math.Max(0, area.Left), right = Math.Min(screen.Width, area.Right);
        for (var y = Math.Max(0, area.Top); y < Math.Min(screen.Height, area.Bottom) && left < right; y++)
        {
            var row = pixels.Slice(y * screen.Width + left, right - left);
            row.Fill(y == area.Top || y == area.Bottom - 1 ? 0xFF55636Eu : 0xFF262F36u);
            row[0] = row[^1] = 0xFF55636Eu;
        }
    }

    private static void Draw(IntPtr hwnd, Surface surface)
    {
        if (surface.Mode is { } known)
        {
            PrintWindow(hwnd, surface.Image.Dc, known);
            Native.GdiFlush();
            if (!Backdrop.IsBlack(surface.Image.Pixels)) { surface.Blank = false; return; }
            surface.Mode = null;
        }
        // Je nach Windows und Programm liefert nur eine der beiden Arten ein Bild.
        foreach (var mode in (ReadOnlySpan<uint>)[PW_RENDERFULLCONTENT, 0])
        {
            if (!PrintWindow(hwnd, surface.Image.Dc, mode)) continue;
            Native.GdiFlush();
            if (Backdrop.IsBlack(surface.Image.Pixels)) continue;
            (surface.Mode, surface.Blank) = (mode, false);
            return;
        }
        surface.Blank = true;
        if (Environment.TickCount64 < surface.NextRedraw) return;
        surface.NextRedraw = Environment.TickCount64 + 2000;
        RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_FRAME);
    }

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

    private void ReleaseSurfaces()
    {
        foreach (var surface in _surfaces.Values) surface.Dispose();
        _surfaces.Clear();
        _screen?.Dispose();
        _backdrop?.Dispose();
        _screen = _backdrop = null;
    }
}
