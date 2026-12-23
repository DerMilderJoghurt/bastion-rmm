#pragma warning disable CA1416 // hier wird nur gerechnet und gelesen, dafür braucht es das System nicht
using System.Text;
using Bastion.Agent.Remote.Linux;
using Bastion.Agent.Remote.Mac;

namespace Bastion.Tests;

/// <summary>Fernwartung unter Linux und auf dem Mac (ab Agent 0.61.0), soweit es ohne Bildschirm geht.</summary>
public sealed class RemoteUnixTests
{
    [Fact]
    public void X_server_is_read_from_its_command_line()
    {
        var gdm = XServer.Parse("/usr/lib/xorg/Xorg vt2 -displayfd 3 -auth /run/user/1000/gdm/Xauthority -nolisten tcp".Split(' '), 1000)!;
        Assert.Equal(("", "/run/user/1000/gdm/Xauthority", 2), (gdm.Display, gdm.Auth, gdm.Vt));
        var light = XServer.Parse("/usr/lib/xorg/Xorg -core :0 -seat seat0 -auth /var/run/lightdm/root/:0 -nolisten tcp vt7 -novtswitch".Split(' '), 0)!;
        Assert.Equal((":0", "/var/run/lightdm/root/:0", 7), (light.Display, light.Auth, light.Vt));
        Assert.Null(XServer.Parse(["/usr/bin/Xwayland", ":0"], 1000));
        Assert.Null(XServer.Parse([], 0));
    }

    [Fact]
    public void Visible_screen_comes_first()
    {
        XServer S(string display, int vt, string program = "Xorg") => new(display, null, vt, 1000, program);
        Assert.Equal(":1", XServer.Choose([S(":0", 7), S(":1", 2), S(":5", 0, "Xvnc")], 2)!.Display);
        Assert.Equal(":5", XServer.Choose([S(":0", 7), S(":9", 0, "Xvfb"), S(":5", 0, "Xvnc")], 1)!.Display);
        Assert.Null(XServer.Choose([S("", 2)], 2));
    }

    [Fact]
    public void Session_of_logind()
    {
        var s = LinuxSession.Parse("4", "User=1000\nName=erika\nType=wayland\nClass=user\nActive=yes\nLeader=1234\n")!;
        Assert.Equal(new LinuxSession("4", 1000, "erika", "wayland", "user", true, 1234), s);
        Assert.Null(LinuxSession.Parse("4", "Name=erika"));
    }

    [Fact]
    public void Resolutions_of_xrandr()
    {
        var o = X11Screen.Parse("""
            Screen 0: minimum 320 x 200, current 1920 x 1080, maximum 16384 x 16384
            HDMI-1 connected primary 1920x1080+0+0 (normal left inverted right x axis y axis) 527mm x 296mm
               1920x1080     60.00*+  50.00    59.94
               1280x720      60.00    50.00
            DP-1 disconnected (normal left inverted right x axis y axis)
            """);
        var hdmi = Assert.Single(o);
        Assert.True(hdmi.Primary);
        Assert.Equal(2, hdmi.Modes.Count);
    }

    [Theory]
    [InlineData("KeyA", 30)]
    [InlineData("AltRight", 100)]
    [InlineData("ArrowUp", 103)]
    [InlineData("MetaLeft", 125)]
    [InlineData("IntlBackslash", 86)]
    [InlineData("Quatsch", 0)]
    public void Linux_key_numbers(string code, int key) => Assert.Equal(key, LinuxKeys.Of(code));

    [Fact]
    public void Characters_are_found_in_the_layout()
    {
        // Deutsch: „q Q“ mit @ auf AltGr und „ß ?“ mit Backslash auf AltGr, je sechs Spalten.
        nuint[] map = ['q', 'Q', 'q', 'Q', '@', 0, 0xDF, '?', 0xDF, '?', '\\', 0];
        var keys = X11Input.Layout(map, 6, 24, 0);
        Assert.Equal((24u, 0), keys['q']);
        Assert.Equal((24u, 1), keys['Q']);
        Assert.Equal((24u, 2), keys['@']);
        Assert.Equal((25u, 1), keys['?']);
        Assert.Equal((nuint)0x20AC, X11Input.KeySym(new Rune('€')));
        Assert.Equal((nuint)0x01000451, X11Input.KeySym(new Rune('ё')));
        Assert.Equal((nuint)0xFF0D, X11Input.KeySym(new Rune('\n')));
    }

    [Fact]
    public void Pipewire_objects_can_be_read_back()
    {
        var pod = Pod.Object(Pod.FormatObject, Pod.EnumFormat, (Pod.MediaType, Pod.Id(2)), (Pod.VideoFormat, Pod.IdOf(Pod.Bgrx, Pod.Bgra)), (Pod.VideoSize, Pod.SizeRange((1280, 800), (1, 1), (8192, 8192))));
        Assert.Equal(0, pod.Length % 8);
        Assert.Equal([2u], Pod.Find(pod, Pod.MediaType)!);
        Assert.Equal(Pod.Bgrx, Pod.Find(pod, Pod.VideoFormat)![0]);
        Assert.Equal([1280u, 800u], Pod.Find(pod, Pod.VideoSize)!);
        Assert.Null(Pod.Find(pod, Pod.VideoRate));
        Assert.Null(Pod.Find(pod.AsSpan(0, 20), Pod.VideoSize)); // abgeschnitten
        Assert.Null(Pod.Find([], Pod.VideoSize));
    }

