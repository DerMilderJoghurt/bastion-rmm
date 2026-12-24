using Bastion.Server.Geo;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Orte für die Weltkarte (0.70.4). Postleitzahlen und Orte sind öffentlich, die Zeilen im Aufbau von GeoNames.</summary>
public class GeoTests
{
    private static string Row(string zip, string place, double lat, double lon, string region = "Bayern")
        => FormattableString.Invariant($"DE\t{zip}\t{place}\t{region}\tXX\t\t00\t{place}\t00000\t{lat}\t{lon}\t4");
    private static readonly PostalCodes Germany = PostalCodes.Read("DE", new StringReader(string.Join('\n',
        Row("80331", "München", 48.1345, 11.571), Row("80333", "München", 48.1455, 11.5673), Row("82152", "Planegg", 48.1047, 11.4283), Row("82152", "Krailling", 48.0969, 11.4153),
        Row("23730", "Neustadt in Holstein", 54.1, 10.81, "Schleswig-Holstein"), Row("67433", "Neustadt", 49.35, 8.13, "Rheinland-Pfalz"), Row("01844", "Neustadt", 51.02, 14.21, "Sachsen"),
        "kaputt", "DE\t1\tX\tY\t\t\t\t\t\tnix\tnix\t1", Row("99999", "Unmöglich", 400, 2))));

    [Fact]
    public void Broken_lines_are_skipped() => Assert.Equal(7, Germany.Count);

    [Theory]
    [InlineData("82152", "Teststraße 1, 82152 Planegg", 48.1047)]     // Der Ort daneben entscheidet
    [InlineData("82152", "Teststraße 1, 82152 Krailling", 48.0969)]
    [InlineData("82152", "82152", 48.1008)]                             // sonst die Mitte
    [InlineData("80331", "Muenchen 80331", 48.1345)]                    // ü = ue
    public void Zip_and_place_find_the_spot(string zip, string address, double lat) => Assert.Equal(lat, Germany.ByZip(zip, address, sure: true)!.Lat, 3);

    [Fact]
    public void Number_alone_is_not_enough_without_a_country()
    {
        Assert.Null(Germany.ByZip("82152", "Raum 82152", sure: false));
        Assert.NotNull(Germany.ByZip("82152", "82152 Planegg", sure: false));
        Assert.Null(Germany.ByZip("12345", "12345 Nirgendwo", sure: true));
    }

    [Fact]
    public void Ambiguous_names_give_no_place()
    {
        Assert.Equal("München", Germany.ByName("münchen")!.Place);
        Assert.Null(Germany.ByName("Neustadt"));
        Assert.Null(Germany.ByName(""));
    }

    [Theory]
    [InlineData("Weg 12, D-82152 Planegg", "82152", "DE")]
    [InlineData("1010 Wien", "1010", null)]
    [InlineData("Haus 7", null, null)]
    [InlineData("Tel. 0891234567", null, null)]
    public void Candidates_in_an_address(string text, string? zip, string? country)
    {
        var found = PostalCodes.Candidates(text).ToList();
        if (zip is null) Assert.Empty(found); else Assert.Equal((zip, country), found[^1]);
    }

    [Fact]
    public void Search_by_number_name_or_both()
    {
        Assert.Equal(["Krailling", "Planegg"], Germany.Search("8215").Select(r => r.Place).Order());
        Assert.Equal("Planegg", Assert.Single(Germany.Search("82152 plan")).Place);
        Assert.Equal(2, Germany.Search("mün").Count());
        Assert.Empty(Germany.Search("  "));
    }

    [Fact]
    public void Nearest_postal_code_and_distance()
    {
        var near = Germany.Near(48.105, 11.43)!.Value;
        Assert.Equal("Planegg", near.Row.Place);
        Assert.InRange(near.Km, 0, 1);
        Assert.InRange(PostalCodes.Km(52.52, 13.405, 48.137, 11.575), 495, 515);
    }

    private static GeoData Data() => new(null!, null!, Options.Create(new Bastion.Server.Tls.TlsOptions { DataDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) }), new NoWeb(), TimeProvider.System, NullLogger<GeoData>.Instance);

    [Fact]
    public void Reads_nested_and_flat_records()
    {
        using var geo = Data();
        var nested = geo.Parse(new()
        {
            ["location"] = new Dictionary<string, object> { ["latitude"] = 48.2f, ["longitude"] = 16.4f },
            ["country"] = new Dictionary<string, object> { ["iso_code"] = "AT" },
            ["city"] = new Dictionary<string, object> { ["names"] = new Dictionary<string, object> { ["en"] = "Vienna (Leopoldstadt)" } },
        })!;
        Assert.Equal(("Vienna", "AT", "ip"), (nested.Place, nested.Country, nested.How));
        var flat = geo.Parse(new() { ["latitude"] = 52.5, ["longitude"] = 13.4, ["country_code"] = "DE", ["city"] = "Berlin" })!;
        Assert.Equal(("Berlin", 52.5), (flat.Place, flat.Lat));
        // 0/0 liegt im Meer vor Afrika und heißt „unbekannt“.
        Assert.Null(geo.Parse(new() { ["latitude"] = 0d, ["longitude"] = 0d }));
        Assert.Null(geo.Parse([]));
    }

    [Fact]
    public void Provider_of_an_address()
    {
        using var geo = Data();
        Assert.Equal(new IpProvider("Beispiel Telekom AG", 64500), GeoData.ParseProvider(new() { ["autonomous_system_number"] = 64500L, ["autonomous_system_organization"] = "Beispiel Telekom AG" }));
        Assert.Null(GeoData.ParseProvider(new() { ["autonomous_system_number"] = 64500L }));
        Assert.Null(geo.ProviderOf("203.0.113.5"));
        Assert.Contains("lädt die Datenbank", geo.NoProvider("203.0.113.5"));
        Assert.Contains("Ohne öffentliche IP", geo.NoProvider(null));
    }

    [Fact]
    public void Without_data_nothing_is_found_and_nothing_breaks()
    {
        using var geo = Data();
        Assert.Null(geo.OfIp("203.0.113.5"));
        Assert.Null(geo.OfAddress("82152 Planegg", null));
        Assert.Empty(geo.Search("82152"));
        Assert.All(geo.Sources, s => Assert.Null(s.Month));
    }

    [Fact]
    public void Street_map_and_roaming_are_off_by_default() => Assert.Equal(new GeoRules(true, true, false, false), new GeoRules());

    [Fact]
    public void Licenses_are_named_next_to_the_map()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Bastion.Server", "Pages", "Shared", "_MapCredits.cshtml"));
        Assert.Contains("https://db-ip.com", text);
        Assert.Contains("https://www.geonames.org", text);
        Assert.Contains("https://www.openstreetmap.org/copyright", text);
    }

    private static string RepoRoot() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d.FullName, "CHANGELOG.md"))) d = d.Parent!; return d.FullName; }

    private sealed class NoWeb : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = null!;
        public string ApplicationName { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
        public string ContentRootPath { get; set; } = "";
        public string EnvironmentName { get; set; } = "";
    }
}
