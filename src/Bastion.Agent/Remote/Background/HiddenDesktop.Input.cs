using System.Runtime.InteropServices;
using Bastion.Agent.Remote.Windows;
using static Bastion.Agent.Remote.Background.HiddenNative;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Eingaben auf der verborgenen Arbeitsfläche. SendInput träfe den Bildschirm des Benutzers, deshalb gehen Maus und Tastatur als Nachrichten
/// direkt an das passende Fenster. Verschieben, Größe ändern und die Knöpfe der Titelleiste übernimmt dieser Teil selbst, weil Windows dabei
/// auf die echte Maus schaut.
/// </summary>
internal sealed partial class HiddenDesktop
{
    private sealed record Drag(IntPtr Window, int Hit, POINT From, RECT Start);
    private sealed record Click(IntPtr Window, int Button, POINT At, long Time);

    private Drag? _drag;
    private Click? _last;
    private IntPtr _active;
    /// <summary>Fenster, auf dem die Taste gedrückt wurde. Bis zum Loslassen bekommt es alle Bewegungen, wie bei einer echten Maus.</summary>
    private IntPtr _pressed;
    private int _pressedHit;
    private POINT _mouse;
    private int _buttons; // MK_LBUTTON 1, MK_RBUTTON 2, MK_MBUTTON 16

    private static IntPtr Point(int x, int y) => new((y << 16) | (x & 0xFFFF));

    private static IntPtr ClientPoint(IntPtr hwnd, POINT p)
    {
        ScreenToClient(hwnd, ref p);
        return Point(p.X, p.Y);
    }

