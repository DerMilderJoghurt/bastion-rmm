using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Spielt Maus und Tastatur per SendInput ab. Koordinaten beziehen sich auf den virtuellen Bildschirm,
/// Tasten gehen als Scancodes raus, damit das Tastaturlayout des Geräts gilt.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsInputInjector : IInputInjector
{
    private static readonly int InputSize = Marshal.SizeOf<Native.INPUT>();

    private const int AccessDenied = 5;
    private bool _refused;

    public bool TakeRefused()
    {
        var refused = _refused;
        _refused = false;
        return refused;
    }

    public void MouseMove(int x, int y) => Mouse(x, y, 0, 0);

    public void MouseButton(int button, bool down, int x, int y)
    {
        var flag = (button, down) switch
        {
            (0, true) => Native.MOUSEEVENTF_LEFTDOWN,
            (0, false) => Native.MOUSEEVENTF_LEFTUP,
            (1, true) => Native.MOUSEEVENTF_MIDDLEDOWN,
            (1, false) => Native.MOUSEEVENTF_MIDDLEUP,
            (2, true) => Native.MOUSEEVENTF_RIGHTDOWN,
            (2, false) => Native.MOUSEEVENTF_RIGHTUP,
            _ => 0u,
        };
        if (flag != 0) Mouse(x, y, flag, 0);
    }

    public void MouseWheel(int vertical, int horizontal)
    {
        if (vertical != 0) Send(MouseInput(0, 0, Native.MOUSEEVENTF_WHEEL, unchecked((uint)vertical)));
        if (horizontal != 0) Send(MouseInput(0, 0, Native.MOUSEEVENTF_HWHEEL, unchecked((uint)horizontal)));
    }

    public void Key(string code, bool down)
    {
        if (!KeyCodes.TryGet(code, out var scan)) return;
        var flags = Native.KEYEVENTF_SCANCODE;
        if (scan.Extended) flags |= Native.KEYEVENTF_EXTENDEDKEY;
        if (!down) flags |= Native.KEYEVENTF_KEYUP;
        Send(new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            u = new Native.InputUnion { ki = new Native.KEYBDINPUT { wScan = scan.Code, dwFlags = flags } },
        });
    }

    public void TypeText(string text)
    {
        var inputs = new List<Native.INPUT>(text.Length * 2);
        foreach (var c in text)
        {
            if (c == '\r') continue;
            if (c is '\n' or '\t')
            {
                var vk = c == '\n' ? Native.VK_RETURN : Native.VK_TAB;
                inputs.Add(KeyInput(vk, 0, 0));
                inputs.Add(KeyInput(vk, 0, Native.KEYEVENTF_KEYUP));
                continue;
            }
            inputs.Add(KeyInput(0, c, Native.KEYEVENTF_UNICODE));
            inputs.Add(KeyInput(0, c, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
        }
        // In Portionen, damit Zielprogramme nicht überlaufen.
        foreach (var chunk in inputs.Chunk(200))
        {
            Native.SendInput((uint)chunk.Length, chunk, InputSize);
            Thread.Sleep(5);
        }
    }

    /// <summary>
    /// Tippt Text als Scancodes nach dem Layout des Vordergrundfensters, Umschalt/Strg/Alt (AltGr) werden mitgedrückt.
    /// Programme wie vmconnect leiten nur solche Tastenanschläge an die VM weiter, Unicode-Eingaben kommen dort nicht an.
    /// Zeichen, die das Layout nicht kennt, gehen als Unicode raus. Pausen zwischen den Zeichen, damit nichts verloren geht.
    /// </summary>
    public void TypeKeys(string text)
    {
        var thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var layout = Native.GetKeyboardLayout(thread);
        foreach (var c in text)
        {
            if (c == '\r') continue;
            var inputs = new List<Native.INPUT>(10);
            if (c is '\n' or '\t')
                Press(inputs, Native.MapVirtualKeyExW(c == '\n' ? Native.VK_RETURN : Native.VK_TAB, Native.MAPVK_VK_TO_VSC, layout), []);
            else
            {
                var r = Native.VkKeyScanExW(c, layout);
                var vk = (uint)(r & 0xFF);
                var scan = r == -1 ? 0 : Native.MapVirtualKeyExW(vk, Native.MAPVK_VK_TO_VSC, layout);
                if (scan == 0)
                {
                    inputs.Add(KeyInput(0, c, Native.KEYEVENTF_UNICODE));
                    inputs.Add(KeyInput(0, c, Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP));
                }
                else
                {
                    var shift = (r >> 8) & 0xFF;
                    var mods = new List<ushort>(3);
                    if ((shift & 2) != 0) mods.Add(0x1D); // Strg (bei AltGr zusammen mit Alt)
                    if ((shift & 4) != 0) mods.Add(0x38); // Alt
                    if ((shift & 1) != 0) mods.Add(0x2A); // Umschalt
                    Press(inputs, scan, mods);
                    // Tottasten (^, ´, `) brauchen ein Leerzeichen, damit das Zeichen selbst erscheint.
                    if ((Native.MapVirtualKeyExW(vk, Native.MAPVK_VK_TO_CHAR, layout) & 0x80000000) != 0)
                        Press(inputs, 0x39, []);
                }
            }
            Native.SendInput((uint)inputs.Count, inputs.ToArray(), InputSize);
            Thread.Sleep(8);
        }
    }

    private static void Press(List<Native.INPUT> inputs, uint scan, IReadOnlyList<ushort> mods)
    {
        foreach (var m in mods) inputs.Add(KeyInput(0, m, Native.KEYEVENTF_SCANCODE));
        inputs.Add(KeyInput(0, (ushort)scan, Native.KEYEVENTF_SCANCODE));
        inputs.Add(KeyInput(0, (ushort)scan, Native.KEYEVENTF_SCANCODE | Native.KEYEVENTF_KEYUP));
        for (var i = mods.Count - 1; i >= 0; i--) inputs.Add(KeyInput(0, mods[i], Native.KEYEVENTF_SCANCODE | Native.KEYEVENTF_KEYUP));
    }

    public bool LockScreen() => Native.LockWorkStation();

    private static Native.INPUT KeyInput(ushort vk, ushort scan, uint flags) => new()
    {
        type = Native.INPUT_KEYBOARD,
        u = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } },
    };

    private void Mouse(int x, int y, uint extraFlags, uint data)
    {
        var w = Math.Max(2, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
        var h = Math.Max(2, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        // Absolute Koordinaten sind auf 0..65535 über den ganzen virtuellen Bildschirm normiert.
        var nx = (int)Math.Round(Math.Clamp(x, 0, w - 1) * 65535.0 / (w - 1));
        var ny = (int)Math.Round(Math.Clamp(y, 0, h - 1) * 65535.0 / (h - 1));
        Send(MouseInput(nx, ny,
            Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK | extraFlags, data));
    }

    private static Native.INPUT MouseInput(int dx, int dy, uint flags, uint data) => new()
    {
        type = Native.INPUT_MOUSE,
        u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dx = dx, dy = dy, dwFlags = flags, mouseData = data } },
    };

    private void Send(Native.INPUT input)
    {
        if (Native.SendInput(1, [input], InputSize) == 0 && Marshal.GetLastWin32Error() == AccessDenied) _refused = true;
    }
}
