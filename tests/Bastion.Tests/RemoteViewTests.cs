using Bastion.Agent.Remote;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class RemoteViewTests
{
    private static ScreenFrame Frame(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                px[i] = (byte)(x < w / 2 ? 200 : 20); // linke Hälfte blau-lastig
                px[i + 3] = 255;
            }
        return new ScreenFrame(px, w, h, w * 4);
    }

    [Fact]
    public void FullFrameWithoutScalingIsUnchanged()
    {
        var t = new ViewTransform();
        var f = Frame(200, 100);
        var r = t.Apply(f, null, 0);
        Assert.Same(f.Pixels, r.Pixels);
        Assert.Equal((150, 50), t.ToSource(150, 50));
    }

    [Fact]
    public void CropsToMonitorAndMapsBack()
    {
        var t = new ViewTransform();
        var r = t.Apply(Frame(200, 100), new RemoteMonitor(1, "2", 100, 0, 100, 100, false), 0);
        Assert.Equal((100, 100), (r.Width, r.Height));
        Assert.Equal(20, r.Pixels[0]); // rechte Hälfte
        Assert.Equal((110, 5), t.ToSource(10, 5));
    }

    [Fact]
    public void ScalesDownToMaxHeight()
    {
        var t = new ViewTransform();
        var r = t.Apply(Frame(400, 200), null, 100);
        Assert.Equal((200, 100), (r.Width, r.Height));
        Assert.Equal((398, 198), t.ToSource(199, 99));
        Assert.InRange(r.Pixels[0], 150, 255);
    }

    [Theory]
    [InlineData(RemoteDesktopProtocol.FrameAck, true)]
    [InlineData(RemoteDesktopProtocol.SelectMonitor, true)]
    [InlineData(RemoteDesktopProtocol.Key, false)]
    [InlineData(RemoteDesktopProtocol.ClipboardSet, false)]
    [InlineData(RemoteDesktopProtocol.TypeText, false)]
    [InlineData(RemoteDesktopProtocol.SetResolution, false)]
    [InlineData(RemoteDesktopProtocol.Declutter, false)]
    [InlineData(RemoteDesktopProtocol.ClipboardSync, false)]
    [InlineData(RemoteDesktopProtocol.LockScreen, false)]
    [InlineData(RemoteDesktopProtocol.InputLock, false)]
    public void ViewOnlyFilter(byte type, bool allowed) => Assert.Equal(allowed, RemoteDesktopProtocol.IsViewOnlyAllowed(type));

    /// <summary>Kommt links ein Monitor dazu, rückt der gezeigte in der Liste weiter. Das Bild bleibt trotzdem bei ihm.</summary>
    [Fact]
    public void SelectedMonitorIsFollowed()
    {
        static RemoteMonitor M(int index, string id, bool primary = false) => new(index, $"Monitor {index + 1}", 0, 0, 100, 100, primary, id);
        RemoteMonitor[] two = [M(0, "haupt", true), M(1, "rechts")], three = [M(0, "haupt", true), M(1, "links"), M(2, "rechts")];
        Assert.Equal(2, HelperSession.Follow(1, two, three));
        Assert.Equal(1, HelperSession.Follow(2, three, two));
        Assert.Equal(0, HelperSession.Follow(1, three, two));  // abgesteckt: weiter auf dem Hauptmonitor
        Assert.Equal(-1, HelperSession.Follow(-1, two, three)); // alle bleiben alle
        Assert.Equal(1, HelperSession.Follow(1, [], two));
        Assert.Equal(0, HelperSession.Follow(9, two, two));
    }
}
