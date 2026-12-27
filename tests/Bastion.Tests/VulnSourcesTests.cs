using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Bastion.Server.Recent;
using Bastion.Server.Vulnerabilities;
using Xunit;

namespace Bastion.Tests;

/// <summary>EPSS und EUVD (ab 0.79.0).</summary>
public class VulnSourcesTests
{
    private static MemoryStream Text(string s) => new(Encoding.UTF8.GetBytes(s));
    private static long Id(string cve) => CveId.Parse(cve)!.Value;

    [Fact]
    public void Tagesdatei_der_EPSS_wird_gelesen()
    {
        var rows = VulnParsers.Epss(Text("#model_version:v2026.03.01,score_date:2026-12-25T00:00:00+0000\ncve,epss,percentile\nCVE-2021-44228,0.94358,0.99957\r\nCVE-2026-10001,0.00043,0.12\nkaputt\nCVE-2026-10002,1.7,0.5\n")).ToList();
        Assert.Equal([new(Id("CVE-2021-44228"), 0.94358f, 0.99957f), new(Id("CVE-2026-10001"), 0.00043f, 0.12f)], rows);
    }

    [Fact]
    public void Neue_Spalten_in_der_EPSS_Datei_stoeren_nicht()
        => Assert.Equal(new EpssRow(Id("CVE-2026-10001"), 0.5f, 0.9f), Assert.Single(VulnParsers.Epss(Text("cve,model,percentile,epss\nCVE-2026-10001,v5,0.9,0.5\n"))));

    [Fact]
    public void Ohne_bekannte_Spalten_gilt_die_EPSS_Datei_als_fehlerhaft()
        => Assert.Throws<InvalidDataException>(() => VulnParsers.Epss(Text("id,epss\n1,0.5\n")).ToList());

    [Theory]
    [InlineData("0 <139.0.7258.66", "0", "lessThan", "139.0.7258.66")]
    [InlineData("1.2.0 ≤1.4.7", "1.2.0", "lessThanOrEqual", "1.4.7")]
    [InlineData("1.2.0 <= 1.4.7", "1.2.0", "lessThanOrEqual", "1.4.7")]
    [InlineData("unspecified <2.0", "unspecified", "lessThan", "2.0")]
    [InlineData("3.8.1", "3.8.1", null, null)]
    [InlineData("v11", "v11", null, null)]
    [InlineData("< 2.60.0", "< 2.60.0", null, null)]
    public void Versionen_der_EUVD_kommen_in_die_Schreibweise_von_CVE_org(string text, string version, string? key, string? to)
    {
        var found = VulnParsers.EuvdVersion(text)!;
        Assert.Equal(version, found["version"]);
        if (key is null) Assert.Equal(2, found.Count); else Assert.Equal(to, found[key]);
    }

    [Theory, InlineData("All Versions"), InlineData("n/a"), InlineData("0 ≤*"), InlineData(""), InlineData(null), InlineData("patch: 1.2.3")]
    public void Unklare_Versionen_der_EUVD_zaehlen_nicht(string? text) => Assert.Null(VulnParsers.EuvdVersion(text));

