using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Tmds.DBus.Protocol;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Benutzer, dessen Desktop mit Wayland läuft, und die Adressen seiner Sitzung.</summary>
public sealed record WaylandUser(uint User, string Bus, string RuntimeDirectory, bool Greeter)
{
    /// <summary>Der sichtbare Wayland-Desktop. Ohne systemd-logind der erste, der läuft.</summary>
    [SupportedOSPlatform("linux")]
    public static WaylandUser? Active()
    {
        var session = LinuxSessions.Active();
        if (session is not null && session.Type != "wayland") return null;
        WaylandUser? found = null;
        foreach (var pid in LinuxDesktop.Processes())
        {
            var owner = LinuxDesktop.Owner(pid);
            if (session is not null ? owner != session.User : owner is < 1000 or >= 60000) continue;
            if (LinuxDesktop.Environment(pid) is not { } env || env.GetValueOrDefault("DBUS_SESSION_BUS_ADDRESS") is not { Length: > 0 } bus) continue;
            if (session is null && env.GetValueOrDefault("WAYLAND_DISPLAY") is not { Length: > 0 }) continue;
            found = new(owner, bus, env.GetValueOrDefault("XDG_RUNTIME_DIR") ?? $"/run/user/{owner}", session?.Class == "greeter");
            if (env.ContainsKey("WAYLAND_DISPLAY")) return found;
        }
        return found ?? (session is null ? null : new(session.User, $"unix:path=/run/user/{session.User}/bus", $"/run/user/{session.User}", session.Class == "greeter"));
    }
}

/// <summary>
/// Bus und PipeWire gehören dem Benutzer und lassen root nicht zu. Der Helfer gibt deshalb seine Rechte ab, sobald die Leitung zum
/// Dienst steht, und arbeitet als dieser Benutzer weiter. Zurück geht es nicht: Für einen anderen startet der Dienst ihn neu.
/// </summary>
[SupportedOSPlatform("linux")]
internal static unsafe partial class UserRights
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Passwd { public nint Name, Password; public uint Uid, Gid; public nint Info, Home, Shell; }

    [LibraryImport("libc")] private static partial Passwd* getpwuid(uint uid);
    [LibraryImport("libc")] private static partial int initgroups(nint name, uint gid);
    [LibraryImport("libc")] private static partial int setgid(uint gid);
    [LibraryImport("libc")] private static partial int setuid(uint uid);
    [LibraryImport("libc")] private static partial uint geteuid();

    public static uint Current => geteuid();

    public static void Become(WaylandUser user)
    {
        if (Current == user.User) return;
        if (Current != 0) X11.Leave();
        var entry = getpwuid(user.User);
        if (entry is null) throw new InvalidOperationException("Der angemeldete Benutzer ist dem System nicht bekannt.");
        Set("HOME", Marshal.PtrToStringUTF8(entry->Home) ?? "/");
        Set("XDG_RUNTIME_DIR", user.RuntimeDirectory);
        Set("DBUS_SESSION_BUS_ADDRESS", user.Bus);
        if (initgroups(entry->Name, entry->Gid) != 0 || setgid(entry->Gid) != 0 || setuid(user.User) != 0) throw new InvalidOperationException("Der Wechsel zum angemeldeten Benutzer ist gescheitert.");
    }

    private static void Set(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        X11.setenv(name, value, 1); // für die Bibliotheken, .NET führt eine eigene Liste
    }
}

/// <summary>Bild, Eingabe und Zwischenablage eines Desktops mit Wayland.</summary>
[SupportedOSPlatform("linux")]
internal sealed class WaylandScreen : IScreenCapture, IDisplayControl, IInputInjector, IClipboardAccess
{
    private sealed record Screen(WaylandMonitor Monitor, VideoStream Video);
    internal readonly record struct Area(int X, int Y, int Width, int Height);

    private readonly WaylandSession _session;
    private readonly List<Screen> _screens;
    private readonly int _vt = LinuxDesktop.ActiveVt();
    private readonly HashSet<uint> _keys = [];
    private readonly HashSet<int> _buttons = [];
    private byte[] _pixels = [];
    private Area[] _areas = [];
    private int _wheelY, _wheelX;

    public bool DrawCursor { get; set; } = true;

    private WaylandScreen(WaylandSession session)
    {
        _session = session;
        _screens = session.Monitors.Select(m => new Screen(m, new VideoStream(m.Node, session.PipeWireFd))).ToList();
    }

    private static string? _denied;

