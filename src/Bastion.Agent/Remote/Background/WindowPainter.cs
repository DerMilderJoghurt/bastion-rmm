using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Remote.Windows;
using static Bastion.Agent.Remote.Background.HiddenNative;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Zeichnet ein einzelnes Fenster auf einem eigenen Thread (ab 0.70.1). PrintWindow wartet auf das fremde Programm: Ist es langsam oder hängt
/// es, bleibt nur dieser Thread stehen, Eingaben und die anderen Fenster laufen weiter.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowPainter
{
    /// <summary>Speicherbild mit eigenem Zeichenkontext. Gehört dem Thread, der es anlegt.</summary>
    private sealed class Bitmap : IDisposable
    {
        public IntPtr Dc { get; }
        public int Width { get; }
        public int Height { get; }
        private readonly IntPtr _bits, _bitmap, _old;

        public Bitmap(int width, int height)
        {
            var header = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            if (Dc == IntPtr.Zero) throw new Win32Exception();
            _bitmap = Native.CreateDIBSection(Dc, ref header, 0, out _bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero) { var error = new Win32Exception(); Native.DeleteDC(Dc); throw error; }
            _old = Native.SelectObject(Dc, _bitmap);
            (Width, Height) = (width, height);
        }

        public unsafe Span<byte> Pixels => new((void*)_bits, Width * Height * 4);

        public void Dispose()
        {
            Native.SelectObject(Dc, _old);
            Native.DeleteDC(Dc);
            Native.DeleteObject(_bitmap);
        }
    }

    private readonly IntPtr _hwnd, _desktop;
    private readonly AutoResetEvent _go = new(false), _painted;
    private readonly Lock _gate = new();
    private Bitmap? _image;
    private uint? _mode;
    private long _nextRedraw, _since;
    private byte[] _front = [];
    private int _width, _height;
    private volatile bool _busy, _stopped;

    /// <param name="painted">Wird nach jedem Bild ausgelöst.</param>
    public WindowPainter(IntPtr hwnd, IntPtr desktop, AutoResetEvent painted)
    {
        (_hwnd, _desktop, _painted) = (hwnd, desktop, painted);
        new Thread(Loop, 256 * 1024) { IsBackground = true, Name = "Fensterbild" }.Start();
    }

    /// <summary>Nur vom Thread der Arbeitsfläche benutzt, außer solange <see cref="Busy"/> gilt.</summary>
    public PaintPace Pace { get; } = new();
    public bool Busy => _busy;
    /// <summary>Das Fenster liefert kein Bild.</summary>
    public bool Blank { get; private set; }
    /// <summary>Ändert sich mit jedem neuen Inhalt.</summary>
    public int Version { get; private set; }

    /// <summary>Ein neues Bild anfordern. Nur aufrufen, wenn das letzte fertig ist.</summary>
    public void Request() { _since = Environment.TickCount64; _busy = true; _go.Set(); }

    /// <summary>Das Programm lässt schon länger auf ein Bild warten.</summary>
    public bool Stuck => _busy && Environment.TickCount64 - _since > 500;

    public void Stop() { _stopped = true; _go.Set(); }

    /// <summary>Das letzte fertige Bild. false = es gibt noch keines.</summary>
    public bool Read(Action<byte[], int, int> use)
    {
        lock (_gate)
        {
            if (_width == 0) return false;
            use(_front, _width, _height);
            return true;
        }
    }

    private void Loop()
    {
        try
        {
            if (!Native.SetThreadDesktop(_desktop)) return;
            while (_go.WaitOne() && !_stopped)
            {
                try { Paint(); }
                catch (Win32Exception) { Pace.Failed(Environment.TickCount64); } // kein Speicher für das Bild
                _busy = false;
                _painted.Set();
            }
        }
        catch (ObjectDisposedException) { }
        finally { _image?.Dispose(); }
    }

    private void Paint()
    {
        if (!GetWindowRect(_hwnd, out var rect) || rect.Width is <= 0 or > 16384 || rect.Height is <= 0 or > 16384 || !HiddenDesktop.Responds(_hwnd, 200))
        {
            Pace.Failed(Environment.TickCount64);
            return;
        }
        var start = Stopwatch.GetTimestamp();
        if (_image is null || _image.Width != rect.Width || _image.Height != rect.Height)
        {
            _image?.Dispose();
            _image = null;
            _image = new Bitmap(rect.Width, rect.Height);
            RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_FRAME);
        }
        var blank = !Draw(_image);
        var changed = blank != Blank;
        if (!blank)
        {
            var pixels = _image.Pixels;
            // Lesen darf dieser Thread ohne Sperre, denn nur er schreibt.
            if (_width != _image.Width || _height != _image.Height || !pixels.SequenceEqual(_front))
            {
                lock (_gate)
                {
                    if (_front.Length != pixels.Length) _front = new byte[pixels.Length];
                    pixels.CopyTo(_front);
                    (_width, _height) = (_image.Width, _image.Height);
                }
                changed = true;
            }
        }
        Blank = blank;
        if (changed) Version++;
        Pace.Done(Environment.TickCount64, Stopwatch.GetElapsedTime(start).TotalMilliseconds, changed);
    }

    private bool Draw(Bitmap image)
    {
        if (_mode is { } known)
        {
            PrintWindow(_hwnd, image.Dc, known);
            Native.GdiFlush();
            if (!Backdrop.IsBlack(image.Pixels)) return true;
            _mode = null;
        }
        // Je nach Windows und Programm liefert nur eine der beiden Arten ein Bild.
        foreach (var mode in (ReadOnlySpan<uint>)[PW_RENDERFULLCONTENT, 0])
        {
            if (!PrintWindow(_hwnd, image.Dc, mode)) continue;
            Native.GdiFlush();
            if (Backdrop.IsBlack(image.Pixels)) continue;
            _mode = mode;
            return true;
        }
        if (Environment.TickCount64 < _nextRedraw) return false;
        _nextRedraw = Environment.TickCount64 + 2000;
        RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_FRAME);
        return false;
    }
}
