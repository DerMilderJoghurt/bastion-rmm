using Bastion.Server.Recent;
using Bastion.Server.Users;

namespace Bastion.Tests;

public class ProfileAndSetupTests
{
    [Fact]
    public void RemotePrefs_KeepOnlyKnownValues()
    {
        var p = RemotePrefs.Parse("""{"size":"720","quality":"99","fps":"30","codec":"<b>","bitrate":"4000","hideCursor":true,"declutter":true,"fremd":1}""")!;
        Assert.Equal(("720", "60", "30", "auto", "4000"), (p.Size, p.Quality, p.Fps, p.Codec, p.Bitrate));
        Assert.True(p is { HideCursor: true, Declutter: true, Clipboard: true, OneToOne: false, Shortcuts: false });
        Assert.Contains("\"hideCursor\":true", p.ToJson()); // dieselben Namen wie in remote.js
        Assert.Null(RemotePrefs.Parse(null));
        Assert.Null(RemotePrefs.Parse("kein JSON"));
    }

    [Theory]
    [InlineData("Europe/Berlin", true)] [InlineData("UTC", true)] [InlineData("America/Argentina/Buenos_Aires", true)]
    [InlineData("Europe/Nirgendwo", false)] [InlineData("../../etc/passwd", false)] [InlineData("", false)] [InlineData(null, false)]
    public void TimeZone_MustExist(string? id, bool valid) => Assert.Equal(valid, ServerTimeZone.IsValid(id));
}
