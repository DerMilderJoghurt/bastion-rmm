using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Eingabesperre über BlockInput. Windows lässt dann nur noch Eingaben des Threads durch, der gesperrt hat, und hebt die Sperre selbst auf, wenn
/// dieser Thread endet oder jemand am Gerät Strg+Alt+Entf drückt.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsInputBlocker : IInputBlocker
{
    public string? Block(bool renew)
    {
        if (!renew) ReleaseHeld();
        if (BlockInput(true) || renew) return null;
        return Marshal.GetLastWin32Error() == 5
            ? "Windows hat die Sperre abgelehnt. Vermutlich hat schon eine andere Fernwartung oder ein anderes Programm die Eingabe gesperrt."
            : "Windows hat die Sperre abgelehnt.";
    }

    public void Release() => BlockInput(false);

    public bool KeepsAfterSwitch(bool ownKeys)
    {
        var name = WindowsDesktop.NameOf(GetThreadDesktop(GetCurrentThreadId()));
        return string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase) || ownKeys || AsksForAdmin();
    }

    /// <summary>Die Rückfrage der Benutzerkontensteuerung läuft auf demselben Desktop wie der Sperrbildschirm.</summary>
    private static bool AsksForAdmin()
    {
        using var self = Process.GetCurrentProcess();
        var found = false;
        foreach (var process in Process.GetProcessesByName("consent"))
            using (process)
                try { found |= process.SessionId == self.SessionId; } catch (InvalidOperationException) { }
        return found;
    }

    /// <summary>Hält der Benutzer beim Sperren gerade eine Taste, käme ihr Loslassen nie an und sie bliebe für Windows gedrückt.</summary>
    private static void ReleaseHeld()
    {
        var inputs = new List<Native.INPUT>();
        foreach (var (key, flag) in new[] { (0x01, Native.MOUSEEVENTF_LEFTUP), (0x02, Native.MOUSEEVENTF_RIGHTUP), (0x04, Native.MOUSEEVENTF_MIDDLEUP) })
            if (Held(key)) inputs.Add(new() { type = Native.INPUT_MOUSE, u = new() { mi = new() { dwFlags = flag } } });
        for (var key = 0x08; key < 0xFF; key++)
            if (key is not (0x10 or 0x11 or 0x12) && Held(key)) // Umschalt, Strg und Alt kommen je Seite einzeln
                inputs.Add(new() { type = Native.INPUT_KEYBOARD, u = new() { ki = new() { wVk = (ushort)key, dwFlags = Native.KEYEVENTF_KEYUP } } });
        if (inputs.Count > 0) Native.SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<Native.INPUT>());
    }

    private static bool Held(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool BlockInput([MarshalAs(UnmanagedType.Bool)] bool block);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
