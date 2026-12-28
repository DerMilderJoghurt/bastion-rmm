using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Actions.Chocolatey;
using Bastion.Agent.Updates;
using Bastion.Extensions;
using Bastion.Server.Data;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Eigene Paketquellen für Chocolatey: Adressen, Aufrufe, Feeds, Reihenfolge und Übernahmen für viele Geräte.</summary>
public sealed class PackageRepositoryTests
{
    private static ChocoRepository Repository(string id, string address = "https://pakete.example.com/api/v2/", string? user = null, string? password = null, bool open = false) => new(id, "Quelle " + id, address, user, password, open);

    // ---- Adressen ----

    [Theory]
    [InlineData("https://pakete.example.com/api/v2/", true)]
    [InlineData("http://192.0.2.10:8081/repository/choco/index.json", true)]
    [InlineData(@"\\server\pakete", true)]
    [InlineData(@"C:\Pakete", true)]
    [InlineData("https://licensedpackages.chocolatey.org/api/v2/", true)]
    [InlineData("https://chocolatey.org.example.com/api/v2/", true)]
    [InlineData("https://community.chocolatey.org/api/v2/", false)]
    [InlineData("https://COMMUNITY.Chocolatey.org./api/v2/", false)]
    [InlineData("http://chocolatey.org/api/v2/", false)]
    [InlineData("https://push.chocolatey.org/", false)]
    [InlineData("https://community.chocolatey.org:443@example.com/", false)]
    [InlineData("https://user:geheim@pakete.example.com/", false)]
    [InlineData(@"\\server\pakete\..\geheim", false)]
    [InlineData("ftp://pakete.example.com/", false)]
    [InlineData("pakete", false)]
    [InlineData("https://pakete.example.com/;https://community.chocolatey.org/api/v2/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Oeffentliches_Verzeichnis_geht_nicht_als_eigene_Quelle(string? address, bool ok) => Assert.Equal(ok, PackageAddress.Problem(address) is null);

    [Fact]
    public void Agent_prueft_die_Adressen_selbst()
    {
        var skipped = new List<string>();
        var signed = new Dictionary<string, ExtensionRepository> { ["muster"] = new("choco", "Verzeichnis", "https://pakete.example.org/api/v2/") };
        var list = PackageSetup.Resolve(
        [
            new("a1", "Eigene", "https://pakete.example.com/", "leser", "geheim"), new("b2", "Öffentlich", "https://community.chocolatey.org/api/v2/"),
            new("xmuster", "egal", null, Extension: "muster"), new("xfehlt", "egal", null, Extension: "fehlt"), new("Ä;", "Kennung", "https://pakete.example.com/"),
        ], signed, (name, _) => skipped.Add(name));
        Assert.Equal([("a1", false), ("xmuster", true)], list.Select(r => (r.Id, r.Signed)));
        Assert.Equal("https://pakete.example.org/api/v2/", list[1].Address);
        Assert.Equal(["Öffentlich"], skipped);
    }

    [Fact]
    public void Kennwort_steht_in_keinem_Text()
    {
        Assert.DoesNotContain("geheim", new PackageRepositoryDto("a1", "Eigene", "https://pakete.example.com/", "leser", "geheim").ToString());
        Assert.DoesNotContain("geheim", Repository("a1", user: "leser", password: "geheim").ToString());
    }

    // ---- Aufrufe ----

    [Fact]
    public void Jeder_Aufruf_nennt_nur_die_Quellen_aus_Bastion()
    {
        var one = new ChocoSource([Repository("a1")]);
        Assert.Equal("install foo --source=bastion-a1 -y --no-progress --ignore-checksums", string.Join(' ', one.Arguments("install", "foo", null, ["-y", "--yes", "--ignore-checksums"])));
        Assert.Equal("upgrade foo --version 1.2 --source=bastion-a1;bastion-b2 -y --no-progress", string.Join(' ', new ChocoSource([Repository("a1"), Repository("b2")]).Arguments("upgrade", "foo", "1.2", [])));
        Assert.Equal("uninstall foo -y --no-progress", string.Join(' ', one.Arguments("uninstall", "foo", null, [])));
        // Ohne Chocolatey auf dem Gerät bleibt alles leer.
        Assert.Null(one.InstalledVersion);
        Assert.Null(one.Command("install", "foo", null, []));
    }

    [Theory]
    [InlineData("-s", true)]
    [InlineData("--source=https://example.com", true)]
    [InlineData("--source", true)]
    [InlineData("/s:x", true)]
    [InlineData("-ys", true)]
    [InlineData("--password=x", true)]
    [InlineData("--proxy=http://example.com", true)]
    [InlineData("https://community.chocolatey.org/api/v2/", true)]
    [InlineData("--ignore-checksums", false)]
    [InlineData("--force", false)]
    [InlineData("--params=/Desktop", false)]
    [InlineData("--pre", false)]
    public void Parameter_koennen_keine_andere_Quelle_setzen(string argument, bool sets) => Assert.Equal(sets, ChocoSource.SetsSource([argument]));

    [Fact]
    public void Ausgaben_und_eigene_Eintraege()
    {
        Assert.Equal([("chocolatey", "2.2.2"), ("git", "2.40.0")], ChocoSource.ParseList("Hinweis\r\nchocolatey|2.2.2\r\ngit|2.40.0\r\n-x|1\r\n"));
        Assert.Equal("2.43.0", Assert.Single(ChocoSource.ParseOutdated("git|2.40.0|2.43.0|false\r\n7zip|23.1|23.1|false\r\nchocolatey|2.6.0|2.5.1|false\r\n")).Value);
        Assert.Equal(["bastion-a1"], ChocoSource.Own("""<chocolatey><sources><source id="chocolatey" value="x"/><source id="bastion-a1" value="y"/><source id="firma" value="z"/></sources></chocolatey>"""));
        Assert.Empty(ChocoSource.Own("kaputt"));
        Assert.Equal("bastion-b2", Assert.Single(ChocoSource.Missing([Repository("a1"), Repository("b2")], """<chocolatey><sources><source id="Bastion-A1" value="y"/></sources></chocolatey>""")).Source);
        Assert.Single(ChocoSource.Missing([Repository("a1")], "kaputt"));
        Assert.Equal(["source", "add", "--name=bastion-a1", @"--source=\\server\pakete", "--priority=2"], ChocoSource.AddArguments(Repository("a1", @"\\server\pakete"), 2));
        Assert.Contains("--password=geheim", ChocoSource.AddArguments(Repository("a1", user: "leser", password: "geheim"), 1));
    }

    // ---- Feeds ----

    private sealed class Feed(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<(string Url, string? Login)> Seen = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.Parameter));
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Text(string text, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(text) };
    private static HttpResponseMessage Moved(string to) => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(to) }, Content = new StringContent("") };
    private static string Entry(string version) => $"""<entry><content type="application/zip" src="https://pakete.example.com/api/v2/package/chocolatey/{version}"/><m:properties xmlns:m="m" xmlns:d="d"><d:Version>{version}</d:Version></m:properties></entry>""";
    private static string Atom(params string[] versions) => $"""<?xml version="1.0"?><feed xmlns="http://www.w3.org/2005/Atom">{string.Concat(versions.Select(Entry))}</feed>""";
    private static async Task<(bool Ok, string Message, Feed Feed)> Test(ChocoRepository repository, Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var feed = new Feed(answer);
        var outcome = await new ChocoFeed(repository, new HttpClient(feed)).TestAsync(CancellationToken.None);
        return (outcome.Ok, outcome.Message, feed);
    }

    [Fact]
    public async Task Test_einer_Quelle_mit_NuGet_v2()
    {
        var login = Convert.ToBase64String(Encoding.UTF8.GetBytes("leser:gehäim"));
        var repository = Repository("a1", user: "leser", password: "gehäim");
        var (ok, message, feed) = await Test(repository, r => r.Headers.Authorization?.Parameter == login ? Text(Atom("2.4.0", "2.10.1", "3.0.0-beta")) : Text("", HttpStatusCode.Unauthorized));
        Assert.True(ok);
        Assert.Contains("Die Anmeldung klappt.", message);
        Assert.Contains("Chocolatey 2.10.1", message);
        Assert.DoesNotContain("gehäim", message);
        Assert.All(feed.Seen, s => Assert.StartsWith("https://pakete.example.com/api/v2/", s.Url));

        (ok, message, _) = await Test(repository with { Password = "falsch" }, r => r.Headers.Authorization?.Parameter == login ? Text(Atom()) : Text("", HttpStatusCode.Unauthorized));
        Assert.False(ok);
        Assert.Contains("lehnt die Anmeldung ab", message);
        Assert.Contains("verlangt eine Anmeldung", (await Test(Repository("a1"), _ => Text("", HttpStatusCode.Unauthorized))).Message);
        Assert.Contains("keine Paketquelle", (await Test(Repository("a1"), _ => Text("<html>"))).Message);
        Assert.Contains("liegt dort nicht", (await Test(Repository("a1"), _ => Text(Atom()))).Message);
    }

    [Fact]
    public async Task Test_einer_Quelle_mit_NuGet_v3()
    {
        var repository = Repository("a1", "https://pakete.example.com/v3/index.json");
        var (ok, message, feed) = await Test(repository, r => r.RequestUri!.AbsolutePath switch
        {
            "/v3/index.json" => Text("""{"version":"3.0.0","resources":[{"@id":"https://pakete.example.com/v3/flat/","@type":"PackageBaseAddress/3.0.0"}]}"""),
            "/v3/flat/chocolatey/index.json" => Text("""{"versions":["2.4.0","2.5.1"]}"""),
            _ => Text("", HttpStatusCode.NotFound),
        });
        Assert.True(ok, message);
        Assert.Contains("Chocolatey 2.5.1", message);
        Assert.Equal(3, feed.Seen.Count);
    }

    [Fact]
    public async Task Weiterleitungen_verraten_nichts_und_fuehren_nicht_ins_oeffentliche_Verzeichnis()
    {
        var repository = Repository("a1", user: "leser", password: "geheim");
        var (ok, message, feed) = await Test(repository, _ => Moved("https://community.chocolatey.org/api/v2/"));
        Assert.False(ok);
        Assert.Contains("öffentliche Verzeichnis", message);
        Assert.Single(feed.Seen);

        (ok, _, feed) = await Test(repository, r => r.RequestUri!.Host == "pakete.example.com" ? Moved("https://speicher.example.net/feed") : Text(Atom("2.5.0")));
        Assert.True(ok);
        Assert.All(feed.Seen, s => Assert.Equal(s.Url.Contains("speicher"), s.Login is null));

        Assert.Contains("unsichere Adresse", (await Test(repository, _ => Moved("http://speicher.example.net/feed"))).Message);
        Assert.Contains("zu oft", (await Test(repository, _ => Moved("https://pakete.example.com/rund"))).Message);
    }

    [Fact]
    public async Task Ordner_als_Quelle()
    {
        Assert.Contains("Computerkonto", (await Test(Repository("a1", @"\\server\pakete"), _ => throw new InvalidOperationException())).Message);
    }

    [Fact]
    public void Paket_entpackt_nicht_ausserhalb()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true)) using (var s = zip.CreateEntry("../../boese.txt").Open()) s.Write([1]);
        var folder = Path.Combine(Path.GetTempPath(), $"choco-{Guid.NewGuid():N}", "setup");
        try { Assert.ThrowsAny<IOException>(() => ChocoFeed.Unpack(stream.ToArray(), folder)); }
        finally { Directory.Delete(Path.GetDirectoryName(folder)!, true); }
    }

    // ---- Server ----

    private static ExtensionManifest Extension(string id = "muster", string manager = "choco", string address = "https://pakete.example.org/api/v2/") => new(1, 1, ExtensionPackage.RepositoryKind, id, "Muster", "1.0.0", "0.68.6", "0.70.0", null, "Eine Quelle.", Repository: new(manager, "Aus Erweiterung", address));

    [Fact]
    public void Erweiterung_fuegt_nur_eine_Quelle_hinzu()
    {
        ExtensionPackage.Validate(Extension());
        ExtensionManifest[] bad = [Extension(manager: "winget"), Extension(address: "http://pakete.example.org/"), Extension(address: "x"), Extension() with { Repository = null }];
        Assert.All(bad, m => Assert.Throws<ExtensionException>(() => ExtensionPackage.Validate(m)));

        PackageRepository own = new("a1", "Eigene", "https://pakete.example.com/", null, null, null, true, 0);
        var merged = PackageRepositories.Merge([own], [Extension()]);
        Assert.Equal(["a1", "xmuster"], merged.Select(r => r.Id));
        Assert.Equal((null, "Aus Erweiterung"), (merged[1].Address, merged[1].Name));
        // Nach oben geschoben und gespeichert bleibt sie dort, ausgeschaltet verschwindet sie.
        PackageRepository moved = new("xmuster", "alt", null, null, null, "muster", true, 0);
        Assert.Equal(["Aus Erweiterung", "Eigene"], PackageRepositories.Merge([own with { Order = 1 }, moved], [Extension()]).Select(r => r.Name));
        Assert.Equal(["a1"], PackageRepositories.Merge([own with { Order = 1 }, moved], []).Select(r => r.Id));
        Assert.Empty(PackageRepositories.Merge([], []));
    }

    [Theory]
    [InlineData("windows", "0.70.0", true)]
    [InlineData("windows", "0.69.0", false)]
    [InlineData("linux", "0.70.0", false)]
    public void Nur_neue_Agents_bekommen_Quellen(string os, string? version, bool ok) => Assert.Equal(ok, PackageRepositories.Supports(os, version));

    [Fact]
    public void Kennwort_bleibt_nur_beim_selben_Server()
    {
        Assert.True(PackageSourcesModel.SameServer("https://pakete.example.com/a", "https://PAKETE.example.com/b"));
        Assert.False(PackageSourcesModel.SameServer("https://pakete.example.com/a", "http://pakete.example.com/a"));
        Assert.False(PackageSourcesModel.SameServer("https://pakete.example.com/a", "https://pakete.example.com:8443/a"));
        Assert.False(PackageSourcesModel.SameServer(@"\\server\a", "kaputt"));
    }

    // ---- Übernahme für viele Geräte ----

    [Theory]
    [InlineData("KeePass Password Safe 2.57 (x64)", "keepass password safe")]
    [InlineData("Mozilla Firefox (x64 de)", "mozilla firefox")]
    [InlineData("Mozilla Firefox (x64 en-US)", "mozilla firefox")]
    [InlineData("7-Zip 24.08 (x64)", "7-zip")]
    [InlineData("Java 8 Update 431 (64-bit)", "java update")]
    [InlineData("1Password", "1password")]
    [InlineData("(x64)", "(x64)")]
    public void Ein_Programm_hat_auf_allen_Geraeten_denselben_Schluessel(string name, string key) => Assert.Equal(key, PackageTakeovers.KeyOf(name));

    [Fact]
    public void Uebernahmen_laufen_gestaffelt()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        PackageTakeoverEntity Job(int device, string status = PackageTakeoverEntity.Waiting, int startedSecondsAgo = -1)
            => new() { Id = Guid.NewGuid(), AgentId = new Guid(device, 0, 0, new byte[8]), Status = status, StartedUtc = startedSecondsAgo < 0 ? null : now.AddSeconds(-startedSecondsAgo) };
        static int[] Devices(IEnumerable<PackageTakeoverEntity> list) => list.Select(t => (int)BitConverter.ToUInt32(t.AgentId.ToByteArray())).ToArray();

        // Je Gerät eines, Offline-Geräte bleiben stehen, höchstens fünf zugleich.
        Assert.Equal([1, 2], Devices(PackageTakeovers.Next([Job(1), Job(1), Job(2), Job(3)], id => Devices([new() { AgentId = id }])[0] != 3, now)));
        Assert.Equal(PackageTakeovers.Parallel, PackageTakeovers.Next(Enumerable.Range(1, 9).Select(n => Job(n)).ToList(), _ => true, now).Count);
        var busy = Enumerable.Range(1, 4).Select(n => Job(n, PackageTakeoverEntity.Running, 10)).ToList();
        Assert.Equal([5], Devices(PackageTakeovers.Next([.. busy, Job(1), Job(5), Job(6)], _ => true, now)));
        // Ein abgewiesener Versuch wartet eine Minute.
        Assert.Equal([2], Devices(PackageTakeovers.Next([Job(1, startedSecondsAgo: 30), Job(2, startedSecondsAgo: 61)], _ => true, now)));
    }

    [Theory]
    [InlineData("Es läuft schon ein Auftrag.", true)]
    [InlineData("Das Gerät ist offline.", true)]
    [InlineData("Das Paket ist unbekannt.", false)]
    public void Nur_ein_beschaeftigtes_Geraet_kommt_spaeter_dran(string message, bool later) => Assert.Equal(later, PackageTakeovers.IsLater(message));

    [Fact]
    public void Altes_Addon_mit_Code_braucht_eine_neue_Fassung()
    {
        // Seit 0.68.6 kennt Bastion den Kurznamen selbst, Code von außen darf ihn nicht mehr belegen.
        Assert.Contains(PackageRepositories.Choco, ExtensionPackage.Extensible);
        Assert.Equal(1, JsonSerializer.Deserialize<ExtensionManifest>(JsonSerializer.Serialize(Extension(), JsonSerializerOptions.Web), JsonSerializerOptions.Web)!.Format);
    }
}
