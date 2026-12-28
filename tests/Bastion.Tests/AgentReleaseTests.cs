using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bastion.Agent.Updates;
using Bastion.Server;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;

namespace Bastion.Tests;

/// <summary>Agent-Versionen: annehmen, testen, freigeben, aktualisieren und zurückfallen (ab 0.59.0).</summary>
public sealed class AgentReleaseTests : IDisposable
{
    private static readonly Guid TestDevice = Guid.NewGuid(), Other = Guid.NewGuid();
    private readonly string _dir = Directory.CreateTempSubdirectory("bastion-release-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static AgentRelease Release(string version, bool released, string[]? platforms = null, params Guid[] tests)
        => new(Guid.NewGuid(), version, platforms is not null, platforms?.ToHashSet(), tests.ToHashSet(), released);

    // ---- Wer bekommt was ----
    [Fact]
    public void Ungepruefte_Version_geht_nur_an_Testgeraete()
    {
        AgentRelease[] all = [Release("0.58.0", false, null, TestDevice), Release("0.57.0", true)];
        Assert.Equal("0.58.0", AgentReleases.Pick(all, TestDevice, "win-x64")!.Version);
        Assert.Equal("0.57.0", AgentReleases.Pick(all, Other, "win-x64")!.Version);
        Assert.Null(AgentReleases.Pick([Release("0.58.0", false)], Other, "win-x64"));
    }

    [Fact]
    public void Paket_ohne_die_Plattform_wird_uebergangen()
    {
        AgentRelease[] all = [Release("0.58.0", true, ["win-x64"]), Release("0.57.0", true)];
        Assert.Equal("0.58.0", AgentReleases.Pick(all, Other, "win-x64")!.Version);
        Assert.Equal("0.57.0", AgentReleases.Pick(all, Other, "osx-arm64")!.Version);
    }

    [Theory]
    [InlineData(null, null, true, "Aktuell")]
    [InlineData("0.58.0", null, true, "Ausstehend")]
    [InlineData("0.58.0", null, false, "Wartet auf Gerät")]
    [InlineData("0.58.0", AgentUpdateStage.Testing, true, "Testet Verbindung")]
    [InlineData("0.58.0", AgentUpdateStage.Failed, true, "Fehlgeschlagen")]
    [InlineData("0.58.0", AgentUpdateStage.RolledBack, false, "Zurückgesetzt")]
    [InlineData("0.59.0", AgentUpdateStage.RolledBack, true, "Ausstehend")] // neue Version, alter Fehler zählt nicht mehr
    public void Anzeige_je_Geraet(string? target, string? stage, bool online, string expected)
    {
        var now = DateTimeOffset.UtcNow;
        var last = stage is null ? null : new AgentUpdateStatus("0.58.0", stage, null, now.AddMinutes(-1));
        Assert.Equal(expected, AgentUpdateStatus.Show(target, last, online, now).Text);
        if (stage == AgentUpdateStage.Testing) Assert.Equal("Ausstehend", AgentUpdateStatus.Show(target, last, online, now.AddHours(1)).Text);
    }

    [Fact]
    public void Recht_gilt_global() => Assert.All(Permissions.All.Where(p => p.Old == "agents.release"), p => Assert.True(p.Global));

    [Fact]
    public void Automatisch_freigegeben_wird_nur_was_keinen_Menschen_braucht()
    {
        static AgentReleaseEntity R(string version, string source, bool released = false, bool withdrawn = false)
            => new() { Version = version, Source = source, ReleasedUtc = released ? DateTimeOffset.UtcNow : null, WithdrawnUtc = withdrawn ? DateTimeOffset.UtcNow : null };
        const string git = AgentReleaseEntity.FromGitHub, image = AgentReleaseEntity.FromImage, upload = AgentReleaseEntity.FromUpload;
        static string? Next(string[] failed, params AgentReleaseEntity[] all) => AgentRollout.Next(all, failed.ToHashSet())?.Version;

        Assert.Equal("0.60.0", Next([], R("0.57.0", image), R("0.60.0", git), R("0.59.0", git, released: true)));
        Assert.Equal("0.57.0", Next([], R("0.57.0", image)));
        Assert.Null(Next([], R("0.58.0", upload)));
        Assert.Null(Next([], R("0.58.0", git, withdrawn: true)));
        Assert.Null(Next(["0.58.0"], R("0.58.0", git)));
        Assert.Equal("0.57.0", Next(["0.58.0"], R("0.58.0", git), R("0.57.0", image)));
        Assert.Null(Next([], R("0.57.0", image), R("0.59.0", git, released: true))); // nie hinter die freigegebene zurück
    }

    // ---- Paket annehmen ----
    [Theory]
    [InlineData("abc", false)]
    [InlineData(null, false)]
    [InlineData("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855  bastion-agent-0.58.0.zip", true)]
    [InlineData("g3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", false)]
    public void Pruefsumme_aus_der_Zwischenablage(string? value, bool ok) => Assert.Equal(ok, AgentPackageUpload.NormalizeHash(value) is not null);

    private static AgentPackageManifest Manifest(string version = "0.58.0", string kind = "agent", int format = 1, string? min = "0.59.0", string rid = "linux-x64")
        => new(format, kind, version, min, null, new() { [rid] = new string('a', 64) });

    [Fact]
    public void Manifest_wird_geprueft()
    {
        AgentPackageUpload.Validate(Manifest(), "0.59.0");
        AgentPackageManifest[] bad = [Manifest("../../etc"), Manifest("0.58.0/.."), Manifest(kind: "sensor"), Manifest(format: 2), Manifest(min: "0.60.0"), Manifest(rid: "../x")];
        Assert.All(bad, m => Assert.Throws<AgentPackageException>(() => AgentPackageUpload.Validate(m, "0.59.0")));
    }

    private string Bundle(string program, bool wrongHash = false)
    {
        var tar = new MemoryStream();
        using (var gz = new GZipStream(tar, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gz))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./" + program) { DataStream = new MemoryStream([1, 2, 3]) });
        var hash = wrongHash ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(tar.ToArray()));
        var path = Path.Combine(_dir, Guid.NewGuid() + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var s = zip.CreateEntry("manifest.json").Open()) s.Write(Encoding.UTF8.GetBytes($$$"""{"format":1,"kind":"agent","version":"0.58.0","files":{"linux-x64":"{{{hash}}}"}}"""));
        using (var s = zip.CreateEntry("bastion-agent-linux-x64.tar.gz").Open()) s.Write(tar.ToArray());
        return path;
    }

