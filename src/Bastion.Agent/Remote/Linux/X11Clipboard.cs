using System.Runtime.Versioning;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Linux;

/// <summary>
/// Text-Zwischenablage unter X11. Dort liegt der Text nicht beim Server, sondern bei dem Programm, das ihn kopiert hat. Deshalb
/// läuft ein eigener Thread mit eigener Verbindung: Er gibt den Text des Technikers heraus und holt den des Geräts.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Clipboard : IClipboardAccess, IDisposable
{
    private const int SelectionNotify = 31, SelectionRequest = 30, PropertyNotify = 28;
    private readonly string _server;
    private readonly Lock _gate = new();
    private readonly Thread _thread;
    private volatile bool _stop;
    private string? _offer, _pending, _text;
    private long _sequence;

    // Nur vom eigenen Thread benutzt.
    private nint _display;
    private nuint _window, _clipboard, _utf8, _targets, _plain, _incr, _property;
    private int _ownerEvent;
    private MemoryStream? _parts;

    public X11Clipboard(string server)
    {
        _server = server;
        _thread = new Thread(Loop) { IsBackground = true, Name = "Zwischenablage" };
        _thread.Start();
    }

    public long Sequence => Interlocked.Read(ref _sequence);
    public string? GetText() { lock (_gate) return _text; }
    public void SetText(string text)
    {
        lock (_gate) { _pending = _text = text; }
        Interlocked.Increment(ref _sequence);
    }

    private void Loop()
    {
        _display = X11.XOpenDisplay(_server);
        if (_display == 0) return;
        _window = X11.XCreateSimpleWindow(_display, X11.XDefaultRootWindow(_display), 0, 0, 1, 1, 0, 0, 0);
        nuint Atom(string name) => X11.XInternAtom(_display, name, 0);
        (_clipboard, _utf8, _targets, _plain, _incr, _property) = (Atom("CLIPBOARD"), Atom("UTF8_STRING"), Atom("TARGETS"), Atom("text/plain;charset=utf-8"), Atom("INCR"), Atom("BASTION_CLIPBOARD"));
        X11.XSelectInput(_display, _window, 1 << 22 /* PropertyChangeMask */);
        if (X11.XFixesQueryExtension(_display, out _ownerEvent, out _) == 0) return;
        X11.XFixesSelectSelectionInput(_display, _window, _clipboard, 1 /* neuer Besitzer */);
        if (X11.XGetSelectionOwner(_display, _clipboard) != 0) Ask();
        X11.XFlush(_display);
        while (!_stop)
        {
            string? pending;
            lock (_gate) (pending, _pending) = (_pending, null);
            if (pending is not null)
            {
                _offer = pending;
                X11.XSetSelectionOwner(_display, _clipboard, _window, 0);
                X11.XFlush(_display);
            }
            while (X11.XPending(_display) > 0)
            {
                X11.XEvent e;
                X11.XNextEvent(_display, &e);
                Handle(&e);
            }
            Thread.Sleep(15);
        }
        X11.XCloseDisplay(_display);
    }

    private void Ask() => X11.XConvertSelection(_display, _clipboard, _utf8, _property, _window, 0);

    private void Handle(X11.XEvent* e)
    {
        if (e->Type == _ownerEvent)
        {
            if (e->Owner.Owner != _window && e->Owner.Owner != 0) { _offer = null; Ask(); }
        }
        else if (e->Type == SelectionRequest) Answer(e->Request);
        else if (e->Type == SelectionNotify && e->Notify.Property != 0) Receive(started: true);
        // Große Texte kommen in Stücken: jedes Löschen der Eigenschaft fordert das nächste an.
        else if (e->Type == PropertyNotify && _parts is not null && e->Property.Atom == _property && e->Property.State == 0) Receive(started: false);
    }

    private void Receive(bool started)
    {
        const int limit = RemoteDesktopProtocol.MaxClipboardChars * 4;
        if (X11.XGetWindowProperty(_display, _window, _property, 0, limit / 4, 1, 0, out var type, out var format, out var count, out _, out var data) != 0) return;
        try
        {
            if (started && type == _incr) { _parts = new MemoryStream(); return; }
            var bytes = format == 8 && data is not null ? new ReadOnlySpan<byte>(data, (int)count) : [];
            if (started) Take(Encoding.UTF8.GetString(bytes));
            else if (bytes.Length > 0 && _parts!.Length < limit) _parts.Write(bytes);
            else { var all = _parts!.ToArray(); _parts = null; Take(Encoding.UTF8.GetString(all)); }
        }
        finally { if (data is not null) X11.XFree((nint)data); X11.XFlush(_display); }
    }

    private void Take(string text)
    {
        if (text.Length == 0) return;
        lock (_gate) { if (_text == text) return; _text = text; }
        Interlocked.Increment(ref _sequence);
    }

    private void Answer(X11.XSelectionRequest request)
    {
        var property = request.Property == 0 ? request.Target : request.Property;
        var done = false;
        if (request.Selection == _clipboard && _offer is { } offer)
        {
            if (request.Target == _targets)
            {
                var list = stackalloc nuint[] { _targets, _utf8, _plain };
                X11.XChangeProperty(_display, request.Requestor, property, 4 /* ATOM */, 32, 0, (byte*)list, 3);
                done = true;
            }
            else if (request.Target == _utf8 || request.Target == _plain)
            {
                var bytes = Encoding.UTF8.GetBytes(offer);
                // Mehr nimmt der X-Server nicht auf einmal an.
                if (bytes.Length > 250_000) bytes = Encoding.UTF8.GetBytes(offer[..Math.Min(offer.Length, 80_000)]);
                fixed (byte* p = bytes) X11.XChangeProperty(_display, request.Requestor, property, request.Target, 8, 0, p, bytes.Length);
                done = true;
            }
        }
        X11.XEvent reply = default;
        reply.Notify = new X11.XSelectionNotify { Type = SelectionNotify, Display = request.Display, Requestor = request.Requestor, Selection = request.Selection, Target = request.Target, Property = done ? property : 0, Time = request.Time };
        X11.XSendEvent(_display, request.Requestor, 0, 0, &reply);
        X11.XFlush(_display);
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(500);
    }
}