    public static WaylandScreen Open(WaylandUser user, Action<string> tell)
    {
        if (_denied is not null) throw new InvalidOperationException(_denied);
        UserRights.Become(user);
        WaylandSession session;
        try { session = Task.Run(() => WaylandSession.OpenAsync(user.Bus, tell)).GetAwaiter().GetResult(); }
        catch (WaylandDeniedException ex) { _denied = ex.Message; throw; }
        catch (DBusErrorReplyException ex) when (ex.ErrorMessage?.Contains("inhibited", StringComparison.OrdinalIgnoreCase) == true || user.Greeter)
        {
            throw new InvalidOperationException(user.Greeter ? "Am Gerät ist niemand angemeldet. Den Anmeldebildschirm gibt dieser Desktop unter Wayland nicht frei."
                : "Der Bildschirm ist gesperrt. GNOME gibt ihn unter Wayland erst nach dem Entsperren am Gerät wieder frei.", ex);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or IOException or System.Net.Sockets.SocketException)
        {
            throw new InvalidOperationException($"Der Desktop antwortet nicht: {(ex as DBusErrorReplyException)?.ErrorMessage ?? ex.Message}", ex);
        }
        try
        {
            var screen = new WaylandScreen(session);
            if (screen.WaitForPicture())
            {
                // Der Desktop legt seine gedachte Tastatur erst mit der ersten Taste an und verschluckt diese. Diese hier hat keine Bedeutung.
                session.Key(240, true);
                session.Key(240, false);
                return screen;
            }
            var error = screen._screens.Select(s => s.Video.Error).FirstOrDefault(e => e is not null);
            screen.Dispose();
            throw new InvalidOperationException(error ?? "Der Desktop schickt kein Bild.");
        }
        catch { session.Dispose(); throw; }
    }

    private bool WaitForPicture()
    {
        for (var i = 0; i < 100 && _screens.Any(s => !s.Video.HasFrame); i++)
        {
            if (_screens.Any(s => s.Video.Error is not null)) return false;
            Thread.Sleep(50);
        }
        return _screens.Any(s => s.Video.HasFrame);
    }

    /// <summary>Gesperrt, abgemeldet, anderer Benutzer oder andere Monitore: neu anfangen, dann mit den Rechten des neuen Benutzers.</summary>
    public bool SyncDesktop()
    {
        if (_session.Closed || _screens.Any(s => s.Video.Error is not null) || (_vt > 0 && LinuxDesktop.ActiveVt() is > 0 and var vt && vt != _vt)) X11.Leave();
        return false;
    }

    /// <summary>
    /// Setzt die Monitore zu einem Bild zusammen. Haben sie verschiedene Vergrößerungen, gilt die feinste, damit keiner unscharf wird.
    /// </summary>
    internal static (Area[] Areas, int Width, int Height) Arrange(IReadOnlyList<(int X, int Y, int Width, int Height, int PixelWidth, int PixelHeight)> monitors)
    {
        var scale = monitors.Max(m => m.Width > 0 ? (double)m.PixelWidth / m.Width : 1);
        int left = monitors.Min(m => m.X), top = monitors.Min(m => m.Y);
        int At(int v) => (int)Math.Round(v * scale);
        var areas = monitors.Select(m =>
        {
            var (w, h) = m.Width > 0 ? (m.Width, m.Height) : (m.PixelWidth, m.PixelHeight);
            // Passt es bis auf Rundung, bleibt das Bild Punkt für Punkt.
            var (pw, ph) = Math.Abs(At(w) - m.PixelWidth) <= 2 && Math.Abs(At(h) - m.PixelHeight) <= 2 ? (m.PixelWidth, m.PixelHeight) : (At(w), At(h));
            return new Area(At(m.X - left), At(m.Y - top), pw, ph);
        }).ToArray();
        return (areas, areas.Max(a => a.X + a.Width), areas.Max(a => a.Y + a.Height));
    }

    public ScreenFrame Capture()
    {
        var sizes = _screens.Select(s => (s.Monitor.X, s.Monitor.Y, s.Monitor.Width, s.Monitor.Height, Video: s.Video.Size)).ToList();
        if (sizes.All(s => s.Video.Width == 0)) throw new InvalidOperationException("Der Desktop schickt kein Bild.");
        var (areas, width, height) = Arrange(sizes.Select(s => (s.X, s.Y, s.Width, s.Height, s.Video.Width > 0 ? s.Video.Width : s.Width, s.Video.Height > 0 ? s.Video.Height : s.Height)).ToList());
        _areas = areas;
        var stride = width * 4;
        if (_pixels.Length != stride * height) _pixels = new byte[stride * height];
        for (var i = 0; i < _screens.Count; i++) _screens[i].Video.CopyTo(_pixels, stride, areas[i].X, areas[i].Y, areas[i].Width, areas[i].Height);
        if (DrawCursor)
            for (var i = 0; i < _screens.Count; i++)
                if (_screens[i].Video is { Cursor: { Pixels: not null } c } video && video.Size.Width > 0)
                    Blend(_pixels, width, height, c, areas[i].X + (int)((long)c.X * areas[i].Width / video.Size.Width) - c.HotX, areas[i].Y + (int)((long)c.Y * areas[i].Height / video.Size.Height) - c.HotY);
        return new ScreenFrame(_pixels, width, height, stride);
    }