    [Fact]
    public async Task Inhalt_muss_ein_Agent_mit_passender_Pruefsumme_sein()
    {
        Assert.Equal("0.58.0", (await AgentPackageUpload.ExtractAsync(Bundle("bastion-agent"), Path.Combine(_dir, "a"), "0.59.0", default)).Version);
        Assert.True(File.Exists(Path.Combine(_dir, "a", "bastion-agent-linux-x64.tar.gz")));
        await Assert.ThrowsAsync<AgentPackageException>(() => AgentPackageUpload.ExtractAsync(Bundle("etwas-anderes"), Path.Combine(_dir, "b"), "0.59.0", default));
        await Assert.ThrowsAsync<AgentPackageException>(() => AgentPackageUpload.ExtractAsync(Bundle("bastion-agent", wrongHash: true), Path.Combine(_dir, "c"), "0.59.0", default));
        var text = Path.Combine(_dir, "kein.zip");
        await File.WriteAllTextAsync(text, "kein ZIP");
        await Assert.ThrowsAsync<AgentPackageException>(() => AgentPackageUpload.ExtractAsync(text, Path.Combine(_dir, "d"), "0.59.0", default));
    }

    [Fact]
    public async Task Veraenderte_Datei_wird_abgelehnt()
    {
        var target = Path.Combine(_dir, "x");
        await AgentPackageUpload.ReceiveAsync(new MemoryStream([1, 2, 3]), target, Convert.ToHexStringLower(SHA256.HashData([1, 2, 3])), default);
        await Assert.ThrowsAsync<AgentPackageException>(() => AgentPackageUpload.ReceiveAsync(new MemoryStream([1, 2, 4]), target, Convert.ToHexStringLower(SHA256.HashData([1, 2, 3])), default));
    }

    // ---- Paketquelle ----
    [Fact]
    public void Signatur_des_Herausgebers()
    {
        var key = Ed25519.NewPrivateKey();
        var sha = new string('a', 64);
        var good = new AgentReleaseSignature("0.58.0", sha, Convert.ToBase64String(Ed25519.Sign(key, AgentReleaseSignature.Payload("0.58.0", sha))));
        Assert.True(good.IsValid(Ed25519.PublicKeyOf(key)));
        Assert.False(good.IsValid(Ed25519.PublicKeyOf(Ed25519.NewPrivateKey())));
        Assert.False((good with { Version = "0.59.0" }).IsValid(Ed25519.PublicKeyOf(key))); // alte Datei unter neuer Nummer
        Assert.False((good with { Sha256 = new string('b', 64) }).IsValid(Ed25519.PublicKeyOf(key)));
        Assert.False((good with { Signature = "" }).IsValid(Ed25519.PublicKeyOf(key)));
        Assert.False((good with { Signature = "kein Base64" }).IsValid(Ed25519.PublicKeyOf(key)));
    }

    /// <summary>Erzeugt mit scripts/sign-agent-package.sh (OpenSSL), damit Skript und Server dasselbe Format meinen.</summary>
    [Fact]
    public void Signatur_aus_dem_Skript_passt()
    {
        var signature = JsonSerializer.Deserialize<AgentReleaseSignature>(
            """{"version": "0.57.1", "sha256": "5970998ad17f4b89a5c36d15c4c8fc48aaf7c6c8b77424e632c102fe822def06", "signature": "vheuYgAwwnPMguwuiWPYPp8oBE8UrcgUQM7wtH0h1hAnEV2wi1r+cfp8O488GybtXlD6esG49lV7xKRf/eMVAQ=="}""", JsonSerializerOptions.Web)!;
        Assert.True(signature.IsValid(AgentSourceSettings.TryKey("vhb2O5QwcXWQIljaRfAuTv8qA/kWNfwIvZ1gfnd46D4=")!));
    }

