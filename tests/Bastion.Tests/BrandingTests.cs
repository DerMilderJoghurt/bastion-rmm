using System.Text;
using Bastion.Server.Branding;

namespace Bastion.Tests;

/// <summary>Branding (0.70.3): lesbare Farben und nur harmlose Bilder.</summary>
public class BrandingTests
{
    [Theory]
    [InlineData("#4c7dff")]
    [InlineData("#ffd600")]
    [InlineData("#000000")]
    [InlineData("#ffffff")]
    [InlineData("#101010")]
    [InlineData("#e2001a")]
    [InlineData("#7f7f7f")]
    [InlineData("#00ff00")]
    public void Every_color_stays_readable(string color)
    {
        BrandPalette dark = BrandColors.Dark(color), light = BrandColors.Light(color);
        Assert.True(BrandColors.Contrast(dark.Text, "#141a1e") >= 4.5);
        Assert.True(BrandColors.Contrast(light.Text, "#ffffff") >= 4.5);
        Assert.True(BrandColors.Contrast(dark.On, dark.Base) >= 4.5, $"{dark.On} auf {dark.Base}");
        Assert.True(BrandColors.Contrast(light.On, light.Base) >= 4.5);
        Assert.True(BrandColors.Contrast(dark.Base, "#141a1e") >= 3, dark.Base);
    }

    /// <summary>Hintergrund (0.96.0): Karten, Linien und Schrift passen sich an, jede Farbe bleibt lesbar.</summary>
    [Theory]
    [InlineData("#000000")]
    [InlineData("#ffffff")]
    [InlineData("#101c33")]
    [InlineData("#ffd600")]
    [InlineData("#7f7f7f")]
    [InlineData("#e2001a")]
    [InlineData("#eaf2ff")]
    [InlineData("#00ff00")]
    public void Every_background_stays_readable(string color)
    {
        BrandSurface dark = BrandColors.DarkSurface(color)!, light = BrandColors.LightSurface(color)!;
        foreach (var (s, bad, least) in new[] { (dark, "#f87171", 4.4), (light, "#dc2626", 3.5) })
        {
            Assert.All(new[] { s.App, s.Panel, s.Card, s.Elevated }, ground =>
            {
                Assert.True(BrandColors.Contrast(s.Ink, ground) >= 7, $"Schrift auf {ground}");
                Assert.True(BrandColors.Contrast(s.Muted, ground) >= 4.4, $"{s.Muted} auf {ground}");
            });
            Assert.True(BrandColors.Contrast(bad, s.Card) >= least, $"{bad} auf {s.Card}");
            Assert.NotEqual(s.Line, s.Card);
        }
        foreach (var accent in new[] { "", "#4c7dff", "#ffd600", "#101010" })
        {
            Assert.True(BrandColors.Contrast(BrandColors.Dark(accent, dark).Text, dark.Card) >= 4.4);
            Assert.True(BrandColors.Contrast(BrandColors.Light(accent, light).Text, light.App) >= 4.4);
            Assert.True(BrandColors.Contrast(BrandColors.Light(accent, light).On, BrandColors.Light(accent, light).Base) >= 3.7);
        }
    }

    [Fact]
    public void A_fitting_background_is_taken_as_it_is()
    {
        Assert.Equal("#101c33", BrandColors.DarkSurface("#101c33")!.App);
        Assert.Equal("#eaf2ff", BrandColors.LightSurface("#eaf2ff")!.App);
        Assert.Null(BrandColors.DarkSurface(""));
        Assert.Equal("", BrandColors.Css(true, "", ""));
        Assert.DoesNotContain("--app", BrandColors.Css(true, "#4c7dff", ""));
        Assert.Contains("--app:#101c33;", BrandColors.Css(true, "", "#101c33"));
        Assert.Equal(("#101c33", ""), new BrandTexts(BackDark: "#101C33", BackLight: "blau").Clean() is var t ? (t.BackDark, t.BackLight) : default);
    }

    [Fact]
    public void Texts_are_cleaned()
    {
        var texts = new BrandTexts(" Beispiel\n IT\u0000 ", new string('x', 100), "rot;}", Opacity: 5).Clean();
        Assert.Equal(("Beispiel IT", 60, "", 40), (texts.Name, texts.Subtitle.Length, texts.Color, texts.Opacity));
        Assert.Equal("#4c7dff", new BrandTexts(Color: "#4C7DFF").Clean().Color);
    }