    [Fact]
    public void Wayland_monitors_with_different_scales()
    {
        // Links ein Bildschirm mit 200 %, rechts einer mit 100 %: beide werden gleich fein.
        var (areas, width, height) = WaylandScreen.Arrange([(0, 0, 1280, 800, 2560, 1600), (1280, 0, 1024, 768, 1024, 768)]);
        Assert.Equal((4608, 1600), (width, height));
        Assert.Equal(2560, areas[1].X);
        Assert.Equal((2048, 1536), (areas[1].Width, areas[1].Height));
        // Einer links vom Hauptbildschirm hat negative Koordinaten.
        Assert.Equal(1024, WaylandScreen.Arrange([(0, 0, 1280, 800, 1280, 800), (-1024, 0, 1024, 768, 1024, 768)]).Areas[0].X);
    }

    [Fact]
    public void Cursor_is_cut_off_at_the_edge()
    {
        var pixels = new byte[4 * 4 * 4];
        var cursor = new WaylandCursor(0, 0, Enumerable.Repeat((byte)255, 2 * 2 * 4).ToArray(), 2, 2, 0, 0);
        WaylandScreen.Blend(pixels, 4, 4, cursor, 3, 3);
        WaylandScreen.Blend(pixels, 4, 4, cursor, -1, -1);
        Assert.Equal(2, Enumerable.Range(0, 16).Count(i => pixels[i * 4] == 255));
        Assert.Equal(255, pixels[0]);
        Assert.Equal(255, pixels[15 * 4]);
    }

    // ---- Mac ----
    [Fact]
    public void Mac_screens_form_one_picture()
    {
        MacDisplay retina = new(1, new(0, 0, 1512, 982), 2, true), left = new(2, new(-1920, -98, 1920, 1080), 1, false);
        Assert.Equal((0, 0, 2, 3024, 1964), MacScreen.Layout([retina]));
        var (x, y, scale, width, height) = MacScreen.Layout([retina, left]);
        Assert.Equal((-1920, -98, 2, 6864, 2160), (x, y, scale, width, height));
        // CoreGraphics zählt von unten: Der linke Bildschirm füllt die ganze Höhe, der rechte steht auf der Unterkante.
        Assert.Equal(new CGRect(0, 0, 3840, 2160), MacScreen.Place(left.Bounds, x, y, scale, height));
        Assert.Equal(new CGRect(3840, 0, 3024, 1964), MacScreen.Place(retina.Bounds, x, y, scale, height));
        var monitors = MacScreen.Monitors([retina, left]);
        Assert.Equal((3840, 196, 3024, 1964, true), (monitors[0].X, monitors[0].Y, monitors[0].Width, monitors[0].Height, monitors[0].Primary));
        // Zu groß: dann ohne die doppelte Feinheit.
        Assert.Equal(1, MacScreen.Layout([new(1, new(0, 0, 3008, 1692), 2, true), new(2, new(3008, 0, 3008, 1692), 2, false)]).Scale);
    }

    [Fact]
    public void Mac_counts_clicks_itself()
    {
        var first = (Time: 1000L, Button: 0, At: new CGPoint(10, 10), Count: 1);
        Assert.Equal(1, MacInput.NextClick(default, 1000, 0, new(10, 10)));
        Assert.Equal(2, MacInput.NextClick(first, 1300, 0, new(12, 9)));
        Assert.Equal(1, MacInput.NextClick(first, 1600, 0, new(10, 10)));
        Assert.Equal(1, MacInput.NextClick(first, 1300, 2, new(10, 10)));
        Assert.Equal(1, MacInput.NextClick(first, 1300, 0, new(30, 10)));
    }

    [Theory]
    [InlineData("15.6.1", "„Bedienungshilfen“")]
    [InlineData("27.2.1", "„Gerätesteuerung und Datenzugriff“")]
    [InlineData("27.3", "„System- und App-Schutz außer Kraft setzen“")]
    [InlineData("28.0", "„System- und App-Schutz außer Kraft setzen“")]
    public void Mac_instructions_fit_the_system(string version, string section) => Assert.Contains(section, MacPermissions.InputText(Version.Parse(version)));

    [Theory]
    [InlineData("KeyA", false, 0x00)]
    [InlineData("MetaLeft", false, 0x37)]
    [InlineData("Backquote", false, 0x32)]
    [InlineData("Backquote", true, 0x0A)]
    [InlineData("IntlBackslash", true, 0x32)]
    public void Mac_key_numbers(string code, bool iso, int key)
    {
        Assert.True(MacKeys.TryGet(code, iso, out var found));
        Assert.Equal(key, found);
    }

    [Fact]
    public void Every_key_of_the_browser_exists_on_the_mac()
    {
        foreach (var code in "Escape Digit1 Digit0 Minus Equal Backspace Tab Enter ControlLeft ControlRight ShiftLeft ShiftRight AltLeft AltRight MetaLeft MetaRight Space F1 F12 Home End PageUp PageDown Delete ArrowLeft ArrowRight ArrowUp ArrowDown Numpad0 Numpad9 NumpadEnter".Split(' ')
            .Concat(Enumerable.Range('A', 26).Select(c => $"Key{(char)c}")))
            Assert.True(MacKeys.TryGet(code, false, out _), code);
    }
}
