using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Interface;

/// <summary>
/// Fragt die Fenster der eigenen Sitzung, ob sie sich beenden lassen, so wie Windows es beim Abmelden tut (WM_QUERYENDSESSION). Es gelten dessen Regeln: Aufhalten darf ein Programm nur,
/// wenn es ein sichtbares Fenster hat oder Windows einen Grund nennt. Sonst hielte jeder hängende Hilfsprozess das Gerät für immer auf.
/// </summary>
internal static class SessionWindows
{
    /// <param name="Asking">Das Programm zeigt gerade ein Fenster, das auf eine Antwort wartet, etwa „Speichern?“.</param>
    internal readonly record struct Window(nint Handle, uint Process, bool Visible, bool Asking = false);

    /// <summary>Silent: keine Antwort in der Zeit, meist steht dann die Frage nach dem Speichern offen. Unreachable: Fenster schon weg oder für uns gesperrt.</summary>
    internal enum Reply { Yes, No, Silent, Unreachable }

    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(5), Hidden = TimeSpan.FromSeconds(2);

    /// <param name="resume">Es wird doch nicht abgemeldet, das Programm macht weiter.</param>
    /// <param name="spared">Diese Programme nicht noch einmal fragen, solange sie laufen. null = es ist die erste Frage. Bei jeder weiteren bleibt auch in Ruhe, wer schon auf eine Antwort wartet: Sonst öffnete er ein zweites Fenster.</param>
    internal static SignOut.Answer Poll(IReadOnlyList<Window> windows, Func<nint, TimeSpan, Reply> ask, Func<nint, string?> reason, Action<nint> resume, Func<uint, string> name, IReadOnlyCollection<uint>? spared = null)
    {
        if (spared is not null && windows.Where(w => w.Asking || spared.Contains(w.Process)).Select(w => (Window?)w).FirstOrDefault() is { } busy)
            return new($"„{name(busy.Process)}“ wartet noch auf eine Antwort, niemand gefragt", name(busy.Process), windows.Where(w => w.Process == busy.Process).Select(w => reason(w.Handle)).FirstOrDefault(r => r is not null));
        List<nint> answered = [];
        var (unreachable, ignored) = (0, 0);
        // Sichtbare zuerst: Lehnt eins ab, bleibt den anderen die Frage erspart.
        foreach (var program in windows.GroupBy(w => w.Process).OrderBy(g => g.Any(w => w.Visible) ? 0 : 1))
        {
            var visible = program.Any(w => w.Visible);
            foreach (var window in program)
            {
                var reply = ask(window.Handle, visible ? Shown : Hidden);
                if (reply is Reply.Unreachable) { unreachable++; continue; }
                if (reply is not Reply.Silent) answered.Add(window.Handle);
                if (reply is Reply.Yes) continue;
                var why = program.Select(w => reason(w.Handle)).FirstOrDefault(r => r is not null);
                if (!visible && why is null) { ignored++; break; }
                foreach (var handle in answered) resume(handle);
                var who = name(program.Key);
                return new($"„{who}“ {(reply is Reply.No ? "lehnt ab" : "antwortet nicht")}, {answered.Count} von {windows.Count} Fenstern haben geantwortet", who, why, reply is Reply.Silent ? program.Key : null);
            }
        }
        return new($"{answered.Count} von {windows.Count} Fenstern gefragt, keins lehnt ab{(unreachable > 0 ? $", {unreachable} nicht erreichbar" : "")}{(ignored > 0 ? $", {ignored} Hilfsprogramme ohne Fenster übergangen" : "")}");
    }

