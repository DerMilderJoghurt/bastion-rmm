using System.Globalization;

namespace Bastion.Server.Branding;

/// <summary>Akzentfarben eines Farbschemas, aus der einen Farbe des Brandings abgeleitet.</summary>
/// <param name="Base">Flächen: Knöpfe, Schalter, Markierungen.</param>
/// <param name="Text">Verweise und Schrift in der Akzentfarbe.</param>
/// <param name="Soft">Zarter Hintergrund.</param>
/// <param name="On">Schrift auf <paramref name="Base"/>.</param>
public sealed record BrandPalette(string Base, string Text, string Soft, string On)
{
    public string Css => $"--brand:{Base};--brand-hi:{Text};--brand-soft:{Soft};--on-brand:{On}";
}

/// <summary>
/// Leitet aus einer Farbe die Werte für das dunkle und das helle Schema ab (ab 0.70.3). Schrift hat immer mindestens 4,5:1 Kontrast,
/// Flächen heben sich mit mindestens 3:1 vom Hintergrund ab.
/// </summary>
public static class BrandColors
{
    private readonly record struct Rgb(double R, double G, double B)
    {
        public static readonly Rgb White = new(255, 255, 255), Black = new(0, 0, 0);
        private static double Channel(double v) => (v /= 255) <= .03928 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
        public double Luminance => .2126 * Channel(R) + .7152 * Channel(G) + .0722 * Channel(B);
        public Rgb Mix(Rgb to, double part) => new(Math.Round(R + (to.R - R) * part), Math.Round(G + (to.G - G) * part), Math.Round(B + (to.B - B) * part));
        public override string ToString() => $"#{(int)R:x2}{(int)G:x2}{(int)B:x2}";
    }

    private static readonly Rgb DarkCard = Parse("#141a1e"), LightCard = Rgb.White, Ink = Parse("#061a18");

    private static Rgb Parse(string hex)
    {
        static int At(string s, int i) => int.Parse(s.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new(At(hex, 1), At(hex, 3), At(hex, 5));
    }

    private static double Contrast(Rgb a, Rgb b)
    {
        double x = a.Luminance, y = b.Luminance;
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    public static double Contrast(string a, string b) => Contrast(Parse(a), Parse(b));

    /// <summary>Schiebt die Farbe so weit in eine Richtung, bis der Kontrast reicht.</summary>
    private static Rgb Until(Rgb color, Rgb toward, Rgb against, double contrast)
    {
        var result = color;
        for (var i = 1; i <= 50 && Contrast(result, against) < contrast; i++) result = color.Mix(toward, i / 50d);
        return result;
    }

    private static string Soft(Rgb c, string alpha) => $"rgba({(int)c.R},{(int)c.G},{(int)c.B},{alpha})";

    /// <param name="color">#rrggbb, leer = die Farben von Bastion aus site.css.</param>
    public static BrandPalette Dark(string color)
    {
        if (color.Length == 0) return new("#14b8a6", "#2dd4bf", "rgba(20,184,166,.14)", "#042f2b");
        var c = Until(Parse(color), Rgb.White, DarkCard, 3);
        // Kräftige Farben behalten weiße Schrift und werden dafür etwas dunkler, helle bekommen dunkle Schrift.
        var white = Contrast(Rgb.White, c) >= 3;
        if (white) c = Until(c, Rgb.Black, Rgb.White, 4.5);
        return new(c.ToString(), Until(c.Mix(Rgb.White, .2), Rgb.White, DarkCard, 5).ToString(), Soft(c, ".16"), (white ? Rgb.White : Ink).ToString());
    }

    /// <inheritdoc cref="Dark"/>
    public static BrandPalette Light(string color)
    {
        if (color.Length == 0) return new("#0d9488", "#0f766e", "rgba(13,148,136,.1)", "#ffffff");
        var c = Until(Parse(color), Rgb.Black, LightCard, 4.6);
        return new(c.ToString(), Until(c.Mix(Rgb.Black, .12), Rgb.Black, LightCard, 5.5).ToString(), Soft(c, ".1"), "#ffffff");
    }
}