    private static int HitTest(IntPtr hwnd, POINT p)
        => SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, Point(p.X, p.Y), SMTO_ABORTIFHUNG, 200, out var hit) == IntPtr.Zero ? HTCLIENT : unchecked((int)(long)hit);

    private static IntPtr Under(POINT p)
    {
        var hwnd = WindowFromPoint(p);
        while (hwnd != IntPtr.Zero && HitTest(hwnd, p) == HTTRANSPARENT && GetAncestor(hwnd, GA_PARENT) is var parent && parent != IntPtr.Zero) hwnd = parent;
        return hwnd;
    }

    private static GUITHREADINFO Gui(IntPtr hwnd)
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        GetGUIThreadInfo(Native.GetWindowThreadProcessId(hwnd, out _), ref info);
        return info;
    }

    private static bool IsMenu(IntPtr hwnd) => ClassOf(hwnd) == "#32768";

    public void MouseMove(int x, int y)
    {
        _input = Environment.TickCount64;
        var p = _mouse = new POINT { X = x, Y = y };
        if (_drag is { } drag) { Move(drag, p); return; }
        var target = _pressed != IntPtr.Zero ? _pressed : Under(p);
        if (target == IntPtr.Zero) return;
        if (IsMenu(target)) { SelectMenuItem(target, p); return; }
        if (_pressed == IntPtr.Zero && Gui(target).hwndCapture is var capture && capture != IntPtr.Zero) target = capture;
        PostMessage(target, WM_MOUSEMOVE, _buttons, ClientPoint(target, p));
    }

    public void MouseButton(int button, bool down, int x, int y)
    {
        _input = Environment.TickCount64;
        var p = new POINT { X = x, Y = y };
        var (press, release, twice, flag) = button switch
        {
            0 => (WM_LBUTTONDOWN, WM_LBUTTONUP, WM_LBUTTONDBLCLK, 1),
            1 => (WM_MBUTTONDOWN, WM_MBUTTONUP, WM_MBUTTONDBLCLK, 16),
            2 => (WM_RBUTTONDOWN, WM_RBUTTONUP, WM_RBUTTONDBLCLK, 2),
            _ => (0u, 0u, 0u, 0),
        };
        if (flag == 0) return;
        if (!down) { Release(button, release, flag, p); return; }

        var target = Under(p);
        if (target == IntPtr.Zero) return;
        if (IsMenu(target)) { _pressed = target; _pressedHit = HTCLIENT; return; } // ausgewählt wird beim Loslassen
        var root = GetAncestor(target, GA_ROOT);
        ToFront(root);
        if (!IsWindowEnabled(root)) return;

        var doubled = _last is { } last && last.Window == target && last.Button == button && Environment.TickCount64 - last.Time < 500 && Math.Abs(last.At.X - x) < 4 && Math.Abs(last.At.Y - y) < 4;
        _last = doubled ? null : new Click(target, button, p, Environment.TickCount64);
        var hit = HitTest(target, p);
        (_pressed, _pressedHit) = (target, hit);
        if (hit == HTCLIENT)
        {
            _buttons |= flag;
            PostMessage(target, doubled && (GetClassLong(target, GCL_STYLE) & CS_DBLCLKS) != 0 ? twice : press, _buttons, ClientPoint(target, p));
            return;
        }
        if (button != 0) return;
        switch (hit)
        {
            case HTCAPTION when doubled:
                _pressed = IntPtr.Zero;
                Command(root, IsZoomed(root) ? SC_RESTORE : SC_MAXIMIZE);
                break;
            case HTCAPTION when !IsZoomed(root):
            case >= HTLEFT and <= HTBOTTOMRIGHT:
                if (GetWindowRect(root, out var rect)) _drag = new Drag(root, hit, p, rect);
                break;
            case HTCAPTION or HTMINBUTTON or HTMAXBUTTON or HTCLOSE:
                break; // wirkt erst beim Loslassen
            default: // Menüleiste, Symbol, Bildlaufleiste
                _buttons |= flag;
                PostMessage(target, WM_NCLBUTTONDOWN, hit, Point(x, y));
                break;
        }
    }

    private void Release(int button, uint release, int flag, POINT p)
    {
        var (target, hit) = (_pressed, _pressedHit);
        _pressed = IntPtr.Zero;
        _buttons &= ~flag;
        if (_drag is { } drag) { Move(drag, p); _drag = null; return; }
        if (target == IntPtr.Zero || !IsWindow(target)) return;
        if (IsMenu(target)) { if (button != 1) ChooseMenuItem(p); return; }
        if (hit == HTCLIENT) { PostMessage(target, release, _buttons, ClientPoint(target, p)); return; }
        var root = GetAncestor(target, GA_ROOT);
        if (button == 2) { PostMessage(target, WM_NCRBUTTONUP, hit, Point(p.X, p.Y)); return; }
        if (button != 0) return;
        switch (hit)
        {
            case HTCAPTION: break;
            case HTMINBUTTON or HTMAXBUTTON or HTCLOSE:
                if (HitTest(target, p) == hit) Command(root, hit == HTCLOSE ? SC_CLOSE : hit == HTMINBUTTON ? SC_MINIMIZE : IsZoomed(root) ? SC_RESTORE : SC_MAXIMIZE);
                break;
            default:
                // Bildlaufleisten warten in einer eigenen Schleife auf das Loslassen im Fenster selbst.
                PostMessage(target, WM_LBUTTONUP, IntPtr.Zero, ClientPoint(target, p));
                PostMessage(target, WM_NCLBUTTONUP, hit, Point(p.X, p.Y));
                break;
        }
    }

    private static void Command(IntPtr hwnd, int command) => PostMessage(hwnd, WM_SYSCOMMAND, command, IntPtr.Zero);

    private static void Move(Drag drag, POINT p)
    {
        const int min = 80;
        int dx = p.X - drag.From.X, dy = p.Y - drag.From.Y;
        var r = drag.Start;
        if (drag.Hit == HTCAPTION)
        {
            SetWindowPos(drag.Window, IntPtr.Zero, r.Left + dx, Math.Max(0, r.Top + dy), 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            return;
        }
        if (drag.Hit is HTLEFT or HTTOPLEFT or HTBOTTOMLEFT) r.Left = Math.Min(r.Left + dx, r.Right - min);
        if (drag.Hit is HTRIGHT or HTTOPRIGHT or HTBOTTOMRIGHT) r.Right = Math.Max(r.Right + dx, r.Left + min);
        if (drag.Hit is HTTOP or HTTOPLEFT or HTTOPRIGHT) r.Top = Math.Min(r.Top + dy, r.Bottom - min);
        if (drag.Hit is HTBOTTOM or HTBOTTOMLEFT or HTBOTTOMRIGHT) r.Bottom = Math.Max(r.Bottom + dy, r.Top + min);
        SetWindowPos(drag.Window, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
    }

    public void MouseWheel(int vertical, int horizontal)
    {
        _input = Environment.TickCount64;
        var target = Under(_mouse);
        if (target == IntPtr.Zero) return;
        if (vertical != 0) PostMessage(target, WM_MOUSEWHEEL, new IntPtr((vertical << 16) | _buttons), Point(_mouse.X, _mouse.Y));
        if (horizontal != 0) PostMessage(target, WM_MOUSEHWHEEL, new IntPtr((horizontal << 16) | _buttons), Point(_mouse.X, _mouse.Y));
    }

    // ---- Menüs ----
    private static int MenuItemAt(IntPtr menuWindow, POINT p)
        => SendMessageTimeout(menuWindow, MN_GETHMENU, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out var menu) == IntPtr.Zero || menu == IntPtr.Zero ? -1 : MenuItemFromPoint(IntPtr.Zero, menu, p);

    private static void SelectMenuItem(IntPtr menuWindow, POINT p)
    {
        if (MenuItemAt(menuWindow, p) is >= 0 and var item) PostMessage(menuWindow, MN_SELECTITEM, item, IntPtr.Zero);
    }

    private static void ChooseMenuItem(POINT p)
    {
        var window = Under(p);
        if (window == IntPtr.Zero || !IsMenu(window) || MenuItemAt(window, p) is not (>= 0 and var item)) return;
        PostMessage(window, MN_SELECTITEM, item, IntPtr.Zero);
        PostMessage(window, WM_KEYDOWN, VK_RETURN, IntPtr.Zero);
    }

    // ---- Tastatur ----
    private readonly HashSet<string> _held = [];
    private uint _attachedThread;
    private bool _altAlone;
    private char _dead;

    private bool Shift => _held.Contains("ShiftLeft") || _held.Contains("ShiftRight");
    private bool AltGr => _held.Contains("AltRight");
    private bool Control => !AltGr && (_held.Contains("ControlLeft") || _held.Contains("ControlRight"));
    private bool Alt => _held.Contains("AltLeft");

    private static bool IsModifier(string code) => code is "ShiftLeft" or "ShiftRight" or "ControlLeft" or "ControlRight" or "AltLeft" or "AltRight";

    /// <summary>Fenster mit der Eingabemarke. Ist das zuletzt benutzte schon zu, nimmt das vorderste die Tasten.</summary>
    private IntPtr Focus()
    {
        if (!IsWindow(_active) || !IsWindowVisible(_active) || IsIconic(_active))
        {
            _active = TopLevel().FirstOrDefault(h => Shown(h) && !IsIconic(h) && IsWindowEnabled(h) && Title(h).Length > 0);
            if (_active == IntPtr.Zero) return IntPtr.Zero;
            var front = _active;
            WithThreadOf(front, () => SetActiveWindow(front));
        }
        var info = Gui(_active);
        return info.hwndFocus != IntPtr.Zero ? info.hwndFocus : info.hwndActive != IntPtr.Zero ? info.hwndActive : _active;
    }

    public void Key(string code, bool down)
    {
        _input = Environment.TickCount64;
        if (code is "MetaLeft" or "MetaRight" or "OSLeft" or "OSRight" || !KeyCodes.TryGet(code, out var scan)) return;
        if (IsModifier(code))
        {
            if (down) _held.Add(code); else _held.Remove(code);
            if (code == "AltLeft")
            {
                // Alt allein öffnet die Menüleiste.
                if (!down && _altAlone && Focus() is var f && f != IntPtr.Zero) Command(GetAncestor(f, GA_ROOT), SC_KEYMENU);
                _altAlone = down;
            }
            SyncModifiers();
            return;
        }
        _altAlone = false;
        if (down && Alt && code == "Tab") { NextWindow(); return; }
        var focus = Focus();
        if (focus == IntPtr.Zero) return;
        var thread = Native.GetWindowThreadProcessId(focus, out _);
        var layout = Native.GetKeyboardLayout(thread);
        var vk = Native.MapVirtualKeyExW(scan.Code | (scan.Extended ? 0xE000u : 0), 3, layout);
        if (vk == 0) return;
        if (code is "Numpad0" or "Numpad1" or "Numpad2" or "Numpad3" or "Numpad4" or "Numpad5" or "Numpad6" or "Numpad7" or "Numpad8" or "Numpad9") vk = 0x60 + (uint)(code[6] - '0');
        else if (code == "NumpadDecimal") vk = 0x6E;

        // Zeichen gehen als fertige Zeichen hinaus: So stimmen sie auch ohne echten Tastaturzustand im Zielprogramm.
        if (!Control && !Alt && Characters(vk, scan.Code, layout, down) is { } text)
        {
            foreach (var c in text) PostMessage(focus, WM_CHAR, c, new IntPtr(1 | (scan.Code << 16)));
            return;
        }
        var system = Alt && !Control;
        long l = 1 | ((long)scan.Code << 16) | (scan.Extended ? 1L << 24 : 0) | (system ? 1L << 29 : 0) | (down ? 0 : 0xC0000000L);
        PostMessage(focus, (system, down) switch { (false, true) => WM_KEYDOWN, (false, false) => WM_KEYUP, (true, true) => WM_SYSKEYDOWN, _ => WM_SYSKEYUP }, new IntPtr(vk), unchecked((IntPtr)l));
    }

    /// <summary>Druckbares Zeichen zu einer Taste, leer beim Loslassen oder bei einer toten Taste, null bei Tasten ohne Zeichen.</summary>
    private string? Characters(uint vk, ushort scan, IntPtr layout, bool down)
    {
        var state = new byte[256];
        if (Shift) state[VK_SHIFT] = 0x80;
        if (AltGr) state[VK_CONTROL] = state[VK_MENU] = 0x80;
        var buffer = new char[8];
        // 4 = den Zustand des Systems nicht verändern, sonst käme eine tote Taste beim Benutzer an.
        var count = ToUnicodeEx(vk, scan, state, buffer, buffer.Length, 4, layout);
        if (count == 0 || count > 0 && buffer[0] < ' ' || buffer[0] == '\u007F') return null;
        if (!down) return "";
        if (count < 0) { _dead = buffer[0]; return ""; }
        var text = new string(buffer, 0, count);
        if (_dead == 0) return text;
        var combined = Combine(_dead, text);
        _dead = '\0';
        return combined;
    }

    /// <summary>Tote Taste und Buchstabe: „´“ und „e“ ergeben „é“. Passt beides nicht zusammen, kommen beide Zeichen.</summary>
    internal static string Combine(char dead, string text)
    {
        var mark = dead switch { '´' or '\'' => '\u0301', '`' => '\u0300', '^' => '\u0302', '¨' or '"' => '\u0308', '~' => '\u0303', '°' => '\u030A', '¸' => '\u0327', _ => '\0' };
        if (text == " ") return dead.ToString();
        if (mark == 0) return dead + text;
        // Der Agent läuft ohne Sprachdaten (InvariantGlobalization), deshalb eine kleine eigene Tabelle.
        const string bases = "aeiouyAEIOUYnNcC";
        var table = mark switch
        {
            '\u0301' => "áéíóúýÁÉÍÓÚÝńŃćĆ", '\u0300' => "àèìòù\0ÀÈÌÒÙ\0ǹǸ\0\0", '\u0302' => "âêîôûŷÂÊÎÔÛŶ\0\0ĉĈ", '\u0308' => "äëïöüÿÄËÏÖÜŸ\0\0\0\0",
            '\u0303' => "ãẽĩõũỹÃẼĨÕŨỸñÑ\0\0", '\u030A' => "å\0\0\0ů\0Å\0\0\0Ů\0\0\0\0\0", _ => "\0ȩ\0\0\0\0\0Ȩ\0\0\0\0ņŅçÇ",
        };
        return text.Length == 1 && bases.IndexOf(text[0]) is >= 0 and var i && table[i] != '\0' ? table[i].ToString() : dead + text;
    }

    /// <summary>
    /// Strg und Umschalt fragt das Zielprogramm bei Windows ab (Strg+C, Umschalt+Pfeil). Solange eine davon gehalten wird, teilt sich dieser
    /// Thread die Eingaben mit dem Fenster und setzt dort den Zustand. Der Benutzer am Gerät hat seine eigene Tastatur, daran ändert das nichts.
    /// </summary>
    private void SyncModifiers()
    {
        var wanted = Control || Shift ? Focus() is var focus && focus != IntPtr.Zero ? Native.GetWindowThreadProcessId(focus, out _) : 0u : 0u;
        if (_attachedThread != wanted)
        {
            Detach();
            if (wanted != 0 && Responds(_active) && AttachThreadInput(GetCurrentThreadId(), wanted, true)) _attachedThread = wanted;
        }
        if (_attachedThread == 0) return;
        var state = new byte[256];
        if (Control) state[VK_CONTROL] = state[0xA2] = 0x80;
        if (Shift) state[VK_SHIFT] = state[0xA0] = 0x80;
        SetKeyboardState(state);
    }

    private void Detach()
    {
        if (_attachedThread == 0) return;
        Thread.Sleep(20); // das Programm soll die letzte Taste noch mit gedrücktem Strg lesen
        SetKeyboardState(new byte[256]);
        AttachThreadInput(GetCurrentThreadId(), _attachedThread, false);
        _attachedThread = 0;
    }

    private void ReleaseHeldKeys()
    {
        _held.Clear();
        Detach();
    }

    private void NextWindow()
    {
        var windows = Windows().Where(w => !w.Minimized).ToList();
        if (windows.Count > 1) Activate(windows[^1].Id);
    }

    public void TypeText(string text)
    {
        _input = Environment.TickCount64;
        var focus = Focus();
        if (focus == IntPtr.Zero) return;
        var sent = 0;
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                var (vk, scan) = c == '\n' ? (VK_RETURN, 0x1C) : (VK_TAB, 0x0F);
                PostMessage(focus, WM_KEYDOWN, vk, new IntPtr(1 | (scan << 16)));
                PostMessage(focus, WM_KEYUP, vk, unchecked((IntPtr)(1 | ((long)scan << 16) | 0xC0000000L)));
            }
            else PostMessage(focus, WM_CHAR, c, 1);
            // Eine Nachrichtenschlange fasst 10.000 Einträge: dem Programm Zeit zum Lesen lassen.
            if (++sent % 50 == 0) Thread.Sleep(5);
        }
    }
}
