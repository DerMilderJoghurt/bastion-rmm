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

/// <summary>Hintergrund, Karten, Linien und Schrift eines Farbschemas, aus der einen Hintergrundfarbe abgeleitet (ab 0.96.0).</summary>
/// <param name="App">Hintergrund der Seite.</param>
/// <param name="Panel">Seitenleiste und Kopfzeile.</param>
/// <param name="Elevated">Felder, Tabellenköpfe und Zeilen unter der Maus.</param>
public sealed record BrandSurface(string App, string Panel, string Card, string Elevated, string Line, string Ink, string Muted, string Action, string Faint)
{
    public string Css => $"--app:{App};--panel:{Panel};--card:{Card};--elevated:{Elevated};--line:{Line};--ink:{Ink};--muted:{Muted};--action:{Action};--faint:{Faint}";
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

    private static readonly Rgb DarkCard = Parse("#141a1e"), LightCard = Rgb.White, Ink = Parse("#061a18"), DarkBad = Parse("#f87171"), LightBad = Parse("#dc2626");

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

    /// <summary>
    /// Flächen für das dunkle Schema, null ohne eigene Farbe. Eine zu helle Farbe wird so weit abgedunkelt, bis auch rote Meldungen auf Karten lesbar sind.
    /// </summary>
    public static BrandSurface? DarkSurface(string background)
    {
        if (background.Length == 0) return null;
        static Rgb Card(Rgb app) => app.Mix(Rgb.White, .05);
        var chosen = Parse(background);
        var app = chosen;
        for (var i = 1; i <= 50 && Contrast(DarkBad, Card(app)) < 4.5; i++) app = chosen.Mix(Rgb.Black, i / 50d);
        Rgb card = Card(app), elevated = app.Mix(Rgb.White, .09);
        return new(app.ToString(), app.Mix(Rgb.White, .02).ToString(), card.ToString(), elevated.ToString(), app.Mix(Rgb.White, .14).ToString(), "#e6ecee",
            Until(Parse("#94a2a8"), Rgb.White, elevated, 4.5).ToString(), Until(Parse("#c8d2d6"), Rgb.White, elevated, 7).ToString(), Until(Parse("#5f6d73"), Rgb.White, card, 3).ToString());
    }

    /// <summary>Flächen für das helle Schema, null ohne eigene Farbe. Eine zu dunkle Farbe wird aufgehellt.</summary>
    public static BrandSurface? LightSurface(string background)
    {
        if (background.Length == 0) return null;
        var chosen = Parse(background);
        var app = chosen;
        for (var i = 1; i <= 50 && (app.Luminance < LightBad.Luminance || Contrast(LightBad, app) < 3.8); i++) app = chosen.Mix(Rgb.White, i / 50d);
        Rgb card = app.Mix(Rgb.White, .8), elevated = app.Mix(Rgb.Black, .03);
        return new(app.ToString(), card.ToString(), card.ToString(), elevated.ToString(), app.Mix(Rgb.Black, .08).ToString(), "#121a1d",
            Until(Parse("#56656b"), Rgb.Black, elevated, 4.5).ToString(), Until(Parse("#2f3c41"), Rgb.Black, elevated, 7).ToString(), Until(Parse("#8a979c"), Rgb.Black, card, 3).ToString());
    }

    /// <summary>Alle Werte für ein Schema, wie sie in der Seite stehen. Was leer ist, bleibt bei Bastion.</summary>
    public static string Css(bool dark, string color, string background)
    {
        var surface = dark ? DarkSurface(background) : LightSurface(background);
        var parts = new List<string>(2);
        if (surface is not null) parts.Add(surface.Css);
        // Auf einem eigenen Hintergrund muss auch die mitgelieferte Akzentfarbe lesbar bleiben.
        if (color.Length > 0 || surface is not null) parts.Add((dark ? Dark(color, surface) : Light(color, surface)).Css);
        return string.Join(';', parts);
    }

    /// <param name="color">#rrggbb, leer = die Farben von Bastion aus site.css.</param>
    /// <param name="surface">Eigener Hintergrund, null = der von Bastion.</param>
    public static BrandPalette Dark(string color, BrandSurface? surface = null)
    {
        var card = surface is null ? DarkCard : Parse(surface.Elevated);
        if (color.Length == 0) return new("#14b8a6", Until(Parse("#2dd4bf"), Rgb.White, card, 4.5).ToString(), "rgba(20,184,166,.14)", "#042f2b");
        var c = Until(Parse(color), Rgb.White, card, 3);
        // Kräftige Farben behalten weiße Schrift und werden dafür etwas dunkler, helle bekommen dunkle Schrift.
        var white = Contrast(Rgb.White, c) >= 3;
        if (white) c = Until(c, Rgb.Black, Rgb.White, 4.5);
        return new(c.ToString(), Until(c.Mix(Rgb.White, .2), Rgb.White, card, 5).ToString(), Soft(c, ".16"), (white ? Rgb.White : Ink).ToString());
    }

    /// <inheritdoc cref="Dark"/>
    public static BrandPalette Light(string color, BrandSurface? surface = null)
    {
        var card = surface is null ? LightCard : Parse(surface.Elevated);
        if (color.Length == 0) return new("#0d9488", Until(Parse("#0f766e"), Rgb.Black, card, 4.5).ToString(), "rgba(13,148,136,.1)", "#ffffff");
        // Weiße Schrift auf der Farbe und die Farbe auf dem Hintergrund, der dunklere der beiden Gründe entscheidet.
        var c = Until(Until(Parse(color), Rgb.Black, LightCard, 4.6), Rgb.Black, card, 3);
        return new(c.ToString(), Until(c.Mix(Rgb.Black, .12), Rgb.Black, card, surface is null ? 5.5 : 5).ToString(), Soft(c, ".1"), "#ffffff");
    }
}
