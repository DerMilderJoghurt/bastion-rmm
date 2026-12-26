using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Mac;

/// <summary>Ein Bildschirm in Punkten, so wie macOS ihn anordnet, und seine Vergrößerung (2 bei Retina).</summary>
internal sealed record MacDisplay(uint Id, CGRect Bounds, double Scale, bool Primary);

/// <summary>Nimmt alle Bildschirme vom Mac auf (ab Agent 0.61.0). Läuft in der Sitzung des Benutzers, der am Mac arbeitet.</summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacScreen : IScreenCapture, IDisplayControl
{
    private const uint Bgra = 6 | 2 << 12; // erstes Byte im Wort ungenutzt, Little Endian: liegt als B, G, R, X im Speicher

    private readonly Stopwatch _checked = Stopwatch.StartNew(), _pointer = Stopwatch.StartNew();
    private readonly Process? _awake;
    private readonly nint _space = MacNative.CGColorSpaceCreateDeviceRGB();
    private List<MacDisplay> _displays = [];
    private byte[] _pixels = [];
    private (nint Image, CGRect Area)? _cursor;

    public MacScreen()
    {
        _displays = Read();
        if (_displays.Count == 0) throw new InvalidOperationException("Am Mac ist gerade kein Bildschirm an.");
        // Weckt den Bildschirm und hält ihn wach, solange die Fernwartung läuft.
        try { _awake = Process.Start("/usr/bin/caffeinate", ["-d", "-u", "-w", Environment.ProcessId.ToString()]); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public bool DrawCursor { get; set; } = true;

    /// <summary>Wo die Maus in der Anordnung von macOS steht, wenn sie im Bild hier ist.</summary>
    public CGPoint ToDesktop(int x, int y)
    {
        var (left, top, scale, _, _) = Layout(_displays);
        return new(left + x / scale, top + y / scale);
    }

    public bool SyncDesktop()
    {
        if (_checked.Elapsed < TimeSpan.FromSeconds(1)) return false;
        _checked.Restart();
        if (!MacNative.OnConsole()) throw new ScreenGoneException();
        var now = Read();
        if (now.Count == 0 || now.SequenceEqual(_displays)) return false;
        _displays = now;
        return true;
    }

    private static List<MacDisplay> Read()
    {
        var ids = stackalloc uint[16];
        if (MacNative.CGGetActiveDisplayList(16, ids, out var count) != 0) return [];
        var main = MacNative.CGMainDisplayID();
        var result = new List<MacDisplay>();
        for (var i = 0; i < count; i++)
        {
            var bounds = MacNative.CGDisplayBounds(ids[i]);
            if (bounds.Width < 1 || bounds.Height < 1) continue;
            var mode = MacNative.CGDisplayCopyDisplayMode(ids[i]);
            var pixels = mode == 0 ? 0 : (double)MacNative.CGDisplayModeGetPixelWidth(mode);
            if (mode != 0) MacNative.CGDisplayModeRelease(mode);
            result.Add(new(ids[i], bounds, Math.Max(1, pixels / bounds.Width), ids[i] == main));
        }
        return result;
    }

    /// <summary>Größe des Gesamtbilds. Die feinste Vergrößerung gilt für alle, außer das Bild würde damit zu groß.</summary>
    internal static (double Left, double Top, double Scale, int Width, int Height) Layout(IReadOnlyList<MacDisplay> displays)
    {
        const double most = 16_000_000;
        double left = displays.Min(d => d.Bounds.X), top = displays.Min(d => d.Bounds.Y);
        double width = displays.Max(d => d.Bounds.X + d.Bounds.Width) - left, height = displays.Max(d => d.Bounds.Y + d.Bounds.Height) - top;
        var scale = displays.Max(d => d.Scale);
        if (width * height * scale * scale > most) scale = 1;
        return (left, top, scale, (int)Math.Round(width * scale), (int)Math.Round(height * scale));
    }

    /// <summary>Fläche im Gesamtbild. CoreGraphics zählt beim Zeichnen von unten.</summary>
    internal static CGRect Place(CGRect area, double left, double top, double scale, int height)
        => new((area.X - left) * scale, height - (area.Y - top + area.Height) * scale, area.Width * scale, area.Height * scale);

    public ScreenFrame Capture()
    {
        var (left, top, scale, width, height) = Layout(_displays);
        var stride = width * 4;
        if (_pixels.Length != stride * height) _pixels = new byte[stride * height];
        var pool = MacNative.objc_autoreleasePoolPush();
        try
        {
            fixed (byte* data = _pixels)
            {
                if (_displays.Count > 1) new Span<byte>(data, _pixels.Length).Clear(); // Lücken zwischen den Bildschirmen
                var context = MacNative.CGBitmapContextCreate(data, (nuint)width, (nuint)height, 8, (nuint)stride, _space, Bgra);
                if (context == 0) throw new InvalidOperationException("macOS gibt keinen Speicher für das Bild her.");
                try
                {
                    foreach (var d in _displays)
                    {
                        var image = MacCapture.Take(d);
                        if (image == 0) throw new InvalidOperationException("macOS liefert kein Bild. Ist die Freigabe für die Bildschirmaufnahme noch da?");
                        MacNative.CGContextDrawImage(context, Place(d.Bounds, left, top, scale, height), image);
                        MacNative.CGImageRelease(image);
                    }
                    if (DrawCursor && Cursor() is { } c) MacNative.CGContextDrawImage(context, Place(c.Area, left, top, scale, height), c.Image);
                    MacNative.CGContextFlush(context);
                }
                finally { MacNative.CGContextRelease(context); }
            }
        }
        finally { MacNative.objc_autoreleasePoolPop(pool); }
        return new ScreenFrame(_pixels, width, height, stride);
    }

    /// <summary>Der Zeiger fehlt im Bild von macOS. Sein Aussehen ändert sich selten, seine Stelle ständig.</summary>
    private (nint Image, CGRect Area)? Cursor()
    {
        if (_cursor is null || _pointer.Elapsed > TimeSpan.FromMilliseconds(150))
        {
            _pointer.Restart();
            Forget();
            var type = MacNative.objc_getClass("NSCursor");
            var cursor = type == 0 ? 0 : MacNative.Send(type, MacNative.Sel("currentSystemCursor"));
            if (cursor == 0 && type != 0) cursor = MacNative.Send(type, MacNative.Sel("arrowCursor"));
            var picture = cursor == 0 ? 0 : MacNative.Send(cursor, MacNative.Sel("image"));
            var image = picture == 0 ? 0 : MacNative.Send(picture, MacNative.Sel("CGImageForProposedRect:context:hints:"), 0, 0, 0);
            if (image == 0) return null;
            var (size, spot) = (MacNative.SendPoint(picture, MacNative.Sel("size")), MacNative.SendPoint(cursor, MacNative.Sel("hotSpot")));
            MacNative.Send(image, MacNative.Sel("retain"));
            _cursor = (image, new CGRect(-spot.X, -spot.Y, size.X, size.Y));
        }
        var e = MacNative.CGEventCreate(0);
        if (e == 0) return null;
        var at = MacNative.CGEventGetLocation(e);
        MacNative.CFRelease(e);
        var area = _cursor.Value.Area;
        return (_cursor.Value.Image, area with { X = at.X + area.X, Y = at.Y + area.Y });
    }

    private void Forget()
    {
        if (_cursor is { } c) MacNative.CGImageRelease(c.Image);
        _cursor = null;
    }

    // ---- Monitore ----
    public IReadOnlyList<RemoteMonitor> Monitors() => Monitors(_displays);

    internal static IReadOnlyList<RemoteMonitor> Monitors(IReadOnlyList<MacDisplay> displays)
    {
        var (left, top, scale, _, _) = Layout(displays);
        return displays.Select((d, i) => new RemoteMonitor(i, $"Bildschirm {i + 1}", (int)Math.Round((d.Bounds.X - left) * scale), (int)Math.Round((d.Bounds.Y - top) * scale),
            (int)Math.Round(d.Bounds.Width * scale), (int)Math.Round(d.Bounds.Height * scale), d.Primary, d.Id.ToString())).ToList();
    }

    public bool CanChangeResolution => false;
    public IReadOnlyList<RemoteDisplayMode> Modes(int monitor) => [];
    public RemoteDisplayMode? CurrentMode(int monitor) => null;
    public bool SetMode(int monitor, RemoteDisplayMode mode) => false;
    public void RestoreModes() { }
    public bool ResolutionChanged => false;

    public void Dispose()
    {
        Forget();
        MacNative.CGColorSpaceRelease(_space);
        try { _awake?.Kill(); } catch (InvalidOperationException) { }
        _awake?.Dispose();
    }
}

/// <summary>Der Bildschirm gehört gerade jemand anderem. Der Dienst startet den Helfer dann beim Richtigen.</summary>
internal sealed class ScreenGoneException : Exception;
