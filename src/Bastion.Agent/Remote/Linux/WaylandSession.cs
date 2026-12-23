using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;

namespace Bastion.Agent.Remote.Linux;

/// <param name="X">Lage und Größe in der Rechnung des Desktops, bei vergrößerter Anzeige also kleiner als das Bild.</param>
internal sealed record WaylandMonitor(string Id, string Name, uint Node, int X, int Y, int Width, int Height, bool Primary);

/// <summary>Verbindung zum Desktop unter Wayland: Bild, Eingabe und Zwischenablage gibt es nur über ihn.</summary>
internal abstract class WaylandSession(DBusConnection bus) : IDisposable
{
    protected const string Plain = "text/plain;charset=utf-8";
    private static readonly string[] TextTypes = [Plain, "text/plain", "UTF8_STRING", "STRING"];
    protected DBusConnection Bus => bus;

    public IReadOnlyList<WaylandMonitor> Monitors { get; protected set; } = [];
    public virtual int PipeWireFd => -1;
    /// <summary>Der Desktop hat die Verbindung beendet oder die Monitore haben sich geändert.</summary>
    public volatile bool Closed;

    /// <param name="px">Lage im Bild des Monitors.</param>
    public abstract void Motion(WaylandMonitor monitor, double px, double py, double scale);
    public abstract void Button(int code, bool down);
    public abstract void Wheel(uint axis, int steps);
    public abstract void Key(uint code, bool down);
    public abstract void Symbol(uint symbol, bool down);

    // ---- Zwischenablage ----
    private readonly Lock _gate = new();
    private string? _text, _offer;
    private long _sequence;
    public bool HasClipboard { get; protected set; }
    public long Sequence => Interlocked.Read(ref _sequence);
    public string? Text { get { lock (_gate) return _text; } }

    public void SetText(string text)
    {
        lock (_gate) _text = _offer = text;
        Interlocked.Increment(ref _sequence);
        Offer([Plain, "text/plain", "UTF8_STRING"]);
    }

    protected abstract void Offer(string[] types);
    protected abstract Task<SafeFileHandle> ReadAsync(string type);
    protected abstract Task<SafeFileHandle> WriteAsync(uint serial);
    protected abstract void WriteDone(uint serial, bool ok);

    /// <summary>Am Gerät wurde etwas kopiert.</summary>
    protected void OwnerChanged(Dictionary<string, VariantValue> options, string typesKey, string ownKey)
    {
        if (options.TryGetValue(ownKey, out var own) && own.Type == VariantValueType.Bool && own.GetBool()) return;
        if (!options.TryGetValue(typesKey, out var types)) return;
        if (types.Type == VariantValueType.Struct) types = types.GetItem(0); // GNOME verpackt die Liste noch einmal
        var offered = types.Type == VariantValueType.Array ? types.GetArray<string>() : [];
        if (TextTypes.FirstOrDefault(offered.Contains) is not { } type) return;
        _ = Task.Run(async () =>
        {
            try
            {
                using var handle = await ReadAsync(type);
                var text = await Task.Run(() => ReadAll(handle)).WaitAsync(TimeSpan.FromSeconds(5));
                if (text is null) return;
                lock (_gate) _text = text;
                Interlocked.Increment(ref _sequence);
            }
            catch (Exception ex) when (ex is DBusExceptionBase or IOException or TimeoutException or InvalidOperationException) { }
        });
    }

