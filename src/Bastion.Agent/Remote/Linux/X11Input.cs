using System.Runtime.Versioning;
using System.Text;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Maus und Tastatur über die Erweiterung XTest. Tasten gehen als Tastennummern raus, es gilt das Layout des Geräts.</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class X11Input : IInputInjector, IDisposable
{
    private readonly X11Screen _screen;
    private readonly HashSet<uint> _keys = [], _buttons = [];
    private int _wheelY, _wheelX;

    public X11Input(X11Screen screen)
    {
        _screen = screen;
        if (X11.XTestQueryExtension(Display, out _, out _, out _, out _) == 0) throw new InvalidOperationException("Dem X-Server fehlt die Erweiterung XTest.");
    }

    private nint Display => _screen.Display;

    public void MouseMove(int x, int y)
    {
        X11.XTestFakeMotionEvent(Display, -1, x, y, 0);
        X11.XFlush(Display);
    }

    public void MouseButton(int button, bool down, int x, int y)
    {
        var number = button switch { 0 => 1u, 1 => 2u, 2 => 3u, _ => 0u };
        if (number == 0) return;
        X11.XTestFakeMotionEvent(Display, -1, x, y, 0);
        X11.XTestFakeButtonEvent(Display, number, down ? 1 : 0, 0);
        if (down) _buttons.Add(number); else _buttons.Remove(number);
        X11.XFlush(Display);
    }

    public void MouseWheel(int vertical, int horizontal)
    {
        Wheel(ref _wheelY, vertical, 4, 5);
        Wheel(ref _wheelX, horizontal, 7, 6);
        X11.XFlush(Display);
    }

    /// <summary>X11 kennt nur ganze Rasten (120 Einheiten), Touchpads schicken kleinere Schritte.</summary>
    private void Wheel(ref int sum, int delta, uint positive, uint negative)
    {
        sum += delta;
        for (; Math.Abs(sum) >= 120; sum -= Math.Sign(sum) * 120)
        {
            var button = sum > 0 ? positive : negative;
            X11.XTestFakeButtonEvent(Display, button, 1, 0);
            X11.XTestFakeButtonEvent(Display, button, 0, 0);
        }
    }

    public void Key(string code, bool down)
    {
        if (LinuxKeys.Of(code) is not (> 0 and var key)) return;
        Press((uint)key + 8, down);
        X11.XFlush(Display);
    }

    private void Press(uint keycode, bool down)
    {
        X11.XTestFakeKeyEvent(Display, keycode, down ? 1 : 0, 0);
        if (down) _keys.Add(keycode); else _keys.Remove(keycode);
    }

    public void TypeText(string text) => Type(text, TimeSpan.FromMilliseconds(2));
    public void TypeKeys(string text) => Type(text, TimeSpan.FromMilliseconds(8));

    private void Type(string text, TimeSpan pause)
    {
        X11.XDisplayKeycodes(Display, out var min, out var max);
        var map = X11.XGetKeyboardMapping(Display, (byte)min, max - min + 1, out var per);
        if (map is null) return;
        try
        {
            X11.XkbState state;
            var group = X11.XkbGetState(Display, 0x100 /* aktuelle Tastatur */, &state) == 0 ? state.Group : 0;
            var keys = Layout(new ReadOnlySpan<nuint>(map, (max - min + 1) * per), per, min, group);
            // Zeichen, die das Layout nicht kennt, liegen kurz auf einer freien Taste.
            var spare = Enumerable.Range(min, max - min + 1).LastOrDefault(k => new ReadOnlySpan<nuint>(map + (k - min) * per, per).IndexOfAnyExcept((nuint)0) < 0);
            var used = false;
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value == '\r') continue;
                var symbol = KeySym(rune);
                if (keys.TryGetValue(symbol, out var hit)) Stroke(hit.Keycode, hit.Level);
                else if (spare > 0)
                {
                    Assign(spare, per, symbol);
                    used = true;
                    Stroke((uint)spare, 0);
                    X11.XSync(Display, 0);
                    Thread.Sleep(25); // Programme lesen die Belegung erst beim Tastendruck neu ein
                }
                X11.XFlush(Display);
                Thread.Sleep(pause);
            }
            if (used) { Thread.Sleep(50); Assign(spare, per, 0); }
        }
        finally { X11.XFree((nint)map); }
    }

    private void Assign(int keycode, int per, nuint symbol)
    {
        var symbols = stackalloc nuint[per];
        for (var i = 0; i < per; i++) symbols[i] = symbol;
        X11.XChangeKeyboardMapping(Display, keycode, per, symbols, 1);
        X11.XSync(Display, 0);
        if (symbol != 0) Thread.Sleep(15);
    }

    /// <summary>level: 0 ohne, 1 Umschalt, 2 AltGr, 3 beides.</summary>
    private void Stroke(uint keycode, int level)
    {
        if ((level & 2) != 0) Press(LinuxKeys.RightAlt + 8, true);
        if ((level & 1) != 0) Press(LinuxKeys.LeftShift + 8, true);
        Press(keycode, true);
        Press(keycode, false);
        if ((level & 1) != 0) Press(LinuxKeys.LeftShift + 8, false);
        if ((level & 2) != 0) Press(LinuxKeys.RightAlt + 8, false);
    }

    /// <summary>
    /// Belegung nach Zeichen. X11 legt je Taste ab: Gruppe 1 ohne und mit Umschalt, Gruppe 2 ebenso, danach Gruppe 1 mit AltGr
    /// (ohne und mit Umschalt), dann Gruppe 2 mit AltGr. Bei mehreren Treffern gewinnt der einfachste.
    /// </summary>
    internal static Dictionary<nuint, (uint Keycode, int Level)> Layout(ReadOnlySpan<nuint> map, int per, int min, int group)
    {
        var result = new Dictionary<nuint, (uint, int)>();
        var first = group == 1 && per >= 4 ? 2 : 0;
        int[] columns = [first, first + 1, first + 4, first + 5];
        for (var level = 0; level < 4; level++)
            for (var key = 0; key < map.Length / per; key++)
                if (columns[level] < per && map[key * per + columns[level]] is not 0 and var symbol) result.TryAdd(symbol, ((uint)(key + min), level));
        return result;
    }

    /// <summary>Latin-1 heißt in X11 wie in Unicode, alles andere hat den Zusatz 0x01000000. Ausnahmen: Euro, Eingabe und Tabulator.</summary>
    internal static nuint KeySym(Rune rune) => rune.Value switch
    {
        '\n' => 0xFF0D, '\t' => 0xFF09, '€' => 0x20AC,
        (>= 0x20 and <= 0x7E) or (>= 0xA0 and <= 0xFF) => (nuint)rune.Value,
        _ => 0x01000000 | (nuint)rune.Value,
    };

    /// <summary>logind sagt dem Desktop, dass er sperren soll. Das klappt mit GNOME, KDE, Cinnamon und Xfce.</summary>
    public bool LockScreen() => LinuxSessions.Lock();

    /// <summary>Beim Trennen darf keine Taste gedrückt bleiben.</summary>
    public void Dispose()
    {
        if (Display == 0) return;
        foreach (var key in _keys.ToList()) Press(key, false);
        foreach (var button in _buttons) X11.XTestFakeButtonEvent(Display, button, 0, 0);
        X11.XSync(Display, 0);
    }
}
