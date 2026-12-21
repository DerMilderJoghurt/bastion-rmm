using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Bildaufnahme per GDI über alle Monitore (virtueller Bildschirm), inklusive Mauszeiger.
/// GDI funktioniert auch auf dem Anmelde- und UAC-Desktop. Später folgt DXGI Desktop Duplication für mehr Tempo.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScreenCapture : IScreenCapture
{
    private readonly WindowsDesktop _desktop = new();
    private IntPtr _memDc, _bitmap, _oldBitmap, _bits;
    private int _width, _height;
    private byte[] _buffer = [];

    public bool SyncDesktop()
    {
        if (!_desktop.Sync()) return false;
        Release(); // GDI-Objekte für den neuen Desktop neu anlegen
        return true;
    }

    public ScreenFrame Capture()
    {
        var x = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
        var y = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        var w = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
        var h = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
            throw new InvalidOperationException("Kein Bildschirm gefunden.");
        w = Math.Min(w, ushort.MaxValue);
        h = Math.Min(h, ushort.MaxValue);
        if (w != _width || h != _height || _memDc == IntPtr.Zero)
            Allocate(w, h);

        var screen = Native.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero)
            throw new InvalidOperationException("Bildschirm ist gerade nicht zugänglich.");
        try
        {
            if (!Native.BitBlt(_memDc, 0, 0, w, h, screen, x, y, Native.SRCCOPY | Native.CAPTUREBLT))
            {
                // Meist hat Windows gerade den Desktop gewechselt (Strg+Alt+Entf, Sperre, UAC):
                // beim nächsten Durchlauf den Eingabedesktop neu öffnen und GDI neu anlegen.
                var error = new Win32Exception();
                _desktop.Invalidate();
                throw error;
            }
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
        if (DrawCursor) PaintCursor(x, y);
        Native.GdiFlush();
        Marshal.Copy(_bits, _buffer, 0, _buffer.Length);
        return new ScreenFrame(_buffer, w, h, w * 4);
    }

    public bool DrawCursor { get; set; } = true;

    private void PaintCursor(int originX, int originY)
    {
        var info = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref info) || (info.flags & Native.CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero)
            return;
        var hotX = 0;
        var hotY = 0;
        if (Native.GetIconInfo(info.hCursor, out var icon))
        {
            hotX = icon.xHotspot;
            hotY = icon.yHotspot;
            if (icon.hbmMask != IntPtr.Zero) Native.DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) Native.DeleteObject(icon.hbmColor);
        }
        Native.DrawIconEx(_memDc, info.ptScreenPos.X - originX - hotX, info.ptScreenPos.Y - originY - hotY,
            info.hCursor, 0, 0, 0, IntPtr.Zero, Native.DI_NORMAL);
    }

    private void Allocate(int w, int h)
    {
        Release();
        var header = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // negativ = Zeilen von oben nach unten
            biPlanes = 1,
            biBitCount = 32,
        };
        _memDc = Native.CreateCompatibleDC(IntPtr.Zero);
        if (_memDc == IntPtr.Zero) throw new Win32Exception();
        _bitmap = Native.CreateDIBSection(_memDc, ref header, 0, out _bits, IntPtr.Zero, 0);
        if (_bitmap == IntPtr.Zero) throw new Win32Exception();
        _oldBitmap = Native.SelectObject(_memDc, _bitmap);
        _width = w;
        _height = h;
        _buffer = new byte[w * h * 4];
    }

    private void Release()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) Native.SelectObject(_memDc, _oldBitmap);
            Native.DeleteDC(_memDc);
        }
        if (_bitmap != IntPtr.Zero) Native.DeleteObject(_bitmap);
        _memDc = _bitmap = _oldBitmap = _bits = IntPtr.Zero;
        _width = _height = 0;
    }

    public void Dispose()
    {
        Release();
        _desktop.Dispose();
    }
}