    [Fact]
    public void Neueste_Version_aus_den_Releases()
    {
        static AgentSource.GitHubRelease R(string tag, bool draft = false, bool pre = false) => new(tag, draft, pre, []);
        AgentSource.GitHubRelease[] all = [R("v0.60.0"), R("agent-v0.9.0"), R("agent-v0.58.0"), R("agent-v0.59.0", draft: true), R("agent-v0.61.0", pre: true), R("agent-vX")];
        Assert.Equal("agent-v0.58.0", AgentSource.Newest(all, ["0.57.0"])!.TagName);
        Assert.Null(AgentSource.Newest(all, ["0.57.0", "0.58.0"]));
        Assert.Null(AgentSource.Newest([], []));
    }

    [Theory]
    [InlineData("https://github.com/Beispiel/bastion-rmm.git", "Beispiel/bastion-rmm")]
    [InlineData(" Beispiel/bastion-rmm/ ", "Beispiel/bastion-rmm")]
    [InlineData("Beispiel", null)]
    [InlineData("Beispiel/..", null)]
    [InlineData("a/b/c", null)]
    [InlineData("a/b?x=1", null)]
    public void Repository_Angabe(string value, string? expected) => Assert.Equal(expected, AgentSource.NormalizeRepository(value));

    [Fact]
    public void Ohne_Schluessel_ist_die_Quelle_aus()
    {
        Assert.True(AgentSourceSettings.Default.Active); // der mitgelieferte Schlüssel ist gültig
        Assert.False(new AgentSourceSettings(true, "a/b", "").Active);
        Assert.False(new AgentSourceSettings(true, "a/b", "AAAA").Active);
        Assert.False(new AgentSourceSettings(false, "a/b", Convert.ToBase64String(new byte[32])).Active);
        Assert.True(new AgentSourceSettings(true, "a/b", Convert.ToBase64String(new byte[32])).Active);
    }

    [Fact]
    public void Suche_laeuft_im_eingestellten_Abstand()
    {
        var now = DateTimeOffset.UtcNow;
        var daily = AgentSourceSettings.Default with { IntervalHours = 24 };
        Assert.True(daily.IsDue(null, now));
        Assert.False(daily.IsDue(now.AddHours(-23), now));
        Assert.True(daily.IsDue(now.AddHours(-24), now));
        Assert.True((daily with { IntervalHours = 1 }).IsDue(now.AddHours(-23), now));
        Assert.False((daily with { Enabled = false }).IsDue(null, now));
        // Vor 0.61.0 gespeichert, ohne Intervall
        Assert.Equal(6, JsonSerializer.Deserialize<AgentSourceSettings>("""{"Enabled":true,"Repository":"a/b","PublicKey":""}""")!.IntervalHours);
        Assert.Equal([false, true, true, true, false], new[] { 0, 1, 5, 720, 721 }.Select(AgentSourceSettings.IsInterval));
        Assert.Equal(["Jede Stunde", "Alle 5 Stunden"], new[] { 1, 5 }.Select(AgentSourceSettings.Label));
    }

    // ---- Agent ----
    [Theory]
    [InlineData("trial:ok\n", 0, null)]
    [InlineData("Protokoll\ntrial:ok", 1, "Die neue Version ist beim Testen abgestürzt (Code 1).")]
    [InlineData("", 0, "Die neue Version ist beim Testen abgestürzt (Code 0).")]
    public void Ergebnis_des_Probelaufs(string output, int code, string? expected) => Assert.Equal(expected, AgentTrial.Result(output, code));

    [Fact]
    public void Wartezeit_waechst_nach_Fehlern()
        => Assert.Equal([1, 6, 24, 24], new[] { 1, 2, 3, 9 }.Select(n => (int)AgentUpdater.RetryAfter(n).TotalHours));

    [Fact]
    public void Rueckfall_stellt_die_alte_Datei_wieder_her()
    {
        var installed = Path.Combine(_dir, "bastion-agent.exe");
        File.WriteAllText(installed, "neu");
        Assert.Throws<FileNotFoundException>(() => UpdateGuard.SwapBack(installed));
        Assert.Equal("neu", File.ReadAllText(installed));

        Assert.EndsWith("bastion-agent-previous.exe", UpdateGuard.PreviousOf(installed));
        File.WriteAllText(UpdateGuard.PreviousOf(installed), "alt");
        UpdateGuard.SwapBack(installed);
        Assert.Equal("alt", File.ReadAllText(installed));
        Assert.Equal("neu", File.ReadAllText(installed + ".failed"));
        Assert.True(File.Exists(UpdateGuard.PreviousOf(installed))); // daraus läuft der Wächter gerade
    }
}