    private static string? ReadAll(SafeFileHandle handle)
    {
        using var all = new MemoryStream();
        var buffer = new byte[65536];
        for (int n; (n = Posix.Read(handle, buffer)) > 0;)
        {
            all.Write(buffer, 0, n);
            if (all.Length > 1 << 20) return null;
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }

    /// <summary>Ein Programm am Gerät fügt den Text des Technikers ein.</summary>
    protected void Transfer(uint serial)
    {
        string? text;
        lock (_gate) text = _offer;
        _ = Task.Run(async () =>
        {
            var ok = false;
            try
            {
                using var handle = await WriteAsync(serial);
                ok = Posix.WriteAll(handle, Encoding.UTF8.GetBytes(text ?? ""));
            }
            catch (Exception ex) when (ex is DBusExceptionBase or IOException) { }
            WriteDone(serial, ok);
        });
    }

    // ---- D-Bus ----
    protected delegate void Body(ref MessageWriter writer);

    private MessageBuffer Message(string service, string path, string iface, string member, string? signature, Body? body, MessageFlags flags)
    {
        var writer = bus.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(service, path, iface, member, signature, flags);
            body?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally { writer.Dispose(); }
    }

    /// <summary>Eingaben gehen der Reihe nach raus, ohne auf eine Antwort zu warten.</summary>
    protected void Send(string service, string path, string iface, string member, string signature, Body body)
        => bus.TrySendMessage(Message(service, path, iface, member, signature, body, MessageFlags.NoReplyExpected));

    protected Task CallAsync(string service, string path, string iface, string member, string? signature = null, Body? body = null)
        => bus.CallMethodAsync(Message(service, path, iface, member, signature, body, MessageFlags.None));

    protected Task<T> CallAsync<T>(string service, string path, string iface, string member, string? signature, Body? body, MessageValueReader<T> read)
        => bus.CallMethodAsync(Message(service, path, iface, member, signature, body, MessageFlags.None), read, null);

    protected Task<VariantValue> GetAsync(string service, string path, string iface, string property)
        => CallAsync(service, path, "org.freedesktop.DBus.Properties", "Get", "ss", (ref w) => { w.WriteString(iface); w.WriteString(property); }, static (m, _) => m.GetBodyReader().ReadVariantValue());

    protected ValueTask<IDisposable> WatchAsync<T>(string service, string path, string iface, string signal, MessageValueReader<T> read, Action<T> handle)
        => bus.WatchSignalAsync(service, path, iface, signal, read, (Notification<T> n) => { if (n.HasValue) handle(n.Value); }, ObserverFlags.None, false, null);

    public virtual void Dispose() => bus.Dispose();

    /// <summary>GNOME ist direkt ansprechbar und fragt den Benutzer nicht. Alle anderen gehen über das Portal und fragen beim ersten Mal.</summary>
    public static async Task<WaylandSession> OpenAsync(string address, Action<string> tell)
    {
        var bus = new DBusConnection(address);
        try
        {
            await bus.ConnectAsync();
            var names = (await bus.ListServicesAsync()).ToHashSet();
            if (names.Contains(MutterSession.Service)) return await MutterSession.StartAsync(bus);
            return await PortalSession.StartAsync(bus, tell);
        }
        catch { bus.Dispose(); throw; }
    }
}

/// <summary>Lesen und Schreiben an Leitungen, die der Desktop übergibt.</summary>
internal static partial class Posix
{
    [LibraryImport("libc", SetLastError = true)] private static unsafe partial nint read(SafeFileHandle fd, byte* buffer, nuint count);
    [LibraryImport("libc", SetLastError = true)] private static unsafe partial nint write(SafeFileHandle fd, byte* buffer, nuint count);
    [LibraryImport("libc", SetLastError = true)] private static partial int fcntl(SafeFileHandle fd, int command, int argument);

    private static void Blocking(SafeFileHandle fd) => fcntl(fd, 4 /* F_SETFL */, fcntl(fd, 3 /* F_GETFL */, 0) & ~0x800 /* O_NONBLOCK */);

    public static unsafe int Read(SafeFileHandle fd, byte[] buffer)
    {
        Blocking(fd);
        fixed (byte* p = buffer) return (int)read(fd, p, (nuint)buffer.Length);
    }

    public static unsafe bool WriteAll(SafeFileHandle fd, byte[] data)
    {
        Blocking(fd);
        fixed (byte* p = data)
            for (nint at = 0; at < data.Length;)
            {
                var n = write(fd, p + at, (nuint)(data.Length - at));
                if (n <= 0) return false;
                at += n;
            }
        return true;
    }
}

/// <summary>GNOME: dieselben Schnittstellen, die auch „Bildschirmfreigabe“ in den Einstellungen benutzt.</summary>
internal sealed class MutterSession : WaylandSession
{
    public const string Service = "org.gnome.Mutter.RemoteDesktop";
    private const string Cast = "org.gnome.Mutter.ScreenCast", Session = "org.gnome.Mutter.RemoteDesktop.Session", Display = "org.gnome.Mutter.DisplayConfig";
    private string _path = "";

    private MutterSession(DBusConnection bus) : base(bus) { }

