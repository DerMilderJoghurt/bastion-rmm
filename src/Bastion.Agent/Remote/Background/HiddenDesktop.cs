using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using static Bastion.Agent.Remote.Background.HiddenNative;

namespace Bastion.Agent.Remote.Background;

/// <summary>
/// Eigene Arbeitsfläche in der Fensterstation der Konsolensitzung. Windows zeigt immer nur eine davon an, diese hier nie: Der Benutzer
/// arbeitet auf seiner weiter. Alle Aufrufe kommen vom selben Thread, der beim ersten Mal auf die verborgene Arbeitsfläche wechselt.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class HiddenDesktop : IBackgroundDesktop
{
    private readonly string _name = "BastionBackground-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6));
    private readonly IntPtr _desktop;
    private readonly IntPtr _job;
    private readonly Dictionary<uint, string> _programs = [];
    private bool _joined;

    public HiddenDesktop()
    {
        // Ohne eigene Rechteliste gilt die des Prozesses: Nur SYSTEM und Administratoren kommen heran, nicht der angemeldete Benutzer.
        _desktop = CreateDesktop(_name, IntPtr.Zero, IntPtr.Zero, 0, Native.DESKTOP_GENERIC_ALL, IntPtr.Zero);
        if (_desktop == IntPtr.Zero) throw Error("Die Arbeitsfläche konnte nicht angelegt werden");
        // Endet der Helfer, aus welchem Grund auch immer, beendet Windows alle hier gestarteten Programme mit.
        _job = CreateJobObject(IntPtr.Zero, null);
        var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE };
        if (_job == IntPtr.Zero || !SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
            throw Error("Die Programme ließen sich nicht an den Hintergrundmodus binden");
    }

    private static InvalidOperationException Error(string what)
    {
        var error = new Win32Exception();
        return new InvalidOperationException($"{what}: {error.Message.TrimEnd('.')} (Fehler {error.NativeErrorCode})");
    }

    public bool SyncDesktop()
    {
        if (_joined) return false;
        if (!Native.SetThreadDesktop(_desktop)) throw Error("Der Wechsel auf die Arbeitsfläche ging nicht");
        return _joined = true;
    }

    public void Start(BackgroundStart start)
    {
        var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = @"winsta0\" + _name };
        var folder = start.Folder is { Length: > 0 } f && Directory.Exists(f) ? f : Environment.SystemDirectory;
        if (!CreateProcess(null, (start.CommandLine + "\0").ToCharArray(), IntPtr.Zero, IntPtr.Zero, false, CREATE_SUSPENDED | CREATE_NEW_CONSOLE, IntPtr.Zero, folder, ref startup, out var info))
        {
            var code = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException(code switch
            {
                2 or 3 => "Das Programm gibt es auf dem Gerät nicht.",
                193 or 216 => "Die Datei ist kein Programm für dieses Windows.",
                1260 or 4551 => "Eine Richtlinie auf dem Gerät verbietet dieses Programm.",
                225 or 226 => "Der Virenschutz des Geräts hat das Programm gesperrt.",
                _ => $"{new Win32Exception(code).Message.TrimEnd('.')} (Fehler {code}).",
            });
        }
        try
        {
            if (!AssignProcessToJobObject(_job, info.hProcess))
            {
                var error = Error("Das Programm ließ sich nicht an den Hintergrundmodus binden");
                TerminateProcess(info.hProcess, 1);
                throw error;
            }
            ResumeThread(info.hThread);
            if (start.DeleteAfter is { } file) DeleteWhenDone(info.dwProcessId, file);
        }
        finally
        {
            Native.CloseHandle(info.hThread);
            Native.CloseHandle(info.hProcess);
        }
    }

    private static void DeleteWhenDone(int processId, string file)
    {
        Process process;
        try { process = Process.GetProcessById(processId); }
        catch (ArgumentException) { TemporaryFiles.Delete(file); return; }
        _ = process.WaitForExitAsync().ContinueWith(async _ =>
        {
            process.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(2)); // manche Setups starten sich aus derselben Datei noch einmal
            TemporaryFiles.Delete(file);
        }, TaskScheduler.Default);
    }

    // ---- Fenster ----
    /// <summary>Alle Fenster der obersten Ebene, das vorderste zuerst.</summary>
    private static List<IntPtr> TopLevel()
    {
        var list = new List<IntPtr>();
        // Die Reihenfolge kann sich beim Durchgehen ändern, deshalb eine Grenze.
        for (var hwnd = GetTopWindow(IntPtr.Zero); hwnd != IntPtr.Zero && list.Count < 1000; hwnd = GetWindow(hwnd, GW_HWNDNEXT)) list.Add(hwnd);
        return list;
    }

    private static bool Shown(IntPtr hwnd)
        => IsWindowVisible(hwnd) && !(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);

    public IReadOnlyList<BackgroundWindow> Windows()
    {
        var list = new List<BackgroundWindow>();
        var active = IntPtr.Zero;
        foreach (var hwnd in TopLevel())
        {
            if (!Shown(hwnd)) continue;
            var extended = (uint)GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((extended & WS_EX_TOOLWINDOW) != 0 && (extended & WS_EX_APPWINDOW) == 0) continue;
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero && (extended & WS_EX_APPWINDOW) == 0) continue;
            var title = Title(hwnd);
            if (title.Length == 0) continue;
            var minimized = IsIconic(hwnd);
            if (active == IntPtr.Zero && !minimized) active = hwnd;
            list.Add(new BackgroundWindow((ulong)hwnd.ToInt64(), title, ProgramOf(hwnd), hwnd == active, minimized,
                !minimized && _painters.TryGetValue(hwnd, out var painter) && painter.Blank));
        }
        return list;
    }

    private static string Title(IntPtr hwnd)
    {
        var buffer = new char[260];
        return new string(buffer, 0, Math.Max(0, InternalGetWindowText(hwnd, buffer, buffer.Length)));
    }

    private static string ClassOf(IntPtr hwnd)
    {
        var buffer = new char[128];
        return new string(buffer, 0, Math.Max(0, GetClassName(hwnd, buffer, buffer.Length)));
    }

    private string ProgramOf(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out var id);
        if (_programs.TryGetValue(id, out var known)) return known;
        if (_programs.Count > 200) _programs.Clear();
        try { using var process = Process.GetProcessById((int)id); return _programs[id] = process.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return ""; }
    }

    public void Activate(ulong id)
    {
        var hwnd = new IntPtr((long)id);
        if (!IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_RESTORE);
        ToFront(hwnd);
    }

    public void Close(ulong id)
    {
        var hwnd = new IntPtr((long)id);
        if (!IsWindow(hwnd)) return;
        // Eine offene Rückfrage sperrt das Fenster dahinter, dann muss sie zuerst nach vorn.
        if (!IsWindowEnabled(hwnd)) ToFront(hwnd);
        else PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private void ToFront(IntPtr hwnd)
    {
        if (!IsWindowEnabled(hwnd) && GetLastActivePopup(hwnd) is var popup && popup != IntPtr.Zero && popup != hwnd)
        {
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            hwnd = popup;
        }
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_ASYNCWINDOWPOS);
        if (_active == hwnd) return;
        _active = hwnd;
        // Aktivieren darf nur der Thread des Fensters oder einer, der seine Eingaben teilt.
        WithThreadOf(hwnd, () => SetActiveWindow(hwnd));
    }

    /// <summary>Hängt ein Programm, bliebe auch dieser Thread stehen. Deshalb vorher fragen, ob es antwortet.</summary>
    internal static bool Responds(IntPtr hwnd, uint milliseconds = 60)
        => !IsHungAppWindow(hwnd) && SendMessageTimeout(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, milliseconds, out _) != IntPtr.Zero;

    private static void WithThreadOf(IntPtr hwnd, Action action)
    {
        var thread = Native.GetWindowThreadProcessId(hwnd, out _);
        if (thread == 0 || !Responds(hwnd) || !AttachThreadInput(GetCurrentThreadId(), thread, true)) return;
        try { action(); }
        finally { AttachThreadInput(GetCurrentThreadId(), thread, false); }
    }

    public void Dispose()
    {
        ReleaseHeldKeys();
        ReleasePainters();
        if (_job != IntPtr.Zero) Native.CloseHandle(_job); // beendet alle Programme darauf
        Native.CloseDesktop(_desktop);
    }
}
