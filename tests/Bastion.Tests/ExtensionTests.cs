using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Actions;
using Bastion.Extensions;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

/// <summary>Signierte Erweiterungen: Datei, Schnittstelle, Abruf von GitHub und die Paketquelle im Agent.</summary>
public sealed class ExtensionTests : IDisposable
{
    private static readonly byte[] Key = Ed25519.NewPrivateKey();
    private static readonly string Public = Convert.ToBase64String(Ed25519.PublicKeyOf(Key));
    private static readonly ExtensionManifest Manifest = new(1, 1, "package-source", "muster", "Muster-Quelle", "1.0.0", "0.68.5", "0.69.0", "Muster.Source", "Eine Quelle.",
        Icon: "M4 6h16", Always: ["-y"], SelfPackage: "muster", Notice: new("Achtung", "Bitte lesen.", null, [new("Bedingungen", "https://example.com/terms")], "Gelesen."));

    private readonly string _folder = Directory.CreateTempSubdirectory("bastion-ext").FullName;
    public void Dispose() => Directory.Delete(_folder, true);

    private static byte[] Zip(ExtensionManifest manifest, bool assembly = true)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = zip.CreateEntry("manifest.json").Open()) JsonSerializer.Serialize(s, manifest, JsonSerializerOptions.Web);
            if (assembly) using (var s = zip.CreateEntry("extension.dll").Open()) s.Write([1, 2, 3]);
        }
        return stream.ToArray();
    }

    private static byte[] Sign(byte[] zip, byte[]? key = null, byte[]? payload = null)
        => [.. Encoding.ASCII.GetBytes($"BASTION-ADDON 1\n{Convert.ToBase64String(Ed25519.Sign(key ?? Key, payload ?? ExtensionPackage.Payload(zip)))}\n"), .. zip];

    private static string Refused(byte[] file) => Assert.Throws<ExtensionException>(() => ExtensionPackage.Open(file, Public)).Message;

    [Fact]
    public void Nimmt_nur_unveraenderte_Dateien_des_Herausgebers_an()
    {
        var zip = Zip(Manifest);
        var file = Sign(zip);
        var package = ExtensionPackage.Open(file, Public);
        Assert.Equal(("muster", 3), (package.Manifest.Id, package.Assembly.Length));

        var changed = file.ToArray();
        changed[^30] ^= 1;
        Assert.Contains("nachträglich verändert", Refused(changed));
        Assert.Contains("nicht vom Herausgeber", Refused(Sign(zip, Ed25519.NewPrivateKey())));
        // Eine Signatur für etwas anderes, z. B. ein Agent-Release, gilt hier nicht.
        Assert.Contains("nicht vom Herausgeber", Refused(Sign(zip, payload: AgentReleaseSignature.Payload("1.0.0", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(zip))))));
        Assert.Contains("keine signierte Erweiterung", Refused(zip));
        Assert.Contains("keine signierte Erweiterung", Refused([]));
        Assert.Contains("zu groß", Refused(new byte[ExtensionPackage.MaxBytes + 1]));
        Assert.Contains("extension.dll", Refused(Sign(Zip(Manifest, assembly: false))));
        // Ohne Angabe gilt der Schlüssel aus Bastion.
        Assert.Throws<ExtensionException>(() => ExtensionPackage.Open(file));
    }

    [Fact]
    public void Prueft_die_Angaben()
    {
        ExtensionPackage.Validate(Manifest);
        ExtensionManifest[] bad =
        [
            Manifest with { Id = "winget" }, Manifest with { Id = "../x" }, Manifest with { Id = "Muster" }, Manifest with { Version = "1.0" }, Manifest with { Name = "" },
            Manifest with { Icon = "M4 6\"><script>" }, Manifest with { SelfPackage = "a b" }, Manifest with { MinAgent = "x" }, Manifest with { Kind = "theme" },
            Manifest with { Notice = Manifest.Notice! with { Links = [new("x", "javascript:alert(1)")] } }, Manifest with { Notice = Manifest.Notice! with { Confirm = "" } },
        ];
        Assert.All(bad, m => Assert.Throws<ExtensionException>(() => ExtensionPackage.Validate(m)));
        Assert.Contains("zuerst Bastion aktualisieren", Assert.Throws<ExtensionException>(() => ExtensionPackage.Validate(Manifest with { Api = 2 })).Message);
        Assert.Contains("ältere Version von Bastion", Assert.Throws<ExtensionException>(() => ExtensionPackage.Validate(Manifest with { Api = 0 })).Message);
    }

    /// <summary>Fertig übersetzte Erweiterungen brechen, wenn sich hier etwas ändert. Dann eine zweite Schnittstelle anlegen statt diesen Text anzupassen.</summary>
    [Fact]
    public void Die_Schnittstelle_bleibt_wie_sie_ist()
    {
        static string Name(Type t) => t.IsGenericType ? $"{t.Name.Split('`')[0]}<{string.Join(',', t.GetGenericArguments().Select(Name))}>" : t.Name;
        Type[] records = [typeof(SourcePackage), typeof(SourceProgram), typeof(SourceMatch), typeof(SourceComparison), typeof(SourceCommand), typeof(SourceResult)];
        var lines = records.Select(t => $"{t.Name}({string.Join(", ", t.GetConstructors().Single().GetParameters().Select(p => $"{Name(p.ParameterType)} {p.Name}"))})")
            .Concat(new[] { typeof(IPackageHost), typeof(IPackageSource) }.SelectMany(t => t.GetMethods().OrderBy(m => m.Name, StringComparer.Ordinal)
                .Select(m => $"{t.Name}.{m.Name}({string.Join(", ", m.GetParameters().Select(p => Name(p.ParameterType)))}): {Name(m.ReturnType)}")));
        Assert.Equal("""
            SourcePackage(String Id, String Name, String Version, String Available, String Description)
            SourceProgram(String Id, String Name, String Version, String Publisher, Boolean AllUsers, Boolean UpdatedElsewhere)
            SourceMatch(String Program, String Package, String Name, String Installed, String Latest, Boolean Sure, Boolean Newer, Boolean Managed, String Title)
            SourceComparison(IReadOnlyList<SourceMatch> Matches, String Note)
            SourceCommand(String File, IReadOnlyList<String> Arguments, IReadOnlyList<Int32> OkCodes)
            SourceResult(Int32 ExitCode, String Output)
            IPackageHost.Log(String): Void
            IPackageHost.PowerShellAsync(String, TimeSpan): Task<SourceResult>
            IPackageHost.Programs(): IReadOnlyList<SourceProgram>
            IPackageHost.Progress(String): Void
            IPackageHost.RunAsync(String, IReadOnlyList<String>, TimeSpan, Boolean): Task<SourceResult>
            IPackageHost.get_DataDirectory(): String
            IPackageSource.AdoptAsync(IPackageHost, String, IReadOnlyList<SourcePackage>): Task<String>
            IPackageSource.Command(String, String, String, IReadOnlyList<String>): SourceCommand
            IPackageSource.CompareAsync(IPackageHost, IReadOnlyList<SourcePackage>): Task<SourceComparison>
            IPackageSource.ListAsync(IPackageHost): Task<IReadOnlyList<SourcePackage>>
            IPackageSource.SearchAsync(IPackageHost, String): Task<IReadOnlyList<SourcePackage>>
            IPackageSource.SetupAsync(IPackageHost): Task<String>
            IPackageSource.VersionsAsync(IPackageHost, String): Task<IReadOnlyList<String>>
            IPackageSource.get_InstalledVersion(): String
            """.ReplaceLineEndings("\n"), string.Join('\n', lines));
    }

    // ---- GitHub ----

    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Url, string? Token)> Seen { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.Parameter));
            return Task.FromResult(answer(request));
        }
    }

    [Fact]
    public async Task Der_Token_geht_nur_an_GitHub()
    {
        var handler = new Answers(r => r.RequestUri!.Host == "api.github.com"
            ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://files.example.com/x?sig=1") } }
            : new HttpResponseMessage { Content = new ByteArrayContent([7]) });
        var file = await ExtensionSource.DownloadAsync(new HttpClient(handler), new Uri("https://api.github.com/repos/a/b/releases/assets/1"), "geheim", CancellationToken.None);
        Assert.Equal([7], file);
        Assert.Equal([("https://api.github.com/repos/a/b/releases/assets/1", "geheim"), ("https://files.example.com/x?sig=1", null)], handler.Seen);

        var plain = new Answers(_ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("http://files.example.com/x") } });
        await Assert.ThrowsAsync<HttpRequestException>(() => ExtensionSource.DownloadAsync(new HttpClient(plain), new Uri("https://api.github.com/x"), "geheim", CancellationToken.None));
        Assert.Single(plain.Seen);
    }

    [Fact]
    public void Findet_das_neueste_Release_mit_einer_Erweiterung()
    {
        static ExtensionSource.Release R(string tag, long id, string file = "muster-1.0.0.bastion-addon", bool draft = false, bool pre = false) => new(tag, draft, pre, [new(id, file, 10)]);
        Assert.Equal(3, ExtensionSource.Newest([R("v1.9.0", 1), R("v2.0.0", 2, "quelle.zip"), R("v1.10.0", 3), R("v3.0.0", 4, draft: true), R("v3.0.0", 5, pre: true), R("neu", 6)])!.Id);
        Assert.Equal(1, ExtensionSource.Newest([R("muster-v1.0.0", 1)])!.Id);
        Assert.Null(ExtensionSource.Newest([]));
    }

    [Fact]
    public void Jedes_Repository_hat_eine_eigene_Kennung()
    {
        Assert.Equal(ExtensionSourceSettings.IdOf("Name/Repository"), ExtensionSourceSettings.IdOf("name/repository"));
        Assert.NotEqual(ExtensionSourceSettings.IdOf("name/eins"), ExtensionSourceSettings.IdOf("name/zwei"));
        // Die Kennung steht im Dateinamen und im Namen der Einstellung.
        Assert.Matches("^[0-9a-f]{16}$", ExtensionSourceSettings.IdOf("name/eins"));
    }

    [Theory]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdef", true)]
    [InlineData("kurz", false)]
    [InlineData("ghp_0123456789012345\r\nX: y", false)]
    public void Token(string value, bool ok) => Assert.Equal(ok, ExtensionSource.IsToken(value));

    // ---- Server ----

    [Fact]
    public void Unbekannte_Quellen_verschwinden_aus_dem_Stand()
    {
        var catalog = new ExtensionCatalog(null!, null!, null!, new Bastion.Server.Agents.InventorySettings(), null!, null!);
        AppVersionDto a = new("A", "a", "1", "2", "winget"), b = new("B", "b", "1", "2", "muster");
        var health = catalog.Known(new AgentHealthDto(null, null, null, null) { AppUpdateList = [a, b], AppUpdates = 2 });
        Assert.Equal((1, "winget"), (health.AppUpdates, Assert.Single(health.AppUpdateList!).Source));
        var clean = new AgentHealthDto(null, null, null, null) { AppUpdateList = [a] };
        Assert.Same(clean, catalog.Known(clean));

        var state = catalog.Known(new UpdateStateDto(null, null, [new("w", "Windows", null, null, null, null, "available", null, false), new("muster:b", "B", null, null, null, null, "available", null, false, "muster")], [],
            null, 0, null, null, false, true, [a, b], ["winget", "muster"], ["muster"],
            Extras: [new("docker:x", "X", "docker", null, null), new("sparkle:y", "Y", "sparkle", null, null), new("takeover:muster/c", "C", "without:muster", "1", "2", "takeover")],
            Failures: [new("firmware:z", "Z", "firmware", null, null, null), new("muster:b", "B", "muster", null, null, null)], Matches: [new("muster", "p", "c", "C", "1", "2", true, true)]));
        Assert.Equal("w", Assert.Single(state.Available).Id);
        Assert.Equal(["winget"], state.Managers!);
        Assert.Empty(state.Installable!);
        Assert.Equal(["docker", "sparkle"], state.Extras!.Select(x => x.Source));
        Assert.Equal("firmware", Assert.Single(state.Failures!).Source);
        Assert.Empty(state.Matches!);
    }

    [Fact]
    public void Erkennt_geaenderte_Bedingungen()
    {
        Assert.Equal(ExtensionCatalog.NoticeHash(Manifest), ExtensionCatalog.NoticeHash(Manifest with { Version = "2.0.0" }));
        Assert.NotEqual(ExtensionCatalog.NoticeHash(Manifest), ExtensionCatalog.NoticeHash(Manifest with { Notice = Manifest.Notice! with { Text = "Neu." } }));
    }

    [Fact]
    public void Stand_je_Geraet()
    {
        var extension = new InstalledExtension(new("muster", "Muster-Quelle", "1.1.0", true, DateTimeOffset.UtcNow, "x"), new ExtensionPackage(Manifest, [], ""), null);
        ExtensionsModel.DeviceRow Row(string agent, bool online, ExtensionStatusDto? status, string? newer = null) => ExtensionsModel.Row(Guid.Empty, "PC", null, agent, online, extension, status, newer);
        Assert.Equal("Agent zu alt", Row("0.68.0", true, null).State);
        Assert.Equal(("Folgt beim nächsten Verbinden", "Offline"), (Row("0.69.0", false, null).Extension, Row("0.69.0", false, null).State));
        Assert.Equal("Nicht installiert", Row("0.69.0", true, new("muster", "1.1.0", null)).State);
        Assert.Equal(("1.0.0, 1.1.0 folgt", "2.6.0 steht an"), (Row("0.69.0", true, new("muster", "1.0.0", "2.5.0")).Extension, Row("0.69.0", true, new("muster", "1.0.0", "2.5.0"), "2.6.0").State));
        Assert.Contains("automatisch von 2.5.0", Row("0.69.0", true, new("muster", "1.1.0", "2.6.0", SelfUpdatedUtc: DateTimeOffset.UtcNow, SelfUpdatedFrom: "2.5.0")).Hint);
        Assert.Equal(("Fehler", "Kaputt."), (Row("0.69.0", true, new("muster", null, null, "Kaputt.")).State, Row("0.69.0", true, new("muster", null, null, "Kaputt.")).Hint));
    }

    // ---- Agent ----

    private sealed class Source : IPackageSource
    {
        public IReadOnlyList<SourceProgram> Seen = [];
        public string? InstalledVersion => "2.0";
        public Task<string?> SetupAsync(IPackageHost host) => Task.FromResult<string?>(null);
        public Task<IReadOnlyList<SourcePackage>> ListAsync(IPackageHost host) => Task.FromResult<IReadOnlyList<SourcePackage>>([new("muster", "muster", "2.0", null, null), new("git", "git", "1", "2", null), new("a & calc", "x", "1", "2", null)]);
        public Task<IReadOnlyList<SourcePackage>> SearchAsync(IPackageHost host, string text) => ListAsync(host);
        public Task<IReadOnlyList<string>> VersionsAsync(IPackageHost host, string package) => Task.FromResult<IReadOnlyList<string>>(["1.0", "x;y"]);
        public SourceCommand? Command(string verb, string package, string? version, IReadOnlyList<string> more) => new("muster.exe", [verb, package, version ?? "neueste", .. more], [0, 3010]);
        public Task<SourceComparison> CompareAsync(IPackageHost host, IReadOnlyList<SourcePackage> packages)
        {
            Seen = host.Programs();
            return Task.FromResult(new SourceComparison([new("p1", "editor", "Editor", "1.0", "2.0", true, true, false, "Editor"), new("p2", "../x", "X", "1", "2", true, true, false, null)], null));
        }
        public Task<string?> AdoptAsync(IPackageHost host, string package, IReadOnlyList<SourcePackage> packages) => Task.FromResult<string?>($"{package}, {packages.Count}");
    }

    [Fact]
    public async Task Der_Agent_nutzt_die_Quelle_ueber_die_Schnittstelle()
    {
        var inner = new Source();
        SoftwareDto Program(string id, string name, string scope) => new(id, name, "1.0", null, null, "exe", scope, null, null, null, true);
        var source = new PackageSource(Manifest, "", inner, _folder, () => [Program("p1", "Editor", "machine"), Program("p3", "Mozilla Firefox (x64 de)", "user")]);
        Assert.Equal(["git"], (await source.ListAsync()).Select(a => a.Id)); // sich selbst nur, wenn veraltet; ungültige Kennungen nie
        var command = source.Command("install", "git", null, ["--force"])!;
        Assert.Equal("install git neueste --force", string.Join(' ', command.Args));

        AppVersionDto[] apps = [new("Mozilla Firefox (x64 de)", "Mozilla.Firefox", "1", null, "winget"), new("Editor", "Editor", "1", null, "winget", Note: "geht nicht"), new("git", "git", "1", "2", "muster")];
        var (matches, _) = await source.CompareAsync(apps);
        Assert.Equal([false, true], inner.Seen.Select(p => p.UpdatedElsewhere));
        Assert.Equal([true, false], inner.Seen.Select(p => p.AllUsers));
        Assert.Equal(("muster", "editor"), (Assert.Single(matches).Source, matches[0].Package));
        Assert.Equal("editor, 1", await source.AdoptAsync("editor", apps));

        source.SelfUpdated("1.9");
        Assert.Equal("1.9", new PackageSource(Manifest, "", inner, _folder, () => []).Status.SelfUpdatedFrom);
        Assert.False(AppManagers.ValidId("muster:git")); // ohne geladene Erweiterung
    }
}
