using System.IO.Compression;
using Bastion.Agent.Updates;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Bastion.Tests;

/// <summary>PowerShell 7 und ffmpeg aus dem Internet und ihre Updates (ab 0.80.0).</summary>
public class ToolUpdateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private const string Pwsh = "https://github.com/PowerShell/PowerShell/releases/download/", Btbn = "https://github.com/BtbN/FFmpeg-Builds/releases/download/";

    private static AgentSource.GitHubRelease Release(string root, string tag, string[] files, bool draft = false, bool pre = false)
        => new(tag, draft, pre, [.. files.Select(f => new AgentSource.GitHubAsset(f, new Uri($"{root}{tag}/{f}")))]);

    [Fact]
    public void Versionen_in_der_richtigen_Reihenfolge()
    {
        Assert.Equal(["8.1.3-1018", "8.1.3", "8.1-4f1c0a9be2d3", "7.10.0", "7.6.11", "7.6.2"],
            new[] { "7.6.2", "8.1.3", "7.10.0", "8.1.3-1018", "7.6.11", "8.1-4f1c0a9be2d3" }.OrderByDescending(v => v, ToolReleases.Order));
        Assert.All(["7.6.11", "8.1.3-1018", "8.1-4f1c0a9be2d3"], v => Assert.True(ToolReleases.IsVersion(v)));
        Assert.All([null, "", "7", "../7.6.1", "7.6.1\n", "7.6.1-rc.1"], v => Assert.False(ToolReleases.IsVersion(v)));
    }

    [Theory]
    [InlineData("pwsh", Pwsh + "v7.6.11/PowerShell-7.6.11-win-x64.zip", true)]
    [InlineData("ffmpeg", Pwsh + "v7.6.11/PowerShell-7.6.11-win-x64.zip", false)]
    [InlineData("pwsh", "http://github.com/PowerShell/PowerShell/releases/download/v7/x.zip", false)]
    [InlineData("pwsh", "https://github.com.example.org/PowerShell/PowerShell/releases/download/v7/x.zip", false)]
    [InlineData("pwsh", Pwsh + "../../../../fremd/x.zip", false)]
    [InlineData("pwsh", Pwsh + "v7/x.zip?a=b", false)]
    [InlineData("connect", Pwsh + "v7/x.zip", false)]
    [InlineData("pwsh", null, false)]
    public void Nur_Adressen_des_Herausgebers_zaehlen(string tool, string? url, bool ok) => Assert.Equal(ok, ToolSources.IsOfficial(tool, url));

    [Fact]
    public void Die_neueste_fertige_Version_von_PowerShell()
    {
        string[] Files(string v) => [$"PowerShell-{v}-win-x64.zip", $"PowerShell-{v}-win-arm64.zip", "hashes.sha256"];
        var found = ToolFetcher.Newest(ToolSources.PowerShell,
        [
            Release(Pwsh, "v7.6.9", Files("7.6.9")), Release(Pwsh, "v7.6.11", Files("7.6.11")), Release(Pwsh, "v7.7.0-preview.1", Files("7.7.0-preview.1"), pre: true),
            Release(Pwsh, "v7.7.0", Files("7.7.0"), draft: true), Release(Pwsh, "v7.6.12", ["PowerShell-7.6.12-win-x64.zip"]), Release(Pwsh, "v8.0.0", Files("8.0.0")),
        ], Now)!;
        Assert.Equal(("7.6.11", 2, "hashes.sha256"), (found.Version, found.Files.Count, found.Checksums.Segments[^1]));
        Assert.Null(ToolFetcher.Newest(ToolSources.PowerShell, [], Now));
    }

    [Fact]
    public void Von_ffmpeg_zaehlt_der_letzte_Build_eines_abgeschlossenen_Monats()
    {
        string[] Files(string v) => [$"ffmpeg-n{v}-g945159fc5b-win64-lgpl-shared-8.1.zip", $"ffmpeg-n{v}-g945159fc5b-winarm64-lgpl-shared-8.1.zip", $"ffmpeg-n{v}-g945159fc5b-win64-gpl-shared-8.1.zip",
            "ffmpeg-n9.0-1-g111-win64-lgpl-shared-9.0.zip", "checksums.sha256"];
        var found = ToolFetcher.Newest(ToolSources.Ffmpeg,
            [Release(Btbn, "latest", Files("8.1.9-1")), Release(Btbn, "autobuild-2026-12-24-12-45", Files("8.1.3-1100")), Release(Btbn, "autobuild-2026-11-30-12-45", Files("8.1.3-1018")), Release(Btbn, "autobuild-2026-10-31-12-45", Files("8.1.2-900"))], Now)!;
        Assert.Equal("8.1.3-1018", found.Version);
        Assert.Equal(["win-arm64", "win-x64"], found.Files.Keys.Order());
        Assert.EndsWith("win64-lgpl-shared-8.1.zip", found.Files["win-x64"].Name);
    }

    [Fact]
    public void Pruefsummen_beider_Schreibweisen()
    {
        var (a, b) = (new string('a', 64), new string('B', 64));
        var sums = ToolFetcher.ParseSums($"{a} *PowerShell-7.6.11-win-x64.zip\r\n{b}  ffmpeg.zip\nkaputt *x.zip\n");
        Assert.Equal((2, a, b.ToLowerInvariant()), (sums.Count, sums["PowerShell-7.6.11-win-x64.zip"], sums["ffmpeg.zip"]));
        Assert.Equal((a, 12L), AgentToolSource.Parse("pwsh", $"{Pwsh}v7/x.zip {a} 12\n") is { } s ? (s.Sha256, s.SizeBytes) : default);
        Assert.Null(AgentToolSource.Parse("pwsh", $"https://example.org/x.zip {a} 12"));
        Assert.Null(AgentToolSource.Parse("pwsh", $"{Pwsh}v7/x.zip {a}"));
        Assert.Null(AgentToolSource.Parse("pwsh", null));
    }

    [Fact]
    public void Aus_dem_offiziellen_Paket_bleibt_nur_was_der_Agent_braucht()
    {
        var dir = Directory.CreateTempSubdirectory("bastion-tools-").FullName;
        try
        {
            var (official, server) = (Path.Combine(dir, "official.zip"), Path.Combine(dir, "server.zip"));
            using (var zip = ZipFile.Open(official, ZipArchiveMode.Create))
                foreach (var name in new[] { "ffmpeg-n8/", "ffmpeg-n8/LICENSE.txt", "ffmpeg-n8/bin/ffmpeg.exe", "ffmpeg-n8/bin/ffplay.exe", "ffmpeg-n8/bin/avcodec-62.dll", "ffmpeg-n8/lib/avcodec.lib", "ffmpeg-n8/doc/ffmpeg.html" })
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open())) if (!name.EndsWith('/')) w.Write(name);
            string[] expected = ["LICENSE.txt", "avcodec-62.dll", "ffmpeg.exe"];
            ToolFetcher.Repack(ToolSources.Ffmpeg, official, server);
            using (var zip = ZipFile.OpenRead(server)) Assert.Equal(expected, zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            // Aus beiden Paketen entsteht auf dem Gerät dasselbe.
            foreach (var zip in new[] { official, server })
            {
                var target = Path.Combine(dir, Path.GetFileNameWithoutExtension(zip));
                AgentToolInstaller.Extract(ToolSources.Ffmpeg, zip, target);
                Assert.Equal(expected, Directory.GetFileSystemEntries(target).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
            }
            Assert.Equal("Modules/x.psm1", ToolSources.Keep(ToolSources.PowerShell, "Modules/x.psm1"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Erst_das_Internet_dann_der_Server()
    {
        var offer = new ToolOfferDto("pwsh", "7.6.11", "win-x64", "", 1, "");
        var source = new ToolSourceDto(Pwsh + "v7.6.11/x.zip", "", 1, "");
        List<string> asked = [];
        Task Ok(string from) { asked.Add(from); return Task.CompletedTask; }
        Task Blocked() { asked.Add("internet"); throw new HttpRequestException("gesperrt"); }
        Task<string> Load(ToolSourceDto? s, Func<ToolSourceDto, Task> net) => AgentToolInstaller.LoadAsync(offer, s, net, () => Ok("server"), NullLogger.Instance, default);

        Assert.Equal(ToolStateDto.Internet, await Load(source, _ => Ok("internet")));
        Assert.Equal(["internet"], asked);
        asked.Clear();
        Assert.Equal(ToolStateDto.Server, await Load(source, _ => Blocked()));
        Assert.Equal(["internet", "server"], asked);
        asked.Clear();
        Assert.Equal(ToolStateDto.Server, await Load(null, _ => Blocked()));
        Assert.Equal(["server"], asked);
    }

    [Fact]
    public void Agent_glaubt_nur_einer_signierten_offiziellen_Quelle()
    {
        var key = Ed25519.NewPrivateKey();
        var pub = Convert.ToBase64String(Ed25519.PublicKeyOf(key));
        string Sign(string sha) => Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.ToolPayload("pwsh", "win-x64", "7.6.11", sha)));
        var (own, theirs) = (new string('a', 64), new string('b', 64));
        var source = new ToolSourceDto(Pwsh + "v7.6.11/x.zip", theirs, 1, Sign(theirs));
        var offer = new ToolOfferDto("pwsh", "7.6.11", "win-x64", own, 1, Sign(own), source);
        Assert.Equal(source, AgentToolInstaller.OfficialSource(offer, pub));
        Assert.Null(AgentToolInstaller.OfficialSource(offer with { Source = source with { Url = "https://example.org/x.zip" } }, pub));
        Assert.Null(AgentToolInstaller.OfficialSource(offer with { Source = source with { Signature = offer.Signature } }, pub));
        Assert.Null(AgentToolInstaller.OfficialSource(offer with { Version = "7.6.12" }, pub));
        Assert.Null(AgentToolInstaller.OfficialSource(offer with { Source = null }, pub));
    }

    private static ToolReleaseEntity Stored(string tool, string version, DateTimeOffset? released = null, bool withdrawn = false)
        => new() { Id = Guid.NewGuid(), Tool = tool, Version = version, ReleasedUtc = released, WithdrawnUtc = withdrawn ? Now : null };
    private static ToolRelease Usable(ToolReleaseEntity r) => new(r.Id, r.Tool, r.Version, new Dictionary<string, ToolFile> { ["win-x64"] = new("win-x64", "", 1, null) }, new HashSet<Guid>(), r.ReleasedUtc);
    private static ToolRelease Image(string tool, string version) => new(null, tool, version, new Dictionary<string, ToolFile> { ["win-x64"] = new("win-x64", "", 1, null) }, new HashSet<Guid>(), null);

    [Fact]
    public void Von_selbst_kommt_nur_die_neueste()
    {
        ToolReleaseEntity[] all = [Stored("pwsh", "7.6.12"), Stored("pwsh", "7.6.13"), Stored("ffmpeg", "8.1.3-1018")];
        List<ToolRelease> usable = [.. all.Select(Usable), Image("pwsh", "7.6.11"), Image("ffmpeg", "8.1.3-1018")];
        Assert.Equal(["PowerShell 7.6.13"], ToolUpdates.Next(all, usable, _ => false).Select(ToolUpdates.LabelOf));
        // Gescheitert oder zurückgezogen: die nächste, aber nie eine ältere als die freigegebene.
        Assert.Equal(["7.6.12"], ToolUpdates.Next(all, usable, k => k == "pwsh 7.6.13").Select(r => r.Version));
        all[1].WithdrawnUtc = Now;
        Assert.Equal(["7.6.12"], ToolUpdates.Next(all, usable, _ => false).Select(r => r.Version));
        all[1].WithdrawnUtc = null;
        all[1].ReleasedUtc = Now;
        Assert.Empty(ToolUpdates.Next(all, usable, _ => false));
    }

    [Fact]
    public void Aeltere_Versionen_raeumt_Bastion_weg()
    {
        ToolReleaseEntity[] all = [Stored("pwsh", "7.6.10", Now.AddDays(-60)), Stored("pwsh", "7.6.12", Now.AddDays(-30)), Stored("pwsh", "7.6.13", Now.AddDays(-20)), Stored("pwsh", "7.6.14", Now.AddDays(-15)), Stored("pwsh", "7.6.15", Now.AddDays(-1))];
        string[] Gone(int days, params ToolRelease[] image) => [.. ToolFetcher.Superfluous(all, [.. image, .. all.Select(Usable)], days, Now).Select(r => r.Version).Order()];
        Assert.Equal(["7.6.10", "7.6.12"], Gone(7).Select(v => v));
        Assert.Equal(["7.6.10", "7.6.12", "7.6.13"], Gone(0).Select(v => v));
        Assert.Equal(["7.6.10", "7.6.12"], Gone(365, Image("pwsh", "7.6.12")));
    }
}