    public static async Task<MutterSession> StartAsync(DBusConnection bus)
    {
        var s = new MutterSession(bus);
        s._path = await s.CallAsync(Service, "/org/gnome/Mutter/RemoteDesktop", Service, "CreateSession", null, null, static (m, _) => m.GetBodyReader().ReadObjectPathAsString());
        var id = (await s.GetAsync(Service, s._path, Session, "SessionId")).GetString();
        var cast = await s.CallAsync(Cast, "/org/gnome/Mutter/ScreenCast", Cast, "CreateSession", "a{sv}",
            (ref w) => w.WriteDictionary([KeyValuePair.Create<string, VariantValue>("remote-desktop-session-id", id)]), static (m, _) => m.GetBodyReader().ReadObjectPathAsString());
        await s.WatchAsync(Service, s._path, Session, "Closed", static (_, _) => true, _ => s.Closed = true);
        await s.WatchAsync(Display, "/org/gnome/Mutter/DisplayConfig", Display, "MonitorsChanged", static (_, _) => true, _ => s.Closed = true);

        var screens = await s.CallAsync(Display, "/org/gnome/Mutter/DisplayConfig", Display, "GetCurrentState", null, null, ReadScreens);
        var nodes = new List<(string Connector, bool Primary, string Path, TaskCompletionSource<uint> Node)>();
        foreach (var (connector, primary) in screens)
        {
            var stream = await s.CallAsync(Cast, cast, Cast + ".Session", "RecordMonitor", "sa{sv}",
                (ref w) => { w.WriteString(connector); w.WriteDictionary([KeyValuePair.Create<string, VariantValue>("cursor-mode", 2u)]); }, static (m, _) => m.GetBodyReader().ReadObjectPathAsString());
            var node = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
            await s.WatchAsync(Cast, stream, Cast + ".Stream", "PipeWireStreamAdded", static (m, _) => m.GetBodyReader().ReadUInt32(), n => node.TrySetResult(n));
            nodes.Add((connector, primary, stream, node));
        }
        if (nodes.Count == 0) throw new InvalidOperationException("Am Gerät ist kein Monitor eingeschaltet.");
        try
        {
            await s.CallAsync(Service, s._path, Session, "EnableClipboard", "a{sv}", (ref w) => w.WriteDictionary(Array.Empty<KeyValuePair<string, VariantValue>>()));
            await s.WatchAsync(Service, s._path, Session, "SelectionOwnerChanged", static (m, _) => m.GetBodyReader().ReadDictionaryOfStringToVariantValue(), o => s.OwnerChanged(o, "mime-types", "session-is-owner"));
            await s.WatchAsync(Service, s._path, Session, "SelectionTransfer", static (m, _) => { var r = m.GetBodyReader(); r.ReadString(); return r.ReadUInt32(); }, s.Transfer);
            s.HasClipboard = true;
        }
        catch (DBusErrorReplyException) { } // GNOME vor 40
        await s.CallAsync(Service, s._path, Session, "Start");
        var monitors = new List<WaylandMonitor>();
        foreach (var (connector, primary, path, node) in nodes)
        {
            var number = await node.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var p = (await s.GetAsync(Cast, path, Cast + ".Stream", "Parameters")).GetDictionary<string, VariantValue>();
            var (position, size) = (p["position"], p["size"]);
            monitors.Add(new(path, connector, number, position.GetItem(0).GetInt32(), position.GetItem(1).GetInt32(), size.GetItem(0).GetInt32(), size.GetItem(1).GetInt32(), primary));
        }
        s.Monitors = monitors;
        return s;
    }

