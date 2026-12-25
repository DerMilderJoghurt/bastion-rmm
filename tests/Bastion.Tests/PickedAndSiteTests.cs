using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Geo;
using Bastion.Server.Languages;
using Bastion.Server.Recent;

namespace Bastion.Tests;

/// <summary>Filter mit „nur diese“ und „alle außer“, Anschrift eines Standorts und Länder (0.76.0).</summary>
public sealed class PickedAndSiteTests
{
    [Fact]
    public void Filter_trennt_ein_und_ausgeschlossen()
    {
        var p = Picked.Parse(["Server", "!Mac\nLinux", "Server", "=!Wichtig!", "==gleich", null, "\0"]);
        Assert.Equal(["Server", "Linux", "!Wichtig!", "=gleich"], p.In);
        Assert.Equal(["Mac"], p.Out);
        Assert.False(Picked.Parse((string?)"").Any);
    }

    [Theory]
    [InlineData("a", new[] { "A", "b" }, true)]
    [InlineData("a", new[] { "b" }, false)]
    [InlineData("!a", new[] { "b" }, true)]
    [InlineData("!a", new[] { "a", "b" }, false)]
    [InlineData("a\n!b", new[] { "a", "b" }, false)]
    [InlineData("!a", new string[0], true)]
    public void Ausgeschlossen_geht_vor(string filter, string[] values, bool fits)
    {
        Assert.Equal(fits, Picked.Parse(filter).Fits(values));
        // Die Datenbank rechnet genauso.
        var rows = new[] { values }.AsQueryable().Where(Picked.Parse(filter), wanted => row => row.Any(v => wanted.Contains(v.ToLower()) || wanted.Contains(v)));
        Assert.Equal(fits, rows.Any());
    }

    [Theory]
    [InlineData("Musterweg 1", "", "12345", "Musterstadt", "Deutschland", "Musterweg 1, 12345 Musterstadt")]
    [InlineData("Musterweg 1", "Haus B", "1010", "Wien", "Österreich", "Musterweg 1, Haus B, 1010 Wien, Österreich")]
    [InlineData("", "", "", "Wien", "Austria", "Wien, Österreich")]
    [InlineData("", "", "", "", "Österreich", "")]
    public void Anschrift_steht_in_einer_Zeile(string street, string extra, string zip, string city, string country, string line)
    {
        var site = new SiteEntity();
        Assert.Null(new SiteInput { Street = street, AddressExtra = extra, Zip = zip, City = city, Country = country }.Apply(site));
        Assert.Equal(line, site.Address);
    }

    [Fact]
    public void Bei_falscher_E_Mail_bleibt_alles_beim_Alten()
    {
        var site = new SiteEntity { Street = "Alt 1", Address = "Alt 1" };
        Assert.NotNull(new SiteInput { Street = "Neu 2", Email = "ohne-at" }.Apply(site));
        Assert.Equal(("Alt 1", "Alt 1"), (site.Street, site.Address));
    }

    [Theory]
    [InlineData("Germany", "Deutschland")]
    [InlineData("de", "Deutschland")]
    [InlineData("A", "Österreich")]
    [InlineData("United States", "Vereinigte Staaten")]
    [InlineData("Phantasien", "Phantasien")]
    [InlineData("", "")]
    public void Laender_werden_deutsch_gespeichert(string given, string saved) => Assert.Equal(saved, GeoCountries.Clean(given));

    [Fact]
    public void Laender_stehen_in_der_eingestellten_Sprache()
    {
        var german = GeoCountries.List();
        Assert.Equal(250, german.Count);
        Assert.All(german, c => Assert.Equal(c.Code, GeoCountries.Code(c.Value)));
        Assert.DoesNotContain(german, c => c.Text == c.Code);
        var before = Texts.Current;
        try
        {
            var english = new LanguageStore().Find("en")!;
            Texts.Current = new(english, DateStyle.For(null, english));
            Assert.Equal(("Japan", "Austria"), (GeoCountries.Local("Japan"), GeoCountries.Local("Österreich")));
            Assert.Contains(GeoCountries.List(), c => c is { Value: "Österreich", Text: "Austria" });
        }
        finally { Texts.Current = before; }
    }
}