    /// <summary>Kommt aus fremden Programmen, deshalb eine Zeile, kurz und ohne Punkt am Ende.</summary>
    internal static string? Tidy(string? text)
        => string.Join(' ', (CleanText.Of(text) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', '…', ' ') is { Length: > 0 } line ? line.Length > 120 ? line[..120].TrimEnd() + "…" : line : null;

    // ---- Windows ----
    private const uint QueryEndSession = 0x0011, EndSession = 0x0016, AbortIfHung = 0x0002;
    /// <summary>ENDSESSION_LOGOFF: Der Benutzer wird abgemeldet, das Gerät fährt nicht herunter.</summary>
    private static readonly nint LoggingOff = unchecked((nint)0x80000000u);

    [SupportedOSPlatform("windows")]
    public static SignOut.Answer Ask(IReadOnlyCollection<uint>? spared)
    {
        List<Window> windows = [];
        Dictionary<uint, bool> apps = [];
        if (!EnumWindows((handle, _) =>
            {
                if (Native.GetWindowThreadProcessId(handle, out var process) == 0 || process == Environment.ProcessId) return true;
                if (!apps.TryGetValue(process, out var app)) apps[process] = app = IsStoreApp(process);
                // Hinter einer offenen Frage ist das Hauptfenster gesperrt, oder sie ist ein Dialog von Windows (Klasse #32770).
                var visible = IsWindowVisible(handle);
                if (!app) windows.Add(new(handle, process, visible, visible && (!IsWindowEnabled(handle) || ClassOf(handle) == "#32770")));
                return true;
            }, 0)) throw new Win32Exception();
        return Poll(windows, Send, Reason, handle => SendMessageTimeout(handle, EndSession, 0, LoggingOff, AbortIfHung, 1000, out _), NameOf, spared);
    }

    [SupportedOSPlatform("windows")]
    private static Reply Send(nint handle, TimeSpan wait)
    {
        if (SendMessageTimeout(handle, QueryEndSession, 0, LoggingOff, 0, (uint)wait.TotalMilliseconds, out var agrees) != 0) return agrees != 0 ? Reply.Yes : Reply.No;
        // 5 = Zugriff verweigert, 1400 = Fenster gibt es nicht mehr. Alles andere gilt im Zweifel als „nicht jetzt“.
        return Marshal.GetLastPInvokeError() is 5 or 1400 ? Reply.Unreachable : Reply.Silent;
    }

    /// <summary>Apps aus dem Store hält Windows hinter dem Sperrbildschirm an, sie können dann nicht antworten. Beim Abmelden fragt Windows sie auch selbst nicht, sie speichern von allein.</summary>
    [SupportedOSPlatform("windows")]
    private static bool IsStoreApp(uint process)
    {
        const uint queryLimited = 0x1000;
        var handle = OpenProcess(queryLimited, false, process);
        if (handle == 0) return false;
        try { return IsImmersiveProcess(handle); }
        finally { Native.CloseHandle(handle); }
    }

    [SupportedOSPlatform("windows")]
    private static string ClassOf(nint handle)
    {
        var buffer = new char[64];
        return new(buffer, 0, GetClassName(handle, buffer, buffer.Length));
    }

    [SupportedOSPlatform("windows")]
    private static string? Reason(nint handle)
    {
        var buffer = new char[512];
        var size = (uint)buffer.Length;
        return ShutdownBlockReasonQuery(handle, buffer, ref size) ? Tidy(new string(buffer).Split('\0')[0]) : null;
    }

    /// <summary>„Editor“, sonst der Name der Datei.</summary>
    [SupportedOSPlatform("windows")]
    private static string NameOf(uint id)
    {
        try
        {
            using var process = Process.GetProcessById((int)id);
            string? about = null;
            try { about = Tidy(process.MainModule?.FileVersionInfo.FileDescription); } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { }
            return about ?? process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return ""; }
    }

    private delegate bool WindowVisitor(nint handle, nint value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(WindowVisitor visitor, nint value);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] private static extern int GetClassName(nint handle, [Out] char[] buffer, int size);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool IsImmersiveProcess(nint process);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendMessageTimeoutW")] private static extern nint SendMessageTimeout(nint handle, uint message, nint wParam, nint lParam, uint flags, uint milliseconds, out nint result);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ShutdownBlockReasonQuery(nint handle, [Out] char[] buffer, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint process);
}
