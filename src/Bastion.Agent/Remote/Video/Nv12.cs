namespace Bastion.Agent.Remote.Video;

/// <summary>
/// BGRA → NV12 (BT.601, eingeschränkter Wertebereich). Zielgröße darf größer sein als die Quelle
/// (gerade Kantenlängen für Encoder): Randpixel werden dann wiederholt.
/// </summary>
public static class Nv12
{
    public static int Size(int width, int height) => width * height * 3 / 2;

    public static unsafe void FromBgra(ScreenFrame src, byte[] dst, int width, int height)
    {
        if (dst.Length < Size(width, height)) throw new ArgumentException("Zielpuffer zu klein.", nameof(dst));
        fixed (byte* p = dst) FromBgra(src, p, width, height, width);
    }

    public static unsafe void FromBgra(ScreenFrame src, byte* dst, int width, int height, int dstStride)
    {
        fixed (byte* s = src.Pixels)
        {
            var maxX = src.Width - 1;
            var maxY = src.Height - 1;
            for (var y = 0; y < height; y++)
            {
                var row = s + Math.Min(y, maxY) * src.Stride;
                var yRow = dst + y * dstStride;
                for (var x = 0; x < width; x++)
                {
                    var p = row + Math.Min(x, maxX) * 4;
                    yRow[x] = (byte)(((66 * p[2] + 129 * p[1] + 25 * p[0] + 128) >> 8) + 16);
                }
            }

            var uv = dst + height * dstStride;
            for (var y = 0; y < height / 2; y++)
            {
                var r0 = s + Math.Min(2 * y, maxY) * src.Stride;
                var r1 = s + Math.Min(2 * y + 1, maxY) * src.Stride;
                var uvRow = uv + y * dstStride;
                for (var x = 0; x < width / 2; x++)
                {
                    var x0 = Math.Min(2 * x, maxX) * 4;
                    var x1 = Math.Min(2 * x + 1, maxX) * 4;
                    var b = r0[x0] + r0[x1] + r1[x0] + r1[x1];
                    var g = r0[x0 + 1] + r0[x1 + 1] + r1[x0 + 1] + r1[x1 + 1];
                    var r = r0[x0 + 2] + r0[x1 + 2] + r1[x0 + 2] + r1[x1 + 2];
                    uvRow[2 * x] = (byte)(((-38 * r - 74 * g + 112 * b + 512) >> 10) + 128);
                    uvRow[2 * x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 512) >> 10) + 128);
                }
            }
        }
    }
}