    /// <summary>Eingeschaltete Monitore mit ihrem Anschluss, der Hauptmonitor zuerst gekennzeichnet.</summary>
    private static List<(string Connector, bool Primary)> ReadScreens(Message message, object? state)
    {
        var r = message.GetBodyReader();
        r.ReadUInt32();
        var monitors = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(monitors))
        {
            r.AlignStruct(); r.AlignStruct();
            for (var i = 0; i < 4; i++) r.ReadString();
            var modes = r.ReadArrayStart(DBusType.Struct);
            r.SkipTo(modes);
            r.ReadDictionaryOfStringToVariantValue();
        }
        var result = new List<(string, bool)>();
        var screens = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(screens))
        {
            r.AlignStruct();
            r.ReadInt32(); r.ReadInt32(); r.ReadDouble(); r.ReadUInt32();
            var primary = r.ReadBool();
            var parts = r.ReadArrayStart(DBusType.Struct);
            var first = true;
            while (r.HasNext(parts))
            {
                r.AlignStruct();
                var connector = r.ReadString();
                for (var i = 0; i < 3; i++) r.ReadString();
                if (first) result.Add((connector, primary)); // gespiegelte Monitore zeigen dasselbe Bild
                first = false;
            }
            r.ReadDictionaryOfStringToVariantValue();
        }
        return result;
    }

    private void Send(string member, string signature, Body body) => Send(Service, _path, Session, member, signature, body);

    public override void Motion(WaylandMonitor monitor, double px, double py, double scale)
        => Send("NotifyPointerMotionAbsolute", "sdd", (ref w) => { w.WriteString(monitor.Id); w.WriteDouble(px); w.WriteDouble(py); });
    public override void Button(int code, bool down) => Send("NotifyPointerButton", "ib", (ref w) => { w.WriteInt32(code); w.WriteBool(down); });
    public override void Wheel(uint axis, int steps) => Send("NotifyPointerAxisDiscrete", "ui", (ref w) => { w.WriteUInt32(axis); w.WriteInt32(steps); });
    public override void Key(uint code, bool down) => Send("NotifyKeyboardKeycode", "ub", (ref w) => { w.WriteUInt32(code); w.WriteBool(down); });
    public override void Symbol(uint symbol, bool down) => Send("NotifyKeyboardKeysym", "ub", (ref w) => { w.WriteUInt32(symbol); w.WriteBool(down); });

    protected override void Offer(string[] types)
        => Send("SetSelection", "a{sv}", (ref w) => w.WriteDictionary([KeyValuePair.Create("mime-types", VariantValue.Array(types))]));
    protected override Task<SafeFileHandle> ReadAsync(string type)
        => CallAsync(Service, _path, Session, "SelectionRead", "s", (ref w) => w.WriteString(type), static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
    protected override Task<SafeFileHandle> WriteAsync(uint serial)
        => CallAsync(Service, _path, Session, "SelectionWrite", "u", (ref w) => w.WriteUInt32(serial), static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
    protected override void WriteDone(uint serial, bool ok) => Send("SelectionWriteDone", "ub", (ref w) => { w.WriteUInt32(serial); w.WriteBool(ok); });
}

/// <summary>KDE und andere: Freigabe über das Portal des Systems. Der Benutzer bestätigt einmal, danach gilt die gespeicherte Erlaubnis.</summary>
internal sealed class PortalSession : WaylandSession
{
    private const string Service = "org.freedesktop.portal.Desktop", Desktop = "/org/freedesktop/portal/desktop", Remote = "org.freedesktop.portal.RemoteDesktop",
        Cast = "org.freedesktop.portal.ScreenCast", Clipboard = "org.freedesktop.portal.Clipboard";
    private static readonly KeyValuePair<string, VariantValue>[] None = [];
    private string _path = "";
    private SafeFileHandle? _pipewire;
    private int _requests;

    private PortalSession(DBusConnection bus) : base(bus) { }

    public override int PipeWireFd => _pipewire is { } h ? (int)h.DangerousGetHandle() : -1;

    /// <summary>Merkt sich die Erlaubnis im Profil des Benutzers, damit der Desktop nur beim ersten Mal fragt.</summary>
    private static string TokenFile => Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? "/", ".local/share/bastion/remote-desktop");

    public static async Task<PortalSession> StartAsync(DBusConnection bus, Action<string> tell)
    {
        var s = new PortalSession(bus);
        uint devices;
        try { devices = (await s.GetAsync(Service, Desktop, Remote, "AvailableDeviceTypes")).GetUInt32(); }
        catch (DBusErrorReplyException) { throw new InvalidOperationException("Dieser Desktop erlaubt unter Wayland keine Fernsteuerung. Unterstützt werden GNOME und KDE Plasma, unter X11 jeder Desktop."); }
        var opened = await s.RequestAsync(Remote, "CreateSession", "a{sv}", (ref w, o) => w.WriteDictionary([.. o, KeyValuePair.Create<string, VariantValue>("session_handle_token", $"bastion{Environment.ProcessId}")]));
        s._path = opened["session_handle"] is { Type: VariantValueType.ObjectPath } handle ? handle.GetObjectPathAsString() : opened["session_handle"].GetString();
        await s.WatchAsync(Service, s._path, "org.freedesktop.portal.Session", "Closed", static (_, _) => true, _ => s.Closed = true);

        string? token = null;
        try { token = File.ReadAllText(TokenFile).Trim(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        await s.RequestAsync(Remote, "SelectDevices", "oa{sv}", (ref w, o) =>
        {
            w.WriteObjectPath(s._path);
            List<KeyValuePair<string, VariantValue>> all = [.. o, KeyValuePair.Create<string, VariantValue>("types", devices & 3), KeyValuePair.Create<string, VariantValue>("persist_mode", 2u)];
            if (token is { Length: > 0 }) all.Add(KeyValuePair.Create<string, VariantValue>("restore_token", token));
            w.WriteDictionary(all);
        });
        var cursors = (await s.GetAsync(Service, Desktop, Cast, "AvailableCursorModes")).GetUInt32();
        await s.RequestAsync(Cast, "SelectSources", "oa{sv}", (ref w, o) =>
        {
            w.WriteObjectPath(s._path);
            w.WriteDictionary([.. o, KeyValuePair.Create<string, VariantValue>("types", 1u), KeyValuePair.Create<string, VariantValue>("multiple", true),
                KeyValuePair.Create<string, VariantValue>("cursor_mode", (cursors & 4) != 0 ? 4u : 2u)]);
        });
        try { await s.CallAsync(Service, Desktop, Clipboard, "RequestClipboard", "oa{sv}", (ref w) => { w.WriteObjectPath(s._path); w.WriteDictionary(None); }); }
        catch (DBusErrorReplyException) { } // Portal vor 1.18
        if (token is null) tell("Der Desktop fragt am Gerät nach einer Erlaubnis. Dort bitte die Fernsteuerung und alle Bildschirme freigeben. Danach fragt er nicht wieder.");
        var started = await s.RequestAsync(Remote, "Start", "osa{sv}", (ref w, o) => { w.WriteObjectPath(s._path); w.WriteString(""); w.WriteDictionary(o); }, TimeSpan.FromMinutes(3));
        if (started.TryGetValue("restore_token", out var fresh))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(TokenFile)!);
                File.WriteAllText(TokenFile, fresh.GetString());
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(TokenFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (!started.TryGetValue("streams", out var streams) || streams.Count == 0) throw new InvalidOperationException("Am Gerät wurde kein Bildschirm freigegeben.");
        if (started.TryGetValue("clipboard_enabled", out var clipboard) && clipboard.GetBool())
        {
            await s.WatchAsync(Service, Desktop, Clipboard, "SelectionOwnerChanged", static (m, _) => { var r = m.GetBodyReader(); r.ReadObjectPath(); return r.ReadDictionaryOfStringToVariantValue(); }, o => s.OwnerChanged(o, "mime_types", "session_is_owner"));
            await s.WatchAsync(Service, Desktop, Clipboard, "SelectionTransfer", static (m, _) => { var r = m.GetBodyReader(); r.ReadObjectPath(); r.ReadString(); return r.ReadUInt32(); }, s.Transfer);
            s.HasClipboard = true;
        }
        s._pipewire = await s.CallAsync(Service, Desktop, Cast, "OpenPipeWireRemote", "oa{sv}", (ref w) => { w.WriteObjectPath(s._path); w.WriteDictionary(None); }, static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
        var monitors = new List<WaylandMonitor>();
        for (var i = 0; i < streams.Count; i++)
        {
            var stream = streams.GetItem(i);
            var node = stream.GetItem(0).GetUInt32();
            var p = stream.GetItem(1).GetDictionary<string, VariantValue>();
            (int, int) Pair(string key) => p.TryGetValue(key, out var v) ? (v.GetItem(0).GetInt32(), v.GetItem(1).GetInt32()) : (0, 0);
            var ((x, y), (w, h)) = (Pair("position"), Pair("size"));
            monitors.Add(new(node.ToString(), $"Monitor {i + 1}", node, x, y, w, h, i == 0));
        }
        s.Monitors = monitors;
        return s;
    }

    private delegate void RequestBody(ref MessageWriter writer, KeyValuePair<string, VariantValue>[] options);

    /// <summary>Aufrufe des Portals antworten über ein eigenes Objekt, dessen Pfad vorher feststeht.</summary>
    private async Task<Dictionary<string, VariantValue>> RequestAsync(string iface, string member, string signature, RequestBody body, TimeSpan? wait = null)
    {
        var token = $"bastion{Environment.ProcessId}r{++_requests}";
        var path = $"/org/freedesktop/portal/desktop/request/{Bus.UniqueName![1..].Replace('.', '_')}/{token}";
        var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Result)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = await WatchAsync(Service, path, "org.freedesktop.portal.Request", "Response", static (m, _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue()); }, a => answer.TrySetResult(a));
        await CallAsync(Service, Desktop, iface, member, signature, (ref w) => body(ref w, [KeyValuePair.Create<string, VariantValue>("handle_token", token)]));
        var (code, result) = await answer.Task.WaitAsync(wait ?? TimeSpan.FromSeconds(15));
        if (code == 0) return result;
        throw new WaylandDeniedException(member == "Start" ? "Die Freigabe wurde am Gerät abgelehnt. Zum erneuten Fragen bitte neu verbinden." : $"Der Desktop hat die Fernwartung nicht zugelassen ({member}).");
    }

    private void Send(string iface, string member, string signature, Body body)
        => Send(Service, Desktop, iface, member, "o" + signature, (ref w) => { w.WriteObjectPath(_path); body(ref w); });

    public override void Motion(WaylandMonitor monitor, double px, double py, double scale)
        => Send(Remote, "NotifyPointerMotionAbsolute", "a{sv}udd", (ref w) => { w.WriteDictionary(None); w.WriteUInt32(monitor.Node); w.WriteDouble(px / scale); w.WriteDouble(py / scale); });
    public override void Button(int code, bool down) => Send(Remote, "NotifyPointerButton", "a{sv}iu", (ref w) => { w.WriteDictionary(None); w.WriteInt32(code); w.WriteUInt32(down ? 1u : 0); });
    public override void Wheel(uint axis, int steps) => Send(Remote, "NotifyPointerAxisDiscrete", "a{sv}ui", (ref w) => { w.WriteDictionary(None); w.WriteUInt32(axis); w.WriteInt32(steps); });
    public override void Key(uint code, bool down) => Send(Remote, "NotifyKeyboardKeycode", "a{sv}iu", (ref w) => { w.WriteDictionary(None); w.WriteInt32((int)code); w.WriteUInt32(down ? 1u : 0); });
    public override void Symbol(uint symbol, bool down) => Send(Remote, "NotifyKeyboardKeysym", "a{sv}iu", (ref w) => { w.WriteDictionary(None); w.WriteInt32((int)symbol); w.WriteUInt32(down ? 1u : 0); });

    protected override void Offer(string[] types)
        => Send(Clipboard, "SetSelection", "a{sv}", (ref w) => w.WriteDictionary([KeyValuePair.Create("mime_types", VariantValue.Array(types))]));
    protected override Task<SafeFileHandle> ReadAsync(string type)
        => CallAsync(Service, Desktop, Clipboard, "SelectionRead", "os", (ref w) => { w.WriteObjectPath(_path); w.WriteString(type); }, static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
    protected override Task<SafeFileHandle> WriteAsync(uint serial)
        => CallAsync(Service, Desktop, Clipboard, "SelectionWrite", "ou", (ref w) => { w.WriteObjectPath(_path); w.WriteUInt32(serial); }, static (m, _) => m.GetBodyReader().ReadHandle<SafeFileHandle>()!);
    protected override void WriteDone(uint serial, bool ok) => Send(Clipboard, "SelectionWriteDone", "ub", (ref w) => { w.WriteUInt32(serial); w.WriteBool(ok); });

    public override void Dispose()
    {
        _pipewire?.Dispose();
        base.Dispose();
    }
}

/// <summary>Jemand am Gerät hat Nein gesagt. Ohne neue Verbindung fragt der Helfer nicht noch einmal.</summary>
internal sealed class WaylandDeniedException(string message) : InvalidOperationException(message);
