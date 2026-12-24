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

    [Fact]
    public void Places_AreKept_WhenTheRemoteSettingsAreSaved()
    {
        var saved = RemotePrefs.Parse("""{"openRemote":"overlay","openShell":"tab","openFiles":"overlay","openEvents":"tab","openRegistry":"overlay","openScan":"tab","openTunnel":"<b>","vpnNames":false,"details":"right","detailsWidth":700}""")!;
        Assert.Equal(("overlay", "tab", "window"), (saved.OpenRemote, saved.OpenShell, saved.OpenTunnel));
        var after = new RemotePrefs { Fps = "30" }.Clean().KeepOthers(saved);
        Assert.Equal(("30", "overlay", "tab", false), (after.Fps, after.OpenRemote, after.OpenShell, after.VpnNames));
        Assert.Equal(("overlay", "tab", "overlay", "tab", "window"), (after.OpenFiles, after.OpenEvents, after.OpenRegistry, after.OpenScan, after.OpenTunnel));
        Assert.Equal(("right", 700), (after.Details, after.DetailsWidth));
        Assert.Equal(("center", 0), (new RemotePrefs { Details = "<b>", DetailsWidth = 5 }.Clean().Details, new RemotePrefs { DetailsWidth = 5 }.Clean().DetailsWidth));
        var fresh = new RemotePrefs();
        Assert.All([fresh.OpenRemote, fresh.OpenShell, fresh.OpenFiles, fresh.OpenEvents, fresh.OpenRegistry, fresh.OpenScan, fresh.OpenTunnel], p => Assert.Equal("window", p));
    }

    [Theory]
    [InlineData("Europe/Berlin", true)] [InlineData("UTC", true)] [InlineData("America/Argentina/Buenos_Aires", true)]
    [InlineData("Europe/Nirgendwo", false)] [InlineData("../../etc/passwd", false)] [InlineData("", false)] [InlineData(null, false)]
    public void TimeZone_MustExist(string? id, bool valid) => Assert.Equal(valid, ServerTimeZone.IsValid(id));
}
