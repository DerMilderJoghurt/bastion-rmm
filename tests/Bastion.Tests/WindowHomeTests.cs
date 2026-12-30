using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class WindowHomeTests
{
    [Theory]
    [InlineData("https://hilfe.example.com/a?b=c", true)]
    [InlineData("http://intranet", true)]
    [InlineData("mailto:it@example.com", true)]
    [InlineData("tel:+4900000", true)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-settings:windowsupdate", false)]
    [InlineData("\\\\server\\share", false)]
    [InlineData("", false)]
    public void Links_open_only_known_kinds(string url, bool fine) => Assert.Equal(fine, WindowPosts.CleanUrl(url) is not null);

    [Fact]
    public void Lights_follow_disk_and_restart()
    {
        const long gib = 1L << 30;
        static string State(long free, long total) => Assert.Single(WindowHome.Lights(null, [new("C:", "Windows", "NTFS", total, free, true)], false)).State;
        Assert.Equal(WindowLights.Ok, State(80 * gib, 1000 * gib)); // 8 %, aber noch viel Platz
        Assert.Equal(WindowLights.Warn, State(20 * gib, 250 * gib));
        Assert.Equal(WindowLights.Bad, State(1 * gib, 250 * gib));
        Assert.Empty(WindowHome.Lights(null, [], true)); // Ohne Meldung vom Gerät keine Zeile
    }

    [Fact]
    public void Parts_switch_off_one_by_one()
    {
        var all = new InterfaceRule { Enabled = true, Sections = ["home"] };
        Assert.All(WindowParts.All, p => Assert.True(InterfaceRule.Parse(all.ToJson())!.Shows(p)));
        var some = InterfaceRule.Parse((all with { Home = [WindowParts.Notes] }).ToJson())!;
        Assert.True(some.Shows(WindowParts.Notes));
        Assert.False(some.Shows(WindowParts.Photo));
    }

    [Fact]
    public void Notice_can_be_urgent_and_older_agents_ignore_it()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new NoticeDto(Guid.NewGuid(), "a", "b", 0, false, [], "", "", "", null, DateTimeOffset.UtcNow, true), System.Text.Json.JsonSerializerOptions.Web);
        Assert.Contains("\"urgent\":true", json);
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<NoticeDto>(json.Replace(",\"urgent\":true", ""), System.Text.Json.JsonSerializerOptions.Web)!.Urgent);
    }
}
