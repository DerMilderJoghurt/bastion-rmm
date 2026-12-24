using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Interface;

/// <summary>Wer am Gerät angemeldet ist, mit vollem Namen, und ob sein Bildschirm gesperrt ist (ab 0.70.0).</summary>
public static class SessionPeople
{
    private const int WtsSessionInfoEx = 25, Active = 0;

    public static IReadOnlyList<ChatPersonDto> List()
    {
        if (OperatingSystem.IsWindows())
            return WindowsSessions.List().Where(s => s.User.Length > 0).Select(s => new ChatPersonDto(s.User, NameOf(s.Id, s.User), s.State != "Aktiv" ? "disconnected" : IsLocked(s.Id) ? "locked" : "active"))
                .OrderBy(p => p.State == "active" ? 0 : p.State == "locked" ? 1 : 2).ToList();
        return ScreenUser.At() is { } who ? [new(who.Account, NameOf(who.Key, who.Account), "active")] : [];
    }

    /// <summary>Alle Sitzungen, in denen jemand angemeldet ist, auch getrennte.</summary>
    public static IReadOnlyList<NoticeScreen> Screens()
        => OperatingSystem.IsWindows()
            ? WindowsSessions.List().Where(s => s.User.Length > 0).Select(s => new NoticeScreen(s.Id, s.User, s.State != "Aktiv" ? "disconnected" : IsLocked(s.Id) ? "locked" : "active")).OrderBy(s => s.State == "active" ? 0 : 1).ToList()
            : ScreenUser.At() is { } who ? [new(who.Key, who.Account, "active")] : [];

    /// <summary>„Erika Beispiel“, leer, wenn das Konto keinen eigenen Namen hat.</summary>
    public static string NameOf(uint key, string account)
    {
        try
        {
            var name = (OperatingSystem.IsWindows() ? WindowsName(key, account) : OperatingSystem.IsMacOS() ? Run("/usr/bin/id", "-F", account) : Gecos(Run("getent", "passwd", account))).Trim();
            return string.Equals(name, account.Split('\\')[^1], StringComparison.OrdinalIgnoreCase) ? "" : name.Length > ChatLimits.Name ? name[..ChatLimits.Name] : name;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ""; }
    }

    /// <summary>„erika:x:1000:1000:Erika Beispiel,,,:/home/erika:/bin/bash“ → „Erika Beispiel“.</summary>
    internal static string Gecos(string line) => line.Split(':') is { Length: >= 7 } parts ? parts[4].Split(',')[0] : "";

    /// <summary>Den Namen aus der Anmeldung kennt Windows auch bei Konten einer Domäne, ohne sie zu fragen.</summary>
    [SupportedOSPlatform("windows")]
    private static string WindowsName(uint session, string account)
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\SessionData");
        foreach (var name in all?.GetSubKeyNames() ?? [])
        {
            using var key = all!.OpenSubKey(name);
            if ((key?.GetValue("SessionID") as int? ?? (int.TryParse(name, out var n) ? n : -1)) == (int)session && key?.Text("LoggedOnDisplayName") is string { Length: > 0 } display
                && string.Equals(key.Text("LoggedOnSAMUser")?.Split('\\')[^1], account.Split('\\')[^1], StringComparison.OrdinalIgnoreCase)) return display;
        }
        if (account.Split('\\') is not [var domain, var user] || !string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase) || NetUserGetInfo(null, user, 10, out var buffer) != 0) return "";
        // USER_INFO_10: Name, Kommentar, Kommentar des Benutzers, voller Name.
        try { return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 3 * IntPtr.Size)) ?? ""; }
        finally { _ = NetApiBufferFree(buffer); }
    }

    /// <summary>Nur unter Windows bekannt, sonst immer false.</summary>
    public static bool IsLocked(uint session)
    {
        if (!OperatingSystem.IsWindows() || !Native.WTSQuerySessionInformation(IntPtr.Zero, session, WtsSessionInfoEx, out var buffer, out var bytes)) return false;
        // WTSINFOEX: Stufe, dann ab 8 Sitzung, Zustand und Merkmale. Merkmal 0 heißt gesperrt.
        try { return bytes >= 20 && Marshal.ReadInt32(buffer) == 1 && Marshal.ReadInt32(buffer, 12) == Active && Marshal.ReadInt32(buffer, 16) == 0; }
        finally { Native.WTSFreeMemory(buffer); }
    }

    private static string Run(string file, params string[] args)
    {
        using var p = VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = p.StandardOutput.ReadToEndAsync();
        if (p.WaitForExit(5000)) return p.ExitCode == 0 ? output.Result : "";
        p.Kill();
        return "";
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buffer);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
}
