namespace Bastion.Agent.Remote.Background;

/// <summary>Hintergrund der verborgenen Arbeitsfläche in den Farben von Bastion, ohne Bilddatei.</summary>
internal static class Backdrop
{
    public static void Paint(Span<byte> pixels, int width, int height)
    {
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            double u = (double)x / width, v = (double)y / height;
            // Dunkler Verlauf, dazu zwei Lichter: unten rechts kräftig, oben links zurückhaltend.
            var glow = Falloff(u - 0.82, (v - 1.05) * 0.9, 0.62);
            var soft = Falloff(u - 0.06, (v + 0.1) * 0.9, 0.55) * 0.6;
            var i = (y * width + x) * 4;
            pixels[i] = Mix(26, 148, glow, 94, soft);
            pixels[i + 1] = Mix(21, 163, glow, 78, soft);
            pixels[i + 2] = Mix(10, 23, glow, 19, soft);
            pixels[i + 3] = 255;
        }
    }

    private static double Falloff(double dx, double dy, double radius)
    {
        var d = Math.Sqrt(dx * dx + dy * dy) / radius;
        return d >= 1 ? 0 : (1 - d) * (1 - d);
    }

    private static byte Mix(double from, double a, double amountA, double b, double amountB)
        => (byte)Math.Clamp(from + (a - from) * amountA + (b - from) * amountB, 0, 255);

    /// <summary>Hat ein Fenster nichts gezeichnet? Ein schwarzes Konsolenfenster hat immerhin eine Titelleiste und Text.</summary>
    public static bool IsBlack(ReadOnlySpan<byte> pixels)
    {
        var values = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels);
        // Der vierte Wert (Deckkraft) ist je nach Programm 0 oder 255 und sagt nichts.
        foreach (var value in values) if ((value & 0x00FFFFFF) != 0) return false;
        return true;
    }
}