    [Fact]
    public void Contact_is_cleaned_and_only_safe_links_stay()
    {
        var t = new BrandTexts(Company: " Beispiel\nIT ", Address: " Musterstraße 1 \r\n\r\n12345 Musterstadt\0", Email: " support@beispiel.example ", Phone: "+49 (30) 5550-100", Website: "www.beispiel.example/hilfe").Clean();
        Assert.Equal(("Beispiel IT", "Musterstraße 1\n12345 Musterstadt", "support@beispiel.example"), (t.Company, t.Address, t.Email));
        Assert.Equal(("https://www.beispiel.example/hilfe", "www.beispiel.example/hilfe", "+49305550100"), (t.Website, t.WebsiteLabel, t.PhoneLink));
        Assert.True(t.HasContact);
        Assert.False(new BrandTexts(Name: "Beispiel").Clean().HasContact);
        Assert.Equal(BrandTexts.AddressLines, new BrandTexts(Address: string.Join('\n', Enumerable.Range(1, 9))).Clean().Address.Split('\n').Length);
        // Ältere Einstellungen kennen den Kontakt nicht.
        Assert.Equal("", System.Text.Json.JsonSerializer.Deserialize<BrandTexts>("{\"Name\":\"Beispiel\"}")!.Clean().Email);
    }

    [Theory]
    [InlineData("support@beispiel.example", "http://beispiel.example", true)]
    [InlineData("", "", true)]
    [InlineData("support", "", false)]
    [InlineData("a@b.example?bcc=c@d.example", "", false)]
    [InlineData("", "javascript:alert(1)", false)]
    [InlineData("", "javascript://beispiel.example/%0aalert(1)", false)]
    [InlineData("", "https://name:geheim@beispiel.example", false)]
    [InlineData("", "beispiel", false)]
    public void Wrong_contact_details_are_refused_with_a_reason(string email, string website, bool ok)
    {
        Assert.Equal(ok, BrandTexts.ContactError(email, website) is null);
        if (!ok) Assert.Equal(("", ""), new BrandTexts(Email: email, Website: website).Clean() is var t ? (t.Email, t.Website) : default);
    }

    private static byte[] Svg(string inner, string attributes = "") => Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" {attributes}>{inner}</svg>");

    [Theory]
    [InlineData("<circle r=\"5\" fill=\"url(#a)\"/><use xlink:href=\"#a\"/>", true)]
    [InlineData("<image href=\"data:image/png;base64,AAAA\"/>", true)]
    [InlineData("<style>.a{fill:red}</style>", true)]
    [InlineData("<script>alert(1)</script>", false)]
    [InlineData("<circle onclick=\"alert(1)\"/>", false)]
    [InlineData("<a xlink:href=\"javascript:alert(1)\"/>", false)]
    [InlineData("<image href=\"https://example.com/a.png\"/>", false)]
    [InlineData("<use href=\"data:text/html,x\"/>", false)]
    [InlineData("<style>@import 'https://example.com/a.css'</style>", false)]
    [InlineData("<rect style=\"fill:url( 'https://example.com/a')\"/>", false)]
    [InlineData("<foreignObject><p/></foreignObject>", false)]
    [InlineData("<g>", false)]
    public void Svg_only_without_scripts_and_outside_links(string inner, bool ok)
    {
        var (type, error) = BrandImages.Check(BrandImages.LogoDark, Svg(inner));
        Assert.Equal(ok, type == "image/svg+xml");
        Assert.Equal(ok, error is null);
    }

    private static byte[] Png(int width, int height)
    {
        byte[] data = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, (byte)(width >> 8), (byte)width, 0, 0, (byte)(height >> 8), (byte)height, 8, 6, 0, 0, 0];
        return data;
    }

    [Fact]
    public void Taskbar_icon_is_a_square_png()
    {
        Assert.Equal("image/png", BrandImages.Check(BrandImages.TrayDark, Png(256, 256)).Type);
        Assert.Contains("nicht quadratisch", BrandImages.Check(BrandImages.TrayDark, Png(256, 200)).Error);
        Assert.NotNull(BrandImages.Check(BrandImages.TrayDark, Png(2048, 2048)).Error);
        Assert.NotNull(BrandImages.Check(BrandImages.TrayDark, Svg("")).Error);
        Assert.NotNull(BrandImages.Check(BrandImages.Login, Svg("")).Error);
        Assert.NotNull(BrandImages.Check(BrandImages.LogoLight, "GIF89a und mehr"u8.ToArray()).Error);
        Assert.NotNull(BrandImages.Check(BrandImages.LogoLight, [.. Png(9, 9), .. new byte[BrandImages.MaxLogo]]).Error);
    }

    [Fact]
    public void Without_branding_nothing_changes()
    {
        var brand = new BrandSettings();
        Assert.Equal(("Bastion RMM", "Konsole", "", "/img/logo.svg", "#0d9488"), (brand.Name, brand.Subtitle, brand.Css, brand.Logo(true), brand.ThemeColor));
        Assert.Contains("icon-maskable-512.png", brand.Manifest());
        Assert.Null(brand.Tray(true));
    }
}
