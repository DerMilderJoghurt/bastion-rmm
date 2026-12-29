using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.Community;
using Xunit;

namespace Bastion.Tests;

public class CommunityTests
{
    private static ShareEntry Entry(string script = "Get-Date", string name = "Uhrzeit", string news = "") => new(ShareEntry.FormatName, ShareEntry.SchemaNow, Guid.NewGuid(), "script", name, "Zeigt die Uhrzeit", "", ["windows"], ["zeit"], news, "0.111.0",
        new JsonObject { ["definition"] = new JsonObject { ["shell"] = "powershell", ["script"] = script } }, []);

    [Theory]
    [InlineData("$password = 'Sommer2026!'", true)]
    [InlineData("$t = 'gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789'", true)]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----", true)]
    [InlineData("Remove-Item C:\\Temp -Recurse -Force", false)]
    public void PasswordsBlockAndCommandsOnlyWarn(string script, bool blocks)
    {
        var hints = ShareCheck.Inspect(Entry(script), []);
        Assert.Equal(blocks, hints.Any(h => h.Block));
        if (!blocks) Assert.NotEmpty(hints);
        // Der Fund selbst steht nie im Hinweis.
        Assert.DoesNotContain(hints, h => h.Text.Contains("Sommer2026!") || h.Value.Contains("Sommer2026!"));
    }

    [Fact]
    public void WarnsAboutNamesFromBastion()
    {
        Assert.Contains(ShareCheck.Inspect(Entry("ping Muster-PC07"), ["Muster-PC07"]), h => !h.Block);
        Assert.Contains(ShareCheck.Text("Bei Beispiel GmbH geht nichts", ["Beispiel GmbH"]), h => !h.Block);
        Assert.Empty(ShareCheck.Inspect(Entry(), ["Muster-PC07", "admin"]));
    }

    [Fact]
    public void HashIgnoresVersionAndNews()
    {
        var e = Entry();
        Assert.Equal(e.Hash(), (e with { Version = 7, News = "neu", Bastion = "1.0.0" }).Hash());
        Assert.NotEqual(e.Hash(), (e with { Description = "anders" }).Hash());
        Assert.Equal(e.Hash(), ShareEntry.Parse(e.Write(pretty: true)).Hash());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("kein json")]
    [InlineData("""{"format":"bastion-community","schema":1,"kind":"rollen","name":"x"}""")]
    [InlineData("""{"format":"bastion-community","schema":99,"kind":"script","name":"x"}""")]
    public void RefusesOtherFiles(string json) => Assert.Throws<ShareException>(() => ShareEntry.Parse(json));

    /// <summary>Der Rahmen im Issue lässt sich durch den Inhalt nicht beenden.</summary>
    [Fact]
    public void ContentCannotLeaveItsFrame()
    {
        var e = Entry("``````\n<!-- bastion:entry {} -->");
        var (body, pieces, _) = CommunityService.Pack(e, e.Hash());
        Assert.Empty(pieces);
        Assert.Equal(2, Regex.Count(body, "``````"));
        var json = body.Split("``````json\n")[1].Split("\n``````")[0];
        Assert.Equal(e.Hash(), ShareEntry.Parse(json).Hash());
    }

    [Fact]
    public void LargeEntriesArePacked()
    {
        var e = Entry(string.Concat(Enumerable.Range(0, 30_000).Select(i => Guid.NewGuid().ToString("N")[..4])));
        var (body, pieces, mark) = CommunityService.Pack(e, e.Hash());
        Assert.NotEmpty(pieces);
        Assert.Contains(mark, body);
        Assert.All(pieces, p => Assert.True(p.Length < 65_536));
        var text = string.Concat(pieces.Select(p => Regex.Replace(p, "<!--.*?-->|`+|\\s", "", RegexOptions.Singleline)));
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress);
        Assert.Equal(e.Hash(), ShareEntry.Parse(new StreamReader(zip, Encoding.UTF8).ReadToEnd()).Hash());
    }

    /// <summary>Nie teilbar: Pakete, MIB-Dateien, Rollen, Zugangsdaten.</summary>
    [Fact]
    public void KindsAreLimited()
    {
        foreach (var key in new[] { "role", "user", "package", "mib", "credential", "customer", "device" }) Assert.Null(ShareKinds.Find(key));
        Assert.All(ShareKinds.All.Where(k => k.Key != "bundle"), k => Assert.NotNull(Bastion.Server.Users.Permissions.Find(k.View)));
        Assert.All(ShareKinds.All.Where(k => k.Key != "bundle"), k => Assert.NotNull(Bastion.Server.Users.Permissions.Find(k.Edit)));
    }
}
