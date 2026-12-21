using System.Buffers.Binary;
using Bastion.Shared.Contracts;
using SkiaSharp;

namespace Bastion.Agent.Remote;

/// <summary>Rechteck in Bildschirmpixeln.</summary>
public readonly record struct TileRect(int X, int Y, int Width, int Height);

/// <summary>
/// Erkennt geänderte Bereiche gegenüber dem zuletzt gesendeten Bild (Kacheln zu 64×64 Pixeln),
/// fasst sie zu Rechtecken zusammen und kodiert sie als JPEG.
/// </summary>
public sealed class FrameEncoder
{
    private const int Tile = RemoteDesktopProtocol.TileSize;

    /// <summary>Ab diesem Anteil geänderter Kacheln wird ein einziges Gesamtbild gesendet.</summary>
    private const double FullFrameThreshold = 0.5;

    private byte[] _previous = [];
    private int _width, _height;

    public int Quality { get; set; } = 60;

    /// <summary>Vergisst das letzte Bild, das nächste wird vollständig gesendet.</summary>
    public void Reset() => _width = _height = 0;

    /// <summary>Liefert die geänderten Rechtecke und merkt sich ihren neuen Inhalt.</summary>
    public List<TileRect> Diff(ScreenFrame frame)
    {
        var full = frame.Width != _width || frame.Height != _height;
        if (full)
        {
            _width = frame.Width;
            _height = frame.Height;
            _previous = new byte[frame.Width * frame.Height * 4];
        }

        var cols = (frame.Width + Tile - 1) / Tile;
        var rows = (frame.Height + Tile - 1) / Tile;
        var dirty = new bool[rows, cols];
        var dirtyCount = 0;
        var rowBytes = frame.Width * 4;

        for (var ty = 0; ty < rows; ty++)
        for (var tx = 0; tx < cols; tx++)
        {
            if (!full && !TileChanged(frame, tx, ty, rowBytes)) continue;
            dirty[ty, tx] = true;
            dirtyCount++;
            CopyTile(frame, tx, ty, rowBytes);
        }

        if (dirtyCount == 0) return [];
        if (full || dirtyCount >= rows * cols * FullFrameThreshold)
            return [new TileRect(0, 0, frame.Width, frame.Height)];
        return Merge(dirty, rows, cols, frame.Width, frame.Height);
    }

    private bool TileChanged(ScreenFrame f, int tx, int ty, int rowBytes)
    {
        var x0 = tx * Tile * 4;
        var len = Math.Min(Tile, f.Width - tx * Tile) * 4;
        var yEnd = Math.Min(f.Height, (ty + 1) * Tile);
        for (var y = ty * Tile; y < yEnd; y++)
        {
            var cur = f.Pixels.AsSpan(y * f.Stride + x0, len);
            var prev = _previous.AsSpan(y * rowBytes + x0, len);
            if (!cur.SequenceEqual(prev)) return true;
        }
        return false;
    }

    private void CopyTile(ScreenFrame f, int tx, int ty, int rowBytes)
    {
        var x0 = tx * Tile * 4;
        var len = Math.Min(Tile, f.Width - tx * Tile) * 4;
        var yEnd = Math.Min(f.Height, (ty + 1) * Tile);
        for (var y = ty * Tile; y < yEnd; y++)
            f.Pixels.AsSpan(y * f.Stride + x0, len).CopyTo(_previous.AsSpan(y * rowBytes + x0, len));
    }

    /// <summary>Waagerecht benachbarte Kacheln je Zeile verbinden, dann gleich breite Streifen untereinander.</summary>
    internal static List<TileRect> Merge(bool[,] dirty, int rows, int cols, int width, int height)
    {
        var spans = new List<(int Row, int C0, int C1)>();
        for (var ty = 0; ty < rows; ty++)
        {
            var tx = 0;
            while (tx < cols)
            {
                if (!dirty[ty, tx]) { tx++; continue; }
                var start = tx;
                while (tx < cols && dirty[ty, tx]) tx++;
                spans.Add((ty, start, tx));
            }
        }

        var result = new List<TileRect>();
        var used = new bool[spans.Count];
        for (var i = 0; i < spans.Count; i++)
        {
            if (used[i]) continue;
            var (row, c0, c1) = spans[i];
            var lastRow = row;
            for (var j = i + 1; j < spans.Count && spans[j].Row <= lastRow + 1; j++)
            {
                if (!used[j] && spans[j].Row == lastRow + 1 && spans[j].C0 == c0 && spans[j].C1 == c1)
                {
                    used[j] = true;
                    lastRow++;
                }
            }
            var x = c0 * Tile;
            var y = row * Tile;
            result.Add(new TileRect(x, y, Math.Min(width, c1 * Tile) - x, Math.Min(height, (lastRow + 1) * Tile) - y));
        }
        return result;
    }

    /// <summary>Baut die Frame-Nachricht (Typ 0x02) mit JPEG-kodierten Rechtecken.</summary>
    public unsafe byte[] EncodeMessage(ScreenFrame frame, IReadOnlyList<TileRect> rects)
    {
        var encoded = new List<(TileRect Rect, byte[] Data)>(rects.Count);
        fixed (byte* basePtr = frame.Pixels)
        {
            var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var pixmap = new SKPixmap(info, (IntPtr)basePtr, frame.Stride);
            var options = new SKJpegEncoderOptions(Math.Clamp(Quality, 10, 95), SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore);
            foreach (var r in rects)
            {
                using var sub = pixmap.ExtractSubset(new SKRectI(r.X, r.Y, r.X + r.Width, r.Y + r.Height))
                                ?? throw new InvalidOperationException("Bildausschnitt ungültig.");
                using var data = sub.Encode(options) ?? throw new InvalidOperationException("JPEG-Kodierung fehlgeschlagen.");
                encoded.Add((r, data.ToArray()));
            }
        }

        var size = 3 + encoded.Sum(e => 12 + e.Data.Length);
        var msg = new byte[size];
        msg[0] = RemoteDesktopProtocol.Frame;
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(1), (ushort)encoded.Count);
        var off = 3;
        foreach (var (r, data) in encoded)
        {
            var s = msg.AsSpan(off);
            BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)r.X);
            BinaryPrimitives.WriteUInt16LittleEndian(s[2..], (ushort)r.Y);
            BinaryPrimitives.WriteUInt16LittleEndian(s[4..], (ushort)r.Width);
            BinaryPrimitives.WriteUInt16LittleEndian(s[6..], (ushort)r.Height);
            BinaryPrimitives.WriteUInt32LittleEndian(s[8..], (uint)data.Length);
            data.CopyTo(s[12..]);
            off += 12 + data.Length;
        }
        return msg;
    }

    public static byte[] ScreenInfoMessage(int width, int height)
    {
        var msg = new byte[5];
        msg[0] = RemoteDesktopProtocol.ScreenInfo;
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(1), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(3), (ushort)height);
        return msg;
    }

    public static byte[] StatusMessage(string text)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var msg = new byte[1 + bytes.Length];
        msg[0] = RemoteDesktopProtocol.Status;
        bytes.CopyTo(msg, 1);
        return msg;
    }
}
