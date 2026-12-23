using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Mac;

/// <summary>Maus und Tastatur. Sondertasten schickt macOS nicht von selbst mit, jedes Ereignis nennt alle gedrückten.</summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacInput(MacScreen screen, Action<string> notice) : IInputInjector, IDisposable
{
    private const uint HidTap = 0;
    private const ulong Shift = 0x20000, Control = 0x40000, Option = 0x80000, Command = 0x100000, CapsLock = 0x10000, KeyKind = 0xA00000; // Ziffernblock und Fn

    internal static readonly Dictionary<ushort, ulong> Modifiers = new()
    {
        [0x38] = Shift | 0x2, [0x3C] = Shift | 0x4, [0x3B] = Control | 0x1, [0x3E] = Control | 0x2000,
        [0x3A] = Option | 0x20, [0x3D] = Option | 0x40, [0x37] = Command | 0x8, [0x36] = Command | 0x10,
    };

    private readonly nint _source = MacNative.CGEventSourceCreate(1);
    private readonly HashSet<ushort> _keys = [];
    private readonly HashSet<int> _buttons = [];
    private readonly bool _iso = MacNative.KBGetLayoutType(MacNative.LMGetKbdType()) == 0x49534F20; // „ISO “: europäische Tastatur
    private readonly Stopwatch _asked = new();
    private bool _caps, _trusted;
    private CGPoint _at;
    private (long Time, int Button, CGPoint At, int Count) _click;

    /// <summary>Ohne die Freigabe verwirft macOS alles wortlos. Der Techniker soll wissen, warum nichts geschieht.</summary>
    private bool Allowed()
    {
        if (_trusted) return true;
        if (_asked.IsRunning && _asked.Elapsed < TimeSpan.FromSeconds(2)) return false;
        if (MacNative.AXIsProcessTrusted())
        {
            if (_asked.IsRunning) notice("Maus und Tastatur sind jetzt freigegeben.");
            return _trusted = true;
        }
        if (!_asked.IsRunning)
        {
            MacNative.AskForInput();
            notice(MacPermissions.InputText(Environment.OSVersion.Version));
        }
        _asked.Restart();
        return false;
    }

    /// <summary>Gleich zu Beginn prüfen, nicht erst beim ersten Klick.</summary>
    public void Check() => Allowed();

    private ulong Flags() => _keys.Aggregate(_caps ? CapsLock : 0, (sum, k) => sum | Modifiers.GetValueOrDefault(k)) | 0x100;

    private void Post(nint e, ulong keep = 0)
    {
        if (e == 0) return;
        MacNative.CGEventSetFlags(e, MacNative.CGEventGetFlags(e) & keep | Flags());
        MacNative.CGEventPost(HidTap, e);
        MacNative.CFRelease(e);
    }

    public void MouseMove(int x, int y)
    {
        if (!Allowed()) return;
        _at = screen.ToDesktop(x, y);
        // Mit gedrückter Taste heißt die Bewegung „Ziehen“.
        var (type, button) = _buttons.Contains(0) ? (6u, 0u) : _buttons.Contains(2) ? (7u, 1u) : _buttons.Contains(1) ? (27u, 2u) : (5u, 0u);
        var e = MacNative.CGEventCreateMouseEvent(_source, type, _at, button);
        if (e != 0 && type != 5) MacNative.CGEventSetIntegerValueField(e, 1, _click.Count);
        Post(e);
    }

    public void MouseButton(int button, bool down, int x, int y)
    {
        if (button is < 0 or > 2 || !Allowed()) return;
        _at = screen.ToDesktop(x, y);
        if (down)
        {
            _click = (Environment.TickCount64, button, _at, NextClick(_click, Environment.TickCount64, button, _at));
            _buttons.Add(button);
        }
        else _buttons.Remove(button);
        Press(button, down);
    }

    /// <summary>macOS zählt Doppelklicks nicht selbst mit, das muss im Ereignis stehen.</summary>
    internal static int NextClick((long Time, int Button, CGPoint At, int Count) last, long now, int button, CGPoint at)
        => last.Count > 0 && last.Button == button && now - last.Time <= 500 && Math.Abs(at.X - last.At.X) <= 4 && Math.Abs(at.Y - last.At.Y) <= 4 ? last.Count % 3 + 1 : 1;

    private void Press(int button, bool down)
    {
        var (type, number) = button switch { 0 => (down ? 1u : 2u, 0u), 2 => (down ? 3u : 4u, 1u), _ => (down ? 25u : 26u, 2u) }; // im Browser ist 1 die mittlere Taste
        var e = MacNative.CGEventCreateMouseEvent(_source, type, _at, number);
        if (e != 0) MacNative.CGEventSetIntegerValueField(e, 1 /* Zahl der Klicks */, _click.Count);
        Post(e);
    }

    public void MouseWheel(int vertical, int horizontal)
    {
        if (!Allowed()) return;
        // Eine Raste sind 120 Einheiten, das entspricht hier etwa drei Zeilen. Nach rechts zählt macOS negativ.
        Post(MacNative.CGEventCreateScrollWheelEvent2(_source, 0 /* Bildpunkte */, 2, vertical * 2 / 5, -horizontal * 2 / 5, 0));
    }

    public void Key(string code, bool down)
    {
        if (!MacKeys.TryGet(code, _iso, out var key) || !Allowed()) return;
        if (code == "CapsLock") { if (down) _caps = !_caps; return; }
        Press(key, down);
    }

    private void Press(ushort key, bool down)
    {
        if (down) _keys.Add(key); else _keys.Remove(key);
        Post(MacNative.CGEventCreateKeyboardEvent(_source, key, down), KeyKind);
    }

    /// <summary>Geht unabhängig vom Tastaturlayout: Das Ereignis bringt die Zeichen selbst mit.</summary>
    public void TypeText(string text)
    {
        if (!Allowed()) return;
        var chars = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value == '\r') continue;
            if (rune.Value is '\n' or '\t') { Stroke(rune.Value == '\n' ? MacKeys.Return : MacKeys.Tab); continue; }
            var length = rune.EncodeToUtf16(new Span<char>(chars, 2));
            foreach (var down in new[] { true, false })
            {
                var e = MacNative.CGEventCreateKeyboardEvent(_source, 0, down);
                if (e == 0) continue;
                MacNative.CGEventKeyboardSetUnicodeString(e, (nuint)length, chars);
                Post(e);
            }
            Thread.Sleep(4);
        }
    }

    private void Stroke(ushort key)
    {
        Press(key, true);
        Press(key, false);
        Thread.Sleep(4);
    }

    public bool LockScreen()
    {
        // Denselben Weg nimmt das Apfel-Menü. Eine öffentliche Funktion gibt es dafür nicht.
        if (!NativeLibrary.TryLoad("/System/Library/PrivateFrameworks/login.framework/Versions/Current/login", out var login)
            || !NativeLibrary.TryGetExport(login, "SACLockScreenImmediate", out var function)) return false;
        return ((delegate* unmanaged<int>)function)() == 0;
    }

    /// <summary>Beim Trennen darf keine Taste gedrückt bleiben.</summary>
    public void Dispose()
    {
        if (_trusted)
        {
            foreach (var key in _keys.ToList()) Press(key, false);
            foreach (var button in _buttons) Press(button, false);
        }
        if (_source != 0) MacNative.CFRelease(_source);
    }
}

