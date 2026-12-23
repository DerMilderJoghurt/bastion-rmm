using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Bild, Monitore und Auflösung über X11. Läuft als root mit dem Schlüssel des X-Servers und sieht deshalb auch den Anmeldebildschirm.</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Screen : IScreenCapture, IDisplayControl
{
    private readonly Stopwatch _sinceCheck = Stopwatch.StartNew();
    private XServer _server;
    private nuint _root;
    private byte[] _pixels = [];
    private X11.XImage* _image;
    private X11.XShmSegmentInfo* _shm;
    private bool _noShm;

    public nint Display { get; private set; }
    public XServer Server => _server;
    public bool DrawCursor { get; set; } = true;

    public X11Screen(XServer server)
    {
        X11.InstallHandlers();
        _server = server;
        Open();
    }

    private void Open()
    {
        if (_server.Auth is { } auth) X11.setenv("XAUTHORITY", auth, 1);
        X11.setenv("DISPLAY", _server.Display, 1);
        Display = X11.XOpenDisplay(_server.Display);
        if (Display == 0) throw new InvalidOperationException($"Der X-Server {_server.Display} lässt keine Verbindung zu.");
        _root = X11.XDefaultRootWindow(Display);
    }

    /// <summary>
    /// Nach Benutzerwechsel oder Anmeldung ist ein anderer X-Server zu sehen. Eingabe und Zwischenablage hängen auch an der
    /// Verbindung, deshalb endet der Helfer dann und der Dienst startet ihn für den neuen Bildschirm.
    /// </summary>
    public bool SyncDesktop()
    {
        if (_sinceCheck.ElapsedMilliseconds < 2000) return false;
        _sinceCheck.Restart();
        if (_server.Vt > 0 && LinuxDesktop.ActiveVt() is > 0 and var vt && vt != _server.Vt && LinuxDesktop.ActiveX() is { } now && now != _server && now.Vt == vt)
        {
            RestoreModes();
            X11.Leave();
        }
        return false;
    }

    public ScreenFrame Capture()
    {
        if (X11.XGetGeometry(Display, _root, out _, out _, out _, out var w, out var h, out _, out _) == 0) throw new InvalidOperationException("Der Bildschirm antwortet nicht.");
        int width = (int)w, height = (int)h, stride = width * 4;
        if (_pixels.Length != stride * height) _pixels = new byte[stride * height];
        if (!_noShm && !Shared(width, height)) _noShm = true;
        if (!_noShm)
        {
            if (X11.XShmGetImage(Display, _root, _image, 0, 0, nuint.MaxValue) == 0) { Release(); throw new InvalidOperationException("Der Bildschirm ließ sich nicht aufnehmen."); }
            Copy(_image, width, height, stride);
        }
        else
        {
            var image = X11.XGetImage(Display, _root, 0, 0, w, h, nuint.MaxValue, X11.ZPixmap);
            if (image is null) throw new InvalidOperationException("Der Bildschirm ließ sich nicht aufnehmen.");
            try { Copy(image, width, height, stride); } finally { X11.XDestroyImage(image); }
        }
        if (DrawCursor) BlendCursor(width, height, stride);
        return new ScreenFrame(_pixels, width, height, stride);
    }

    private void Copy(X11.XImage* image, int width, int height, int stride)
    {
        if (image->BitsPerPixel != 32 || image->ByteOrder != 0 || image->BlueMask != 0xFF)
            throw new InvalidOperationException($"Die Farbtiefe {image->Depth} wird nicht unterstützt, nötig sind 24 Bit.");
        for (var y = 0; y < height; y++)
            new ReadOnlySpan<byte>(image->Data + (long)y * image->BytesPerLine, stride).CopyTo(_pixels.AsSpan(y * stride));
    }

    /// <summary>Gemeinsamer Speicher spart das Übertragen des Bilds über den Socket.</summary>
    private bool Shared(int width, int height)
    {
        if (_image is not null && _image->Width == width && _image->Height == height) return true;
        Release();
        if (X11.XShmQueryExtension(Display) == 0) return false;
        var screen = X11.XDefaultScreen(Display);
        _shm = (X11.XShmSegmentInfo*)NativeMemory.AllocZeroed((nuint)sizeof(X11.XShmSegmentInfo));
        _image = X11.XShmCreateImage(Display, X11.XDefaultVisual(Display, screen), (uint)X11.XDefaultDepth(Display, screen), X11.ZPixmap, 0, _shm, (uint)width, (uint)height);
        if (_image is null) { Release(); return false; }
        _shm->Id = X11.shmget(0, (nint)_image->BytesPerLine * height, X11.IPC_CREAT | 0x180 /* 0600 */);
        if (_shm->Id < 0) { Release(); return false; }
        // Läuft der X-Server nicht als root, gehört ihm der Speicher. So kann ihn kein anderer Benutzer mitlesen.
        if (_server.User != 0) Give(_shm->Id, _server.User);
        _shm->Address = X11.shmat(_shm->Id, 0, 0);
        if (_shm->Address == -1) { _shm->Address = 0; X11.shmctl(_shm->Id, X11.IPC_RMID, null); Release(); return false; }
        _image->Data = (byte*)_shm->Address;
        var errors = X11.Errors;
        X11.XShmAttach(Display, _shm);
        X11.XSync(Display, 0);
        X11.shmctl(_shm->Id, X11.IPC_RMID, null); // verschwindet mit dem letzten Benutzer, auch bei einem Absturz
        if (X11.Errors == errors) return true;
        Release();
        return false;
    }

    private static void Give(int id, uint uid)
    {
        var info = stackalloc byte[256];
        if (X11.shmctl(id, X11.IPC_STAT, info) != 0) return;
        *(uint*)(info + 4) = uid; // struct ipc_perm: key, uid, gid …
        X11.shmctl(id, X11.IPC_SET, info);
    }

    private void Release()
    {
        if (_shm is not null && _shm->Address != 0) { X11.XShmDetach(Display, _shm); X11.XSync(Display, 0); X11.shmdt(_shm->Address); }
        if (_image is not null) { _image->Data = null; X11.XDestroyImage(_image); _image = null; }
        if (_shm is not null) { NativeMemory.Free(_shm); _shm = null; }
    }

    private void BlendCursor(int width, int height, int stride)
    {
        var c = X11.XFixesGetCursorImage(Display);
        if (c is null) return;
        try
        {
            int left = c->X - c->XHot, top = c->Y - c->YHot;
            for (var y = Math.Max(0, -top); y < c->Height && top + y < height; y++)
                for (var x = Math.Max(0, -left); x < c->Width && left + x < width; x++)
                {
                    var p = (uint)c->Pixels[y * c->Width + x]; // ARGB, Farben schon mit Alpha multipliziert
                    var a = p >> 24;
                    if (a == 0) continue;
                    var i = (top + y) * stride + (left + x) * 4;
                    for (var k = 0; k < 3; k++) _pixels[i + k] = (byte)Math.Min(255, ((p >> (8 * k)) & 0xFF) + _pixels[i + k] * (255 - a) / 255);
                }
        }
        finally { X11.XFree((nint)c); }
    }

    // ---- Monitore ----
    public IReadOnlyList<RemoteMonitor> Monitors()
    {
        var list = X11.XRRGetMonitors(Display, _root, 1, out var count);
        if (list is null) return [];
        try
        {
            var result = new List<RemoteMonitor>();
            for (var i = 0; i < count; i++)
            {
                var name = X11.XGetAtomName(Display, list[i].Name);
                result.Add(new RemoteMonitor(i, Marshal.PtrToStringUTF8(name) ?? $"Monitor {i + 1}", list[i].X, list[i].Y, list[i].Width, list[i].Height, list[i].Primary != 0));
                if (name != 0) X11.XFree(name);
            }
            return result;
        }
        finally { X11.XRRFreeMonitors(list); }
    }

    // Auflösungen stellt das Programm xrandr um: Es kennt die Regeln für mehrere Monitore und gehört zu jedem X11-Desktop.
    private const string Xrandr = "/usr/bin/xrandr";
    private readonly Dictionary<string, (string Mode, string Rate)> _original = [];

    public bool CanChangeResolution { get; } = File.Exists(Xrandr);
    public bool ResolutionChanged => _original.Count > 0;

    internal sealed record Output(string Name, bool Primary, IReadOnlyList<(string Mode, int Width, int Height, IReadOnlyList<string> Rates, string? Current)> Modes);

    private IReadOnlyList<Output> _outputs = [];
    private long _outputsAt;

    private Output? Find(int monitor)
    {
        if (_outputs.Count == 0 || System.Environment.TickCount64 - _outputsAt > 4000) { _outputs = Parse(Run("--query") ?? ""); _outputsAt = System.Environment.TickCount64; }
        var monitors = Monitors();
        var name = monitor >= 0 && monitor < monitors.Count ? monitors[monitor].Name : monitors.FirstOrDefault(m => m.Primary)?.Name;
        return _outputs.FirstOrDefault(o => o.Name == name) ?? _outputs.FirstOrDefault(o => o.Primary) ?? _outputs.FirstOrDefault();
    }

    public IReadOnlyList<RemoteDisplayMode> Modes(int monitor)
        => Find(monitor)?.Modes.SelectMany(m => m.Rates.Select(r => new RemoteDisplayMode(m.Width, m.Height, Hz(r)))).Distinct().ToList() ?? [];

    public RemoteDisplayMode? CurrentMode(int monitor)
        => Find(monitor)?.Modes.Where(m => m.Current is not null).Select(m => new RemoteDisplayMode(m.Width, m.Height, Hz(m.Current!))).FirstOrDefault();

    public bool SetMode(int monitor, RemoteDisplayMode mode)
    {
        if (Find(monitor) is not { } output) return false;
        var target = output.Modes.Where(m => m.Width == mode.Width && m.Height == mode.Height).SelectMany(m => m.Rates.Select(r => (m.Mode, Rate: r))).OrderBy(m => Math.Abs(Hz(m.Rate) - mode.Hz)).FirstOrDefault();
        if (target.Mode is null) return false;
        var before = output.Modes.FirstOrDefault(m => m.Current is not null);
        if (Run("--output", output.Name, "--mode", target.Mode, "--rate", target.Rate) is null) return false;
        if (before.Mode is not null) _original.TryAdd(output.Name, (before.Mode, before.Current!));
        _outputs = [];
        return true;
    }

    public void RestoreModes()
    {
        foreach (var (name, (mode, rate)) in _original) Run("--output", name, "--mode", mode, "--rate", rate);
        _original.Clear();
        _outputs = [];
    }

    private static int Hz(string rate) => (int)Math.Round(double.Parse(rate, CultureInfo.InvariantCulture));

    /// <summary>Ausgabe von „xrandr --query“: Anschluss, darunter eingerückt je Auflösung die Raten, die aktive mit Stern.</summary>
    internal static IReadOnlyList<Output> Parse(string text)
    {
        var result = new List<Output>();
        var modes = new List<(string, int, int, IReadOnlyList<string>, string?)>();
        foreach (var line in text.Split('\n'))
        {
            if (Regex.Match(line, @"^(\S+) (dis)?connected( primary)?") is { Success: true } o)
            {
                modes = [];
                if (!o.Groups[2].Success) result.Add(new Output(o.Groups[1].Value, o.Groups[3].Success, modes));
            }
            else if (Regex.Match(line, @"^\s+((\d+)x(\d+)\S*)((?:\s+\d+\.\d+[ *+]*)+)\s*$") is { Success: true } m)
            {
                var rates = Regex.Matches(m.Groups[4].Value, @"(\d+\.\d+)(\*?)");
                modes.Add((m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), rates.Select(r => r.Groups[1].Value).ToList(), rates.FirstOrDefault(r => r.Groups[2].Length > 0)?.Groups[1].Value));
            }
        }
        return result;
    }

    private string? Run(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(Xrandr, args) { RedirectStandardOutput = true, RedirectStandardError = true };
            psi.Environment["DISPLAY"] = _server.Display;
            if (_server.Auth is { } auth) psi.Environment["XAUTHORITY"] = auth;
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(8000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public void Dispose()
    {
        if (Display == 0) return;
        Release();
        X11.XCloseDisplay(Display);
        Display = 0;
    }
}
