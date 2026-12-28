using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Startet den Sitzungs-Helfer als SYSTEM in der aktiven Konsolensitzung (Desktop winsta0\default).
/// Der Dienst selbst läuft in Sitzung 0 und sieht keinen Bildschirm.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSessionLauncher : IHelperLauncher
{
    public IHelperProcess Launch(string pipeName, uint? targetSession = null, bool background = false)
    {
        var sessionId = targetSession ?? Native.WTSGetActiveConsoleSessionId();
        if (sessionId == Native.NoConsoleSession)
            throw new InvalidOperationException("Keine aktive Konsolensitzung (kein Bildschirm angeschlossen?).");
        if (targetSession is not null && WindowsSessions.List().All(s => s.Id != sessionId))
            throw new InvalidOperationException($"Sitzung {sessionId} gibt es nicht (mehr).");

        var (file, prefix) = ChildProcessLauncher.SelfCommand();
        var args = prefix.Append(DesktopHelper.Command).Append("--pipe").Append(pipeName);
        if (background) args = args.Append(DesktopHelper.BackgroundArgument);
        var commandLine = string.Join(' ', new[] { file }.Concat(args).Select(Quote));

        var info = Start(file, commandLine, sessionId, @"winsta0\default", Native.CREATE_NO_WINDOW);
        Native.CloseHandle(info.hProcess);
        return new Helper(Process.GetProcessById(info.dwProcessId));
    }

    /// <summary>Startet diese Programmdatei unsichtbar als SYSTEM in der Sitzung und wartet auf ihr Ende.</summary>
    /// <returns>Ihr Rückgabewert, null = nicht rechtzeitig fertig und deshalb beendet.</returns>
    public static Task<int?> RunAsync(uint sessionId, string[] args, TimeSpan wait) => Task.Run(() =>
    {
        var (file, prefix) = ChildProcessLauncher.SelfCommand();
        var info = Start(file, string.Join(' ', new[] { file }.Concat(prefix).Concat(args).Select(Quote)), sessionId, @"winsta0\default", Native.CREATE_NO_WINDOW);
        try
        {
            if (Native.WaitForSingleObject(info.hProcess, (uint)wait.TotalMilliseconds) == 0 && Native.GetExitCodeProcess(info.hProcess, out var code)) return (int?)code;
            Native.TerminateProcess(info.hProcess, 11);
            return null;
        }
        finally { Native.CloseHandle(info.hProcess); }
    });

    /// <summary>Ein Programm sichtbar als SYSTEM in der aktiven Konsolensitzung starten (z. B. vmconnect für die VM-Konsole).</summary>
    /// <param name="session">Andere Sitzung als die am Bildschirm des Geräts.</param>
    public static void StartVisible(string file, string commandLine, uint? session = null, string desktop = @"winsta0\default")
    {
        var sessionId = session ?? Native.WTSGetActiveConsoleSessionId();
        if (sessionId == Native.NoConsoleSession)
            throw new InvalidOperationException("Keine aktive Konsolensitzung (kein Bildschirm angeschlossen?).");
        Native.CloseHandle(Start(file, commandLine, sessionId, desktop, 0).hProcess);
    }

    /// <summary>Gleiches SYSTEM-Konto wie der Dienst, aber in der Sitzung des Benutzers. hProcess schließt der Aufrufer.</summary>
    private static Native.PROCESS_INFORMATION Start(string file, string commandLine, uint sessionId, string desktop, uint flags)
    {
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(),
                Native.TOKEN_DUPLICATE | Native.TOKEN_QUERY | Native.TOKEN_ASSIGN_PRIMARY | Native.TOKEN_ADJUST_DEFAULT | Native.TOKEN_ADJUST_SESSIONID,
                out var token))
            throw new Win32Exception();
        try
        {
            if (!Native.DuplicateTokenEx(token, Native.MAXIMUM_ALLOWED, IntPtr.Zero, Native.SecurityImpersonation, Native.TokenPrimary, out var primary))
                throw new Win32Exception();
            try
            {
                if (!Native.SetTokenInformation(primary, Native.TokenSessionId, ref sessionId, sizeof(uint)))
                    throw new Win32Exception();
                var startup = new Native.STARTUPINFO { cb = Marshal.SizeOf<Native.STARTUPINFO>(), lpDesktop = desktop };
                if (!Native.CreateProcessAsUser(primary, file, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        flags, IntPtr.Zero, Path.GetDirectoryName(file), ref startup, out var info))
                    throw new Win32Exception();
                Native.CloseHandle(info.hThread);
                return info;
            }
            finally { Native.CloseHandle(primary); }
        }
        finally { Native.CloseHandle(token); }
    }

    /// <summary>Prozess-ID des Clients an der Pipe, für die Prüfung, dass wirklich unser Helfer verbunden ist.</summary>
    public static int ClientProcessId(NamedPipeServerStream pipe)
        => Native.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ? (int)pid : -1;

    /// <summary>
    /// Löst Strg+Alt+Entf aus. Windows erlaubt das Diensten nur, wenn die Richtlinie
    /// SoftwareSASGeneration es zulässt; fehlt sie, setzt der Agent sie auf "Dienste" (1).
    /// </summary>
    public static void SendSecureAttentionSequence()
    {
        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        using (var policies = Registry.LocalMachine.CreateSubKey(key, writable: true))
        {
            var current = policies.GetValue("SoftwareSASGeneration") as int? ?? 0;
            if (current is not (1 or 3))
                policies.SetValue("SoftwareSASGeneration", current == 2 ? 3 : 1, RegistryValueKind.DWord);
        }
        Native.SendSAS(false);
    }

    private static string Quote(string arg) => arg.Contains(' ') || arg.Contains('"') ? "\"" + arg.Replace("\"", "\\\"") + "\"" : arg;

    private sealed class Helper(Process process) : IHelperProcess
    {
        public int ProcessId => process.Id;
        public void Kill() { try { if (!process.HasExited) process.Kill(); } catch (Exception) { } }
        public async Task<bool> WaitForExitAsync(TimeSpan timeout)
        {
            try
            {
                using var cts = new CancellationTokenSource(timeout);
                await process.WaitForExitAsync(cts.Token);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (InvalidOperationException) { return true; }
        }
        public void Dispose() => process.Dispose();
    }
}