/// <summary>Tastennummern von macOS zu KeyboardEvent.code aus dem Browser.</summary>
internal static class MacKeys
{
    public const ushort Return = 0x24, Tab = 0x30;

    private static readonly Dictionary<string, ushort> Map = new(StringComparer.Ordinal)
    {
        ["KeyA"] = 0x00, ["KeyS"] = 0x01, ["KeyD"] = 0x02, ["KeyF"] = 0x03, ["KeyH"] = 0x04, ["KeyG"] = 0x05, ["KeyZ"] = 0x06, ["KeyX"] = 0x07, ["KeyC"] = 0x08, ["KeyV"] = 0x09,
        ["IntlBackslash"] = 0x0A, ["KeyB"] = 0x0B, ["KeyQ"] = 0x0C, ["KeyW"] = 0x0D, ["KeyE"] = 0x0E, ["KeyR"] = 0x0F, ["KeyY"] = 0x10, ["KeyT"] = 0x11,
        ["Digit1"] = 0x12, ["Digit2"] = 0x13, ["Digit3"] = 0x14, ["Digit4"] = 0x15, ["Digit6"] = 0x16, ["Digit5"] = 0x17, ["Equal"] = 0x18, ["Digit9"] = 0x19, ["Digit7"] = 0x1A,
        ["Minus"] = 0x1B, ["Digit8"] = 0x1C, ["Digit0"] = 0x1D, ["BracketRight"] = 0x1E, ["KeyO"] = 0x1F, ["KeyU"] = 0x20, ["BracketLeft"] = 0x21, ["KeyI"] = 0x22, ["KeyP"] = 0x23,
        ["Enter"] = Return, ["KeyL"] = 0x25, ["KeyJ"] = 0x26, ["Quote"] = 0x27, ["KeyK"] = 0x28, ["Semicolon"] = 0x29, ["Backslash"] = 0x2A, ["Comma"] = 0x2B, ["Slash"] = 0x2C,
        ["KeyN"] = 0x2D, ["KeyM"] = 0x2E, ["Period"] = 0x2F, ["Tab"] = Tab, ["Space"] = 0x31, ["Backquote"] = 0x32, ["Backspace"] = 0x33, ["Escape"] = 0x35,
        ["MetaRight"] = 0x36, ["OSRight"] = 0x36, ["MetaLeft"] = 0x37, ["OSLeft"] = 0x37, ["ShiftLeft"] = 0x38, ["CapsLock"] = 0x39, ["AltLeft"] = 0x3A, ["ControlLeft"] = 0x3B,
        ["ShiftRight"] = 0x3C, ["AltRight"] = 0x3D, ["ControlRight"] = 0x3E,
        ["NumpadDecimal"] = 0x41, ["NumpadMultiply"] = 0x43, ["NumpadAdd"] = 0x45, ["NumLock"] = 0x47, ["NumpadDivide"] = 0x4B, ["NumpadEnter"] = 0x4C, ["NumpadSubtract"] = 0x4E,
        ["Numpad0"] = 0x52, ["Numpad1"] = 0x53, ["Numpad2"] = 0x54, ["Numpad3"] = 0x55, ["Numpad4"] = 0x56, ["Numpad5"] = 0x57, ["Numpad6"] = 0x58, ["Numpad7"] = 0x59, ["Numpad8"] = 0x5B, ["Numpad9"] = 0x5C,
        ["IntlYen"] = 0x5D, ["IntlRo"] = 0x5E, ["F5"] = 0x60, ["F6"] = 0x61, ["F7"] = 0x62, ["F3"] = 0x63, ["F8"] = 0x64, ["F9"] = 0x65, ["F11"] = 0x67, ["F10"] = 0x6D, ["ContextMenu"] = 0x6E, ["F12"] = 0x6F,
        ["PrintScreen"] = 0x69, ["ScrollLock"] = 0x6B, ["Insert"] = 0x72, ["Home"] = 0x73, ["PageUp"] = 0x74, ["Delete"] = 0x75, ["F4"] = 0x76, ["End"] = 0x77, ["F2"] = 0x78, ["PageDown"] = 0x79, ["F1"] = 0x7A,
        ["ArrowLeft"] = 0x7B, ["ArrowRight"] = 0x7C, ["ArrowDown"] = 0x7D, ["ArrowUp"] = 0x7E,
        ["AudioVolumeUp"] = 0x48, ["AudioVolumeDown"] = 0x49, ["AudioVolumeMute"] = 0x4A,
    };

    /// <param name="iso">Auf europäischen Tastaturen haben die Taste links der 1 und die Taste neben der linken Umschalttaste vertauschte Nummern.</param>
    public static bool TryGet(string code, bool iso, out ushort key)
        => Map.TryGetValue(iso ? code switch { "Backquote" => "IntlBackslash", "IntlBackslash" => "Backquote", _ => code } : code, out key);
}
