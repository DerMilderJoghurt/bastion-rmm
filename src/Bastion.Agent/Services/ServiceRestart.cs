using System.Diagnostics;
using Bastion.Agent.Updates;

namespace Bastion.Agent.Services;

/// <summary>„Agent neu starten“ (ab 0.72.0): Der Agent beendet sich, das Betriebssystem startet ihn wieder.</summary>
public static class ServiceRestart
{
    /// <summary>null, wenn der Neustart vorbereitet ist und der Agent sich beenden kann, sonst der Grund dagegen.</summary>
    public static string? Prepare()
    {
        const string NoService = "Der Agent läuft hier nicht als Dienst und käme nach dem Beenden nicht wieder.";
        if (OperatingSystem.IsWindows())
        {
            if (!Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService() || Environment.ProcessPath is not { } exe) return NoService;
            // Nach einem ordentlichen Ende startet Windows den Dienst nicht von selbst. Dieser Helfer wartet darauf und tut es.
            using var helper = Process.Start(new ProcessStartInfo(exe, [AgentUpdater.RestartServiceCommand, AgentUpdater.WindowsServiceName]) { UseShellExecute = false, CreateNoWindow = true });
            return helper is null ? "Der Helfer für den Neustart startet nicht." : null;
        }
        // systemd (Restart=always) und launchd (KeepAlive) starten ihn selbst.
        if (OperatingSystem.IsLinux()) return Microsoft.Extensions.Hosting.Systemd.SystemdHelpers.IsSystemdService() ? null : NoService;
        return ParentId() == 1 ? null : NoService;
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "getppid")]
    private static extern int ParentId();
}