    [Fact]
    public void Eintrag_der_EUVD()
    {
        var (total, count, items) = VulnParsers.EuvdPage(Text("""
            {"items":[
              {"id":"EUVD-2026-1","description":"A flaw.","datePublished":"Dec 24, 2026, 8:30:58\u202fPM","dateUpdated":"Dec 25, 2026, 8:30:58 AM","baseScore":8.1,"baseScoreVersion":"3.1","baseScoreVector":"CVSS:3.1/AV:N","aliases":"CVE-2026-10001\nGHSA-aaaa-bbbb-cccc\n",
               "enisaIdProduct":[{"id":"a","product":{"name":"Sample Tool"},"product_version":"2.0 <2.5"},{"id":"b","product":{"name":"Sample Tool"},"product_version":"All Versions"}],"enisaIdVendor":[{"id":"c","vendor":{"name":"Acme"}}]},
              {"id":"EUVD-2026-2","description":"Only here.","aliases":"GHSA-dddd-eeee-ffff\n","baseScore":5.0},
              {"id":"EUVD-2026-3","description":"Rejected reason: not used","aliases":"CVE-2026-10003"},
              {"id":"EUVD-2026-4","description":"Kernel","baseScore":-1.0,"aliases":"CVE-2026-10004","enisaIdProduct":[{"product":{"name":"Linux"},"product_version":"5.0 <6.1"}],"enisaIdVendor":[{"vendor":{"name":"Linux"}}]}
            ],"total":7}
            """));
        Assert.Equal((7, 4, 2), (total, count, items.Count));
        var item = items[0];
        Assert.Equal((Id("CVE-2026-10001"), 8.1f, (short)-1), (item.Cve.Id, item.Cve.Score, item.Cve.Rank));
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 20, 30, 58, TimeSpan.Zero), item.Cve.Published);
        Assert.Equal(new RangeRow(item.Cve.Id, "acme", "sample_tool", "2.0", false, "2.5", false), Assert.Single(item.Ranges));
        // Den Kernel beurteilen die Distributionen. Ohne Bewertung steht -1 da.
        Assert.Empty(items[1].Ranges);
        Assert.Null(items[1].Cve.Score);
    }

    [Fact]
    public void Unerwartete_Antwort_der_EUVD_ist_ein_Fehler() => Assert.Throws<InvalidDataException>(() => VulnParsers.EuvdPage(Text("[]")));

    [Fact]
    public void Kennungen_der_EUVD_mit_und_ohne_Ueberschrift()
    {
        Assert.Equal([(Id("CVE-2026-10001"), CveId.ParseEuvd("EUVD-2026-12")!.Value)], VulnParsers.EuvdIds(Text("euvd_id,cve_id\nEUVD-2026-12,CVE-2026-10001\nEUVD-2026-13,\n")));
        Assert.Equal([(Id("CVE-2026-10001"), CveId.ParseEuvd("EUVD-2026-12")!.Value)], VulnParsers.EuvdIds(Text("\"CVE-2026-10001\";\"EUVD-2026-12\"\n")));
        Assert.Equal("EUVD-2026-12", CveId.EuvdText(CveId.ParseEuvd("EUVD-2026-12")!.Value));
        Assert.Null(CveId.ParseEuvd("CVE-2026-1234"));
    }

    [Fact]
    public void Ausgenutzte_laut_EUVD()
        => Assert.Equal([new(Id("CVE-2026-10001"), new DateOnly(2026, 12, 20), null, false)],
            VulnParsers.EuvdExploited(Text("""[{"cveId":"CVE-2026-10001","euvdId":"EUVD-2026-1","dateAdded":"2026-12-20","sources":["cisa_kev","eu_kev"]},{"cveId":null,"dateAdded":"2026-12-20"}]""")));

    [Fact]
    public void Die_EUVD_gilt_nur_wenn_sonst_niemand_die_Luecke_kennt()
    {
        var target = new VulnMatcher.Target("k", "Sample Tool", "Sample Tool", "2.2", "Acme", "installed", null, null, "2.2", "", null, [new("acme", "sample_tool")], true, VulnNames.Windows);
        var feeds = new Dictionary<string, short> { ["euvd"] = 3, ["cve"] = 5, ["nvd"] = 6, ["msrc"] = 7 };
        VulnMatcher.Range Of(short feed, string to) => new(feed, Id("CVE-2026-10001"), "acme", "sample_tool", null, false, to, false, null, 0, null, null);
        VulnMatcher.Hit? Match(params VulnMatcher.Range[] ranges) => VulnMatcher.Match(target, ranges.ToLookup(r => r.Product), VulnMatcher.Trust(feeds));
        // Es bleibt bei einem Fund, und die verlässlichere Quelle entscheidet.
        foreach (short other in new short[] { 5, 6, 7 })
        {
            Assert.Equal(other, Assert.Single(Match(Of(other, "2.5"), Of(3, "2.4"))!.Ranges).Feed);
            Assert.Null(Match(Of(other, "2.1"), Of(3, "2.5")));
        }
        Assert.Equal(3, Assert.Single(Match(Of(3, "2.5"))!.Ranges).Feed);
    }

    [Fact]
    public void Der_Abgleich_nimmt_die_EUVD_als_letzte_Quelle()
    {
        Assert.Equal(["msrc", "nvd", "cve", "euvd"], VulnMatcher.General);
        // Eine Quelle, die es noch nicht gibt, bringt die Reihenfolge nicht durcheinander.
        var trust = VulnMatcher.Trust(new Dictionary<string, short> { ["cve"] = 5, ["euvd"] = 3 });
        Assert.True(trust(5) < trust(3));
        Assert.True(trust(3) < trust(9));
    }

    [Theory]
    [InlineData("0.1", 0.1f, true), InlineData("0.1", 0.09f, false), InlineData("0.1", null, false)]
    [InlineData("!0.1", 0.1f, false), InlineData("!0.1", 0.09f, true), InlineData("!0.1", null, true)]
    [InlineData("0.01\n!0.5", 0.3f, true), InlineData("0.01\n!0.5", 0.6f, false), InlineData("", null, true), InlineData("quatsch", 0.1f, true)]
    public void Filter_nach_Angriffswahrscheinlichkeit(string picked, float? score, bool fits) => Assert.Equal(fits, new VulnFilter(Epss: Picked.Parse(picked)).FitsEpss(score));

    [Fact]
    public void Hoechste_Angriffswahrscheinlichkeit_ohne_bedingte()
        => Assert.Equal(0.2f, VulnCounts.Of([new(1, 1, 3, false, false, Epss: 0.2f), new(1, 2, 3, false, false), new(1, 3, 3, false, false, Conditional: true, Epss: 0.9f)]).Epss);

    // ---- Ablehnung und laufender Stand (ab 0.80.0) ----
    [Fact]
    public void Eine_Ablehnung_nennt_Adresse_und_Antwort()
    {
        Assert.Equal("403 Forbidden Request blocked & logged", VulnFeeds.Plain("<html><head><style>body{color:red}</style><script>var a='<b>';</script></head><body><h1>403 Forbidden</h1>\n<p>Request   blocked &amp; logged\0</p></body>"));
        Assert.EndsWith(" …", VulnFeeds.Plain(new string('x', 500)));
        var ex = new VulnFeeds.RefusedException(System.Net.HttpStatusCode.Forbidden, "https://example.org/api/search", "Request blocked", TimeSpan.FromSeconds(30));
        Assert.Equal("Der Server der Quelle antwortet mit Fehler 403. Adresse: https://example.org/api/search Antwort: Request blocked", ex.Message);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public void Jede_Abfrage_nennt_was_sie_annimmt()
    {
        using var client = new HttpClient();
        VulnFeeds.Configure(client);
        Assert.Equal("*/*", client.DefaultRequestHeaders.Accept.ToString());
    }

    [Fact]
    public void Stand_einer_Quelle_waehrend_des_Ladens()
    {
        var p = new FeedProgress();
        string nvd = FeedProgress.Group("nvd:2025"), euvd = FeedProgress.Group("euvd:kev"), kev = FeedProgress.Group("kev");
        Assert.Equal(euvd, FeedProgress.Group("euvd"));
        Assert.Equal(("Noch nicht geladen", "Fertig", "Fehler"), (p.Of(nvd, false, false).Text, p.Of(nvd, false, true).Text, p.Of(nvd, true, true).Text));

        p.Begin(["kev", "nvd:2026", "nvd:2025", "euvd"]);
        Assert.Equal([kev, nvd, euvd], p.Groups);
        Assert.Equal(("wait", "Wartet"), (p.Of(nvd, true, true).Kind, p.Of(nvd, true, true).Text));
        p.Start("kev");
        Assert.Equal(("Verbindet", null, "Lädt"), (p.Of(kev, false, true).Text, p.Of(kev, false, true).Detail, p.Of(kev, false, true).Word));
        p.Load(200);
        p.Add(50);
        Assert.Equal(("Lädt herunter 25 %", 25), (p.Of(kev, false, true).Text, p.Of(kev, false, true).Percent));
        // Ohne bekannte Größe die Menge, und nie „100 %“, solange noch etwas läuft.
        p.Load(null);
        p.Add(3 * 1024 * 1024 / 2);
        Assert.Equal(("Lädt herunter, 1,5 MB", null), (p.Of(kev, false, true).Text, p.Of(kev, false, true).Percent));
        p.Read(100);
        p.Add(100);
        Assert.Equal("Wird eingelesen", p.Of(kev, false, true).Text);
        p.Finish("kev", true);
        Assert.Equal("ok", p.Of(kev, true, true).Kind);

        p.Start("nvd:2026");
        Assert.EndsWith("(1 von 2)", p.Of(nvd, false, false).Detail);
        p.Finish("nvd:2026", false);
        Assert.Equal("wait", p.Of(nvd, false, true).Kind);
        p.Skip("nvd:2025");
        Assert.Equal("bad", p.Of(nvd, false, true).Kind);

        p.Start("euvd");
        p.Step("Änderungen vom 24.12.", 40);
        Assert.Equal(("Verbindet 40 %", "Änderungen vom 24.12."), (p.Of(euvd, false, true).Text, p.Of(euvd, false, true).Detail));
        p.Pause(DateTimeOffset.UtcNow.AddMinutes(2));
        Assert.Equal(("pause", "Quelle lehnt ab"), (p.Of(euvd, false, true).Kind, p.Of(euvd, false, true).Word));
        p.End();
        Assert.Equal(("ok", "bad"), (p.Of(euvd, false, true).Kind, p.Of(nvd, false, true).Kind));
    }

    /// <summary>
    /// Der ganze Bestand von CVE.org ist eine ZIP in einer ZIP. In der 0.80.0 endete das Auspacken mit einem Stapelüberlauf, der den Server beendet hat.
    /// Käme der Fehler wieder, bräche deshalb der ganze Testlauf ab.
    /// </summary>
    [Fact]
    public async Task Ganzer_Bestand_als_ZIP_in_einer_ZIP()
    {
        static MemoryStream Zip(string name, byte[] content, CompressionLevel level)
        {
            var file = new MemoryStream();
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true)) { using var entry = zip.CreateEntry(name, level).Open(); entry.Write(content); }
            file.Position = 0;
            return file;
        }
        // Größer als alle Puffer dazwischen, damit wirklich mehrmals aus der Datei gelesen wird.
        var record = new byte[600_000];
        new Random(1).NextBytes(record);
        var inner = Zip("cves/2026/0xxx/CVE-2026-0001.json", record, CompressionLevel.NoCompression).ToArray();
        var source = Zip("cves.zip", inner, CompressionLevel.Fastest);

        var feeds = new VulnFeeds(null!, new Answers(HttpStatusCode.OK), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<VulnFeeds>.Instance);
        feeds.Progress.Begin(["cve"]);
        feeds.Progress.Start("cve");
        await using var file = await feeds.UnwrapAsync(source, source.Length, default);
        var half = new byte[inner.Length / 2];
        await file.ReadExactlyAsync(half);
        // Jedes gelesene Byte zählt genau einmal. Der Puffer liest etwas voraus.
        Assert.InRange(feeds.Progress.Of(FeedProgress.Group("cve"), false, false).Percent ?? -1, 50, 61);
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        await using var read = Assert.Single(zip.Entries).Open();
        var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        Assert.Equal(record, copy.ToArray());
    }

    [Fact]
    public void Zeilen_der_Quellen_fassen_die_Abrufe_zusammen()
    {
        var at = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var p = new FeedProgress();
        List<Bastion.Server.Data.VulnFeedEntity> feeds =
        [
            new() { Id = 1, Key = "euvd:kev", FetchedUtc = at, TriedUtc = at },
            new() { Id = 2, Key = "euvd", TriedUtc = at.AddMinutes(5), Error = "Fehler 403" },
            new() { Id = 3, Key = "nvd", FetchedUtc = null }, new() { Id = 4, Key = "nvd:2026", FetchedUtc = at },
        ];
        p.Begin(["epss"]);
        var rows = Bastion.Server.Pages.Settings.VulnerabilitiesModel.Rows(feeds, p);
        Assert.Equal(3, rows.Count);
        Assert.Equal(("Fehler", "bad"), (rows[0].Result, rows[0].Status.Kind));
        Assert.EndsWith(": Fehler 403", rows[0].Error);
        Assert.Equal(("Aktuell", null, "ok"), (rows[1].Result, rows[1].Error, rows[1].Status.Kind));
        // Noch nie geladen, aber im laufenden Durchgang dabei.
        Assert.Equal((FeedProgress.Group("epss"), "–", "Wartet"), (rows[2].Name, rows[2].Loaded, rows[2].Status.Text));
    }

    private sealed class Answers(params HttpStatusCode[] codes) : HttpMessageHandler, IHttpClientFactory
    {
        public int Count { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(codes[Math.Min(Count++, codes.Length - 1)]) { Content = new StringContent("<p>Access denied</p>") });
    }

    [Fact]
    public async Task Lehnt_die_EUVD_ab_wartet_Bastion_und_fragt_an_derselben_Stelle_weiter()
    {
        var waits = VulnFeeds.EuvdWaits;
        VulnFeeds.EuvdWaits = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero];
        try
        {
            static VulnFeeds Feeds(Answers a) => new(null!, a, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<VulnFeeds>.Instance);
            var later = new Answers(HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
            var page = await Feeds(later).EuvdPageAsync("https://example.org/api/search", default);
            Assert.Equal(3, later.Count);
            await page!.Value.Body.DisposeAsync();

            // Irgendwann ist Schluss, und der Fehler sagt, was die Quelle geantwortet hat.
            var never = new Answers(HttpStatusCode.Forbidden);
            var ex = await Assert.ThrowsAsync<VulnFeeds.RefusedException>(() => Feeds(never).EuvdPageAsync("https://example.org/api/search", default));
            Assert.Equal((4, true), (never.Count, ex.Message.EndsWith("Antwort: Access denied", StringComparison.Ordinal)));

            var missing = new Answers(HttpStatusCode.NotFound);
            await Assert.ThrowsAsync<VulnFeeds.RefusedException>(() => Feeds(missing).EuvdPageAsync("https://example.org/api/search", default));
            Assert.Equal(1, missing.Count);
        }
        finally { VulnFeeds.EuvdWaits = waits; }
    }
}
