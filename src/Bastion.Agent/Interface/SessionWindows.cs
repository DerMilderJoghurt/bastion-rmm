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
    internal readonly record struct Window(nint Handle, uint Process, bool Visible);

    /// <summary>Silent: keine Antwort in der Zeit, meist steht dann die Frage nach dem Speichern offen. Unreachable: Fenster schon weg oder für uns gesperrt.</summary>
    internal enum Reply { Yes, No, Silent, Unreachable }

    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(5), Hidden = TimeSpan.FromSeconds(2);

    /// <param name="resume">Es wird doch nicht abgemeldet, das Programm macht weiter.</param>
    internal static SignOut.Answer Poll(IReadOnlyList<Window> windows, Func<nint, TimeSpan, Reply> ask, Func<nint, string?> reason, Action<nint> resume, Func<uint, string> name)
    {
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
                return new($"„{who}“ {(reply is Reply.No ? "lehnt ab" : "antwortet nicht")}, {answered.Count} von {windows.Count} Fenstern haben geantwortet", who, why);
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
    public static SignOut.Answer Ask()
    {
        List<Window> windows = [];
        Dictionary<uint, bool> apps = [];
        if (!EnumWindows((handle, _) =>
            {
                if (Native.GetWindowThreadProcessId(handle, out var process) == 0 || process == Environment.ProcessId) return true;
                if (!apps.TryGetValue(process, out var app)) apps[process] = app = IsStoreApp(process);
                if (!app) windows.Add(new(handle, process, IsWindowVisible(handle)));
                return true;
            }, 0)) throw new Win32Exception();
        return Poll(windows, Send, Reason, handle => SendMessageTimeout(handle, EndSession, 0, LoggingOff, AbortIfHung, 1000, out _), NameOf);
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
    [DllImport("user32.dll", SetLastError = true)] private static extern bool IsImmersiveProcess(nint process);
    [DllImport("user32.dll", SetLastError = true, EntryPoint = "SendMessageTimeoutW")] private static extern nint SendMessageTimeout(nint handle, uint message, nint wParam, nint lParam, uint flags, uint milliseconds, out nint result);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ShutdownBlockReasonQuery(nint handle, [Out] char[] buffer, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint process);
}
