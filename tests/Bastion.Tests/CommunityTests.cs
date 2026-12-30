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

    /// <summary>„checked“ ist im Verzeichnis leer, solange niemand geprüft hat. Der Eintrag darf deshalb nicht verschwinden.</summary>
    [Fact]
    public void Recommended_checked_and_risks_come_from_the_list()
    {
        static string Entry(string key, string more) => $$"""{"key":"1/{{key}}","id":"{{Guid.NewGuid()}}","kind":"script","name":"{{key}}","hash":"{{new string('a', 64)}}"{{more}}}""";
        var list = CommunityLists.Items($$"""{"entries":[{{Entry("a", ",\"pinned\":true,\"checked\":\"2026-12-29T10:00:00Z\",\"risks\":[\"läuft in einem versteckten Fenster\",\"\"]")}},{{Entry("b", ",\"checked\":\"\",\"risks\":[]")}},{{Entry("c", "")}}]}""");
        Assert.Equal(3, list.Count);
        Assert.True(list[0].Pinned);
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero), list[0].CheckedUtc);
        Assert.Equal(["läuft in einem versteckten Fenster"], list[0].Risks);
        Assert.Null(list[1].CheckedUtc);
        Assert.False(list[2].Pinned);
        Assert.Equal(list[0].CheckedUtc, CommunityLists.Items(CommunityLists.Write(list))[0].CheckedUtc);
    }

    [Theory]
    [InlineData("""{"text":"Hallo","at":"x","until":"2026-12-29"}""", true)]
    [InlineData("""{"text":"Hallo","until":"2026-12-28"}""", false)]
    [InlineData("""{"text":"Hallo","until":""}""", true)]
    [InlineData("""{"text":"","until":""}""", false)]
    [InlineData("kaputt", false)]
    [InlineData(null, false)]
    public void The_last_day_of_a_notice_still_counts(string? json, bool open) => Assert.Equal(open, CommunityNotice.Read(json).IsOpen(new(2026, 12, 29)));
}
