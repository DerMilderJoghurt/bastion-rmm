namespace Bastion.Agent.Remote;

/// <summary>
/// Übersetzt KeyboardEvent.code aus dem Browser in PC-Scancodes (Set 1). Scancodes beschreiben die
/// physische Taste, das Tastaturlayout des Geräts bestimmt dann das Zeichen. Bei gleichem Layout auf
/// beiden Seiten (z. B. Deutsch) kommt genau das an, was getippt wird.
/// </summary>
public static class KeyCodes
{
    public readonly record struct ScanCode(ushort Code, bool Extended);

    private static readonly Dictionary<string, ScanCode> Map = Build();

    public static bool TryGet(string code, out ScanCode scan) => Map.TryGetValue(code, out scan);

    private static Dictionary<string, ScanCode> Build()
    {
        var m = new Dictionary<string, ScanCode>(StringComparer.Ordinal);
        void N(string code, ushort sc) => m[code] = new ScanCode(sc, false);
        void E(string code, ushort sc) => m[code] = new ScanCode(sc, true);

        N("Escape", 0x01);
        string[] digits = ["Digit1", "Digit2", "Digit3", "Digit4", "Digit5", "Digit6", "Digit7", "Digit8", "Digit9", "Digit0"];
        for (var i = 0; i < digits.Length; i++) N(digits[i], (ushort)(0x02 + i));
        N("Minus", 0x0C); N("Equal", 0x0D); N("Backspace", 0x0E); N("Tab", 0x0F);
        var row1 = "QWERTYUIOP"; for (var i = 0; i < row1.Length; i++) N("Key" + row1[i], (ushort)(0x10 + i));
        N("BracketLeft", 0x1A); N("BracketRight", 0x1B); N("Enter", 0x1C); N("ControlLeft", 0x1D);
        var row2 = "ASDFGHJKL"; for (var i = 0; i < row2.Length; i++) N("Key" + row2[i], (ushort)(0x1E + i));
        N("Semicolon", 0x27); N("Quote", 0x28); N("Backquote", 0x29); N("ShiftLeft", 0x2A); N("Backslash", 0x2B);
        var row3 = "ZXCVBNM"; for (var i = 0; i < row3.Length; i++) N("Key" + row3[i], (ushort)(0x2C + i));
        N("Comma", 0x33); N("Period", 0x34); N("Slash", 0x35); N("ShiftRight", 0x36); N("NumpadMultiply", 0x37);
        N("AltLeft", 0x38); N("Space", 0x39); N("CapsLock", 0x3A);
        for (var i = 0; i < 10; i++) N("F" + (i + 1), (ushort)(0x3B + i));
        N("NumLock", 0x45); N("ScrollLock", 0x46);
        N("Numpad7", 0x47); N("Numpad8", 0x48); N("Numpad9", 0x49); N("NumpadSubtract", 0x4A);
        N("Numpad4", 0x4B); N("Numpad5", 0x4C); N("Numpad6", 0x4D); N("NumpadAdd", 0x4E);
        N("Numpad1", 0x4F); N("Numpad2", 0x50); N("Numpad3", 0x51); N("Numpad0", 0x52); N("NumpadDecimal", 0x53);
        N("IntlBackslash", 0x56); // Taste <>| auf deutschen Tastaturen
        N("F11", 0x57); N("F12", 0x58);
        N("IntlRo", 0x73); N("IntlYen", 0x7D);

        E("NumpadEnter", 0x1C); E("ControlRight", 0x1D); E("NumpadDivide", 0x35); E("PrintScreen", 0x37);
        E("AltRight", 0x38); // AltGr
        E("Home", 0x47); E("ArrowUp", 0x48); E("PageUp", 0x49); E("ArrowLeft", 0x4B); E("ArrowRight", 0x4D);
        E("End", 0x4F); E("ArrowDown", 0x50); E("PageDown", 0x51); E("Insert", 0x52); E("Delete", 0x53);
        E("MetaLeft", 0x5B); E("MetaRight", 0x5C); E("ContextMenu", 0x5D);
        E("AudioVolumeMute", 0x20); E("AudioVolumeDown", 0x2E); E("AudioVolumeUp", 0x30);
        E("MediaPlayPause", 0x22); E("MediaStop", 0x24); E("MediaTrackPrevious", 0x10); E("MediaTrackNext", 0x19);
        // Ältere Browser melden die Windows-Taste als "OSLeft"/"OSRight".
        E("OSLeft", 0x5B); E("OSRight", 0x5C);
        return m;
    }
}
