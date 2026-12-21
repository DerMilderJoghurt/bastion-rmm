using Bastion.Shared.Contracts;
using SkiaSharp;

namespace Bastion.Agent.Remote;

/// <summary>
/// Schneidet das Bild auf einen Monitor zu und verkleinert es auf Wunsch (geringere Last und Bandbreite).
/// Rechnet Mauskoordinaten aus dem Browser zurück auf den Gesamtbildschirm.
/// </summary>
public sealed class ViewTransform
{
    private byte[] _out = [];

    public int SourceX { get; private set; }
    public int SourceY { get; private set; }
    public int SourceWidth { get; private set; } = 1;
    public int SourceHeight { get; private set; } = 1;
    public int OutputWidth { get; private set; } = 1;
    public int OutputHeight { get; private set; } = 1;
    public int FullWidth { get; private set; } = 1;
    public int FullHeight { get; private set; } = 1;

    public unsafe ScreenFrame Apply(ScreenFrame frame, RemoteMonitor? monitor, int maxHeight)
    {
        var (x, y, w, h) = (0, 0, frame.Width, frame.Height);
        if (monitor is not null)
        {
            x = Math.Clamp(monitor.X, 0, frame.Width - 1);
            y = Math.Clamp(monitor.Y, 0, frame.Height - 1);
            w = Math.Clamp(monitor.Width, 1, frame.Width - x);
            h = Math.Clamp(monitor.Height, 1, frame.Height - y);
        }
        var scale = maxHeight > 0 && h > maxHeight ? (double)maxHeight / h : 1.0;
        var ow = Math.Max(1, (int)Math.Round(w * scale));
        var oh = Math.Max(1, (int)Math.Round(h * scale));
        (SourceX, SourceY, SourceWidth, SourceHeight, OutputWidth, OutputHeight) = (x, y, w, h, ow, oh);
        (FullWidth, FullHeight) = (frame.Width, frame.Height);

        if (x == 0 && y == 0 && w == frame.Width && h == frame.Height && ow == w && oh == h)
            return frame;

        var stride = ow * 4;
        if (_out.Length != stride * oh) _out = new byte[stride * oh];
        if (ow == w && oh == h)
        {
            // Nur zuschneiden.
            for (var row = 0; row < h; row++)
                frame.Pixels.AsSpan((y + row) * frame.Stride + x * 4, w * 4).CopyTo(_out.AsSpan(row * stride));
            return new ScreenFrame(_out, ow, oh, stride);
        }

        fixed (byte* src = frame.Pixels)
        fixed (byte* dst = _out)
        {
            var srcInfo = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var srcPixmap = new SKPixmap(srcInfo, (IntPtr)src, frame.Stride);
            using var region = srcPixmap.ExtractSubset(new SKRectI(x, y, x + w, y + h))
                               ?? throw new InvalidOperationException("Bildausschnitt ungültig.");
            using var dstPixmap = new SKPixmap(new SKImageInfo(ow, oh, SKColorType.Bgra8888, SKAlphaType.Opaque), (IntPtr)dst, stride);
            if (!region.ScalePixels(dstPixmap, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)))
                throw new InvalidOperationException("Verkleinern fehlgeschlagen.");
        }
        return new ScreenFrame(_out, ow, oh, stride);
    }

    /// <summary>
    /// Koordinate im übertragenen Bild → Koordinate im Gesamtbild. Werte außerhalb des Bildes (Ziehen über den Rand
    /// eines einzelnen Monitors hinaus) landen auf dem Nachbarmonitor, begrenzt auf den Gesamtbildschirm.
    /// </summary>
    public (int X, int Y) ToSource(int x, int y)
        => (Math.Clamp(SourceX + (int)Math.Round(x * (double)SourceWidth / OutputWidth), 0, Math.Max(FullWidth, SourceX + SourceWidth) - 1),
            Math.Clamp(SourceY + (int)Math.Round(y * (double)SourceHeight / OutputHeight), 0, Math.Max(FullHeight, SourceY + SourceHeight) - 1));
}
