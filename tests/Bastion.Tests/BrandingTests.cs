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

    [Fact]
    public void Texts_are_cleaned()
    {
        var texts = new BrandTexts(" Beispiel\n IT\u0000 ", new string('x', 100), "rot;}", Opacity: 5).Clean();
        Assert.Equal(("Beispiel IT", 60, "", 40), (texts.Name, texts.Subtitle.Length, texts.Color, texts.Opacity));
        Assert.Equal("#4c7dff", new BrandTexts(Color: "#4C7DFF").Clean().Color);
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