    internal static void Blend(byte[] pixels, int width, int height, WaylandCursor c, int left, int top)
    {
        for (var y = Math.Max(0, -top); y < c.Height && top + y < height; y++)
            for (var x = Math.Max(0, -left); x < c.Width && left + x < width; x++)
            {
                int from = (y * c.Width + x) * 4, to = ((top + y) * width + left + x) * 4, a = c.Pixels![from + 3];
                if (a == 0) continue;
                for (var k = 0; k < 3; k++) pixels[to + k] = (byte)Math.Min(255, c.Pixels[from + k] + pixels[to + k] * (255 - a) / 255);
            }
    }

    // ---- Monitore ----
    public IReadOnlyList<RemoteMonitor> Monitors()
    {
        if (_areas.Length == 0) try { Capture(); } catch (InvalidOperationException) { return []; }
        return _screens.Select((s, i) => new RemoteMonitor(i, s.Monitor.Name, _areas[i].X, _areas[i].Y, _areas[i].Width, _areas[i].Height, s.Monitor.Primary)).ToList();
    }

    public bool CanChangeResolution => false;
    public IReadOnlyList<RemoteDisplayMode> Modes(int monitor) => [];
    public RemoteDisplayMode? CurrentMode(int monitor) => null;
    public bool SetMode(int monitor, RemoteDisplayMode mode) => false;
    public void RestoreModes() { }
    public bool ResolutionChanged => false;

    // ---- Eingabe ----
    public void MouseMove(int x, int y)
    {
        if (_areas.Length == 0) return;
        var i = Array.FindIndex(_areas, a => x >= a.X && x < a.X + a.Width && y >= a.Y && y < a.Y + a.Height);
        if (i < 0) return;
        var (area, monitor, size) = (_areas[i], _screens[i].Monitor, _screens[i].Video.Size);
        if (size.Width == 0) return;
        _session.Motion(monitor, (x - area.X) * (double)size.Width / area.Width, (y - area.Y) * (double)size.Height / area.Height, monitor.Width > 0 ? (double)size.Width / monitor.Width : 1);
    }

    public void MouseButton(int button, bool down, int x, int y)
    {
        if (button is < 0 or > 2) return;
        MouseMove(x, y);
        var code = button switch { 0 => 0x110, 1 => 0x112, _ => 0x111 }; // links, Mitte, rechts
        if (down) _buttons.Add(code); else _buttons.Remove(code);
        _session.Button(code, down);
    }

    public void MouseWheel(int vertical, int horizontal)
    {
        // Ganze Rasten zu 120 Einheiten. Nach unten zählt hier positiv.
        _wheelY -= vertical;
        _wheelX += horizontal;
        if (_wheelY / 120 is not 0 and var dy) { _session.Wheel(0, dy); _wheelY -= dy * 120; }
        if (_wheelX / 120 is not 0 and var dx) { _session.Wheel(1, dx); _wheelX -= dx * 120; }
    }

    public void Key(string code, bool down)
    {
        if (LinuxKeys.Of(code) is not (> 0 and var key)) return;
        if (down) _keys.Add((uint)key); else _keys.Remove((uint)key);
        _session.Key((uint)key, down);
    }

    public void TypeText(string text) => Type(text, 4);
    public void TypeKeys(string text) => Type(text, 10);

    private void Type(string text, int pause)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\r') continue;
            var symbol = (uint)X11Input.KeySym(rune);
            _session.Symbol(symbol, true);
            _session.Symbol(symbol, false);
            Thread.Sleep(pause);
        }
    }

    public bool LockScreen() => LinuxSessions.Lock();

    // ---- Zwischenablage ----
    public IClipboardAccess? Clipboard => _session.HasClipboard ? this : null;
    public long Sequence => _session.Sequence;
    public string? GetText() => _session.Text;
    public void SetText(string text) => _session.SetText(text);

    /// <summary>Beim Trennen darf keine Taste gedrückt bleiben.</summary>
    public void Dispose()
    {
        foreach (var key in _keys) _session.Key(key, false);
        foreach (var button in _buttons) _session.Button(button, false);
        foreach (var s in _screens) s.Video.Dispose();
        Thread.Sleep(50); // die letzten Eingaben noch rausschicken
        _session.Dispose();
    }
}
