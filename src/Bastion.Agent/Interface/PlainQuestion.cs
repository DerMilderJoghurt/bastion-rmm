using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Agent.Remote.Linux;
using Bastion.Agent.Remote.Windows;

namespace Bastion.Agent.Interface;

/// <summary>Frage mit Bordmitteln des Betriebssystems, solange „Bastion Connect“ auf dem Gerät fehlt.</summary>
internal static class PlainQuestion
{
    private const string Title = "Fernwartung erlauben?";

    public static async Task<bool?> AskAsync(ScreenUser who, string user, TimeSpan time, CancellationToken ct)
    {
        var text = $"{user} möchte sich mit diesem Computer verbinden. Nach dem Annehmen kann {user} Ihren Bildschirm sehen und Maus und Tastatur bedienen.";
        try
        {
            if (OperatingSystem.IsWindows()) return await Task.Run(() => OperatingSystem.IsWindows() ? Windows(who.Key, text, time) : null, ct);
            var seconds = ((int)time.TotalSeconds).ToString();
            if (OperatingSystem.IsMacOS())
                return await RunAsync("/bin/launchctl", ["asuser", who.Key.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{who.Key}", "/usr/bin/osascript", "-e", MacScript, Title, text, seconds], ct) is { } answer
                    ? answer.Output.Trim() switch { "Annehmen" => true, "Ablehnen" => false, _ => null } : null;
            if (OperatingSystem.IsLinux() && UserPrograms.In(who) is { } session)
            {
                if (File.Exists("/usr/bin/zenity"))
                    return Code(await RunAsync(session.File, [.. session.Args, "/usr/bin/zenity", "--question", "--title", Title, "--text", text, "--no-markup", "--ok-label", "Annehmen", "--cancel-label", "Ablehnen", "--timeout", seconds], ct));
                if (File.Exists("/usr/bin/kdialog"))
                    return Code(await RunAsync(session.File, [.. session.Args, "/usr/bin/kdialog", "--title", Title, "--yesno", text, "--yes-label", "Annehmen", "--no-label", "Ablehnen"], ct));
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
        return null;
    }

    private static bool? Code((int Code, string Output)? r) => r?.Code switch { 0 => true, 1 => false, _ => null };

    private const string MacScript = "on run argv\nset answer to display alert (item 1 of argv) message (item 2 of argv) buttons {\"Ablehnen\", \"Annehmen\"} default button 1 giving up after ((item 3 of argv) as integer)\nif gave up of answer then return \"\"\nreturn button returned of answer\nend run";

    [SupportedOSPlatform("windows")]
    private static bool? Windows(uint session, string text, TimeSpan time) => Windows(session, Title, text, time);

    /// <summary>Ja oder Nein in einer Sitzung, vorausgewählt ist Nein. null = keine Antwort.</summary>
    [SupportedOSPlatform("windows")]
    internal static bool? Windows(uint session, string title, string text, TimeSpan time)
    {
        const int yesNo = 0x4, question = 0x20, defaultNo = 0x100, yes = 6, no = 7;
        return Native.WTSSendMessage(IntPtr.Zero, session, title, title.Length * 2, text, text.Length * 2,
            yesNo | question | defaultNo | Native.MB_SETFOREGROUND | Native.MB_TOPMOST, (int)time.TotalSeconds, out var answer, true) ? answer switch { yes => true, no => false, _ => null } : null;
    }

    private static async Task<(int Code, string Output)?> RunAsync(string file, string[] args, CancellationToken ct)
    {
        using var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            var output = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, output);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (Exception) { }
            return null;
        }
    }
}

/// <summary>Programme in der Sitzung eines Linux-Benutzers starten: mit seinen Rechten und an seinem Bildschirm.</summary>
[SupportedOSPlatform("linux")]
internal static class UserPrograms
{
    private static readonly string[] Wanted = ["DISPLAY", "XAUTHORITY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "DBUS_SESSION_BUS_ADDRESS", "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE", "LANG", "LANGUAGE", "LC_ALL", "LC_MESSAGES", "GDK_SCALE",
        "XDG_DATA_DIRS", "XDG_CONFIG_DIRS", "XDG_CONFIG_HOME", "XDG_SESSION_ID", "XDG_SESSION_DESKTOP", "DESKTOP_SESSION", "KDE_FULL_SESSION", "KDE_SESSION_VERSION", "QT_QPA_PLATFORMTHEME"];

    /// <summary>Aufruf, an den nur noch das Programm und seine Angaben kommen; null, wenn der Benutzer keinen Bildschirm hat.</summary>
    public static (string File, string[] Args)? In(ScreenUser who)
    {
        Dictionary<string, string>? best = null;
        foreach (var pid in LinuxDesktop.Processes())
        {
            if (LinuxDesktop.Owner(pid) != who.Key || LinuxDesktop.Environment(pid) is not { } env || env.GetValueOrDefault("DISPLAY") is not { Length: > 0 }) continue;
            // Programme der Sitzung kennen auch den Bus, eine Anmeldung per SSH mit weitergeleitetem Bildschirm nicht.
            if (env.ContainsKey("SSH_CONNECTION")) continue;
            if (best is null || Wanted.Count(env.ContainsKey) > Wanted.Count(best.ContainsKey)) best = env;
        }
        if (best is null) return null;
        var home = best.GetValueOrDefault("HOME") is { Length: > 0 } h ? h : $"/home/{who.Account}";
        return ("runuser", ["-u", who.Account, "--", "env", "-i", $"HOME={home}", $"USER={who.Account}", $"LOGNAME={who.Account}", "PATH=/usr/local/bin:/usr/bin:/bin",
            .. Wanted.Where(best.ContainsKey).Select(k => $"{k}={best[k]}")]);
    }
}
