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
                // Gleiches SYSTEM-Konto, aber in der Sitzung des Benutzers.
                if (!Native.SetTokenInformation(primary, Native.TokenSessionId, ref sessionId, sizeof(uint)))
                    throw new Win32Exception();

                var startup = new Native.STARTUPINFO
                {
                    cb = Marshal.SizeOf<Native.STARTUPINFO>(),
                    lpDesktop = @"winsta0\default",
                };
                if (!Native.CreateProcessAsUser(primary, file, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                        Native.CREATE_NO_WINDOW, IntPtr.Zero, Path.GetDirectoryName(file), ref startup, out var info))
                    throw new Win32Exception();
                Native.CloseHandle(info.hThread);
                Native.CloseHandle(info.hProcess);
                return new Helper(Process.GetProcessById(info.dwProcessId));
            }
            finally
            {
                Native.CloseHandle(primary);
            }
        }
        finally
        {
            Native.CloseHandle(token);
        }
    }

    /// <summary>Ein Programm sichtbar als SYSTEM in der aktiven Konsolensitzung starten (z. B. vmconnect für die VM-Konsole).</summary>
    /// <param name="session">Andere Sitzung als die am Bildschirm des Geräts.</param>
    public static void StartVisible(string file, string commandLine, uint? session = null, string desktop = @"winsta0\default")
    {
        var sessionId = session ?? Native.WTSGetActiveConsoleSessionId();
        if (sessionId == Native.NoConsoleSession)
            throw new InvalidOperationException("Keine aktive Konsolensitzung (kein Bildschirm angeschlossen?).");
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
                        0, IntPtr.Zero, Path.GetDirectoryName(file), ref startup, out var info))
                    throw new Win32Exception();
                Native.CloseHandle(info.hThread);
                Native.CloseHandle(info.hProcess);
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
