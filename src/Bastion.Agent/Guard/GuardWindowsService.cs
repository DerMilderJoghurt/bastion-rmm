using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Guard;

/// <summary>
/// Der zweite Dienst „Bastion Agent Wächter“ (ab 0.88.0). Er läuft aus einer eigenen Kopie der Programmdatei, damit ein Update des Agents seine
/// Datei tauschen kann, und kommt ohne Dienst-Host und Netzwerk aus.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class GuardWindowsService : ServiceBase
{
    private readonly GuardFiles _files;
    private readonly LogFile _log;
    private readonly GuardLogic _logic = new();
    private Timer? _timer;
    private int _busy;

    private GuardWindowsService(string dataDirectory)
    {
        ServiceName = GuardKeeper.ServiceName;
        CanShutdown = true;
        _files = new GuardFiles(dataDirectory);
        _log = new LogFile(Path.Combine(dataDirectory, "log"));
    }

    public static int Run(string dataDirectory)
    {
        using var service = new GuardWindowsService(dataDirectory);
        Run(service);
        return 0;
    }

    protected override void OnStart(string[] args) => _timer = new Timer(_ => Tick(), null, GuardLogic.Every, GuardLogic.Every);
    protected override void OnStop() => _timer?.Dispose();
    protected override void OnShutdown() => _timer?.Dispose();

    private void Write(string level, string text) => _log.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} Wächter: {text}");

    private void Tick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            var (state, disabled, pid) = Look();
            var now = DateTimeOffset.UtcNow;
            var step = _logic.Next(new(now, PlatformInfoFactory.BootTime(), state, disabled, _files.Pause(now) is not null || _files.Uninstalling || _files.Updating, pid, _files.End, _files.Alive, _files.Hangs(now).Count));
            if (step.Act == GuardAct.Kill) Kill(step, pid, now);
            else if (step.Act == GuardAct.Start) Start(step);
        }
        catch (Exception ex) { Write("WARN ", ex.Message); } // ein Wächter, der selbst abstürzt, hilft niemandem
        finally { Volatile.Write(ref _busy, 0); }
    }

    private static (GuardService State, bool Disabled, int Pid) Look()
    {
        using var service = new ServiceController(AgentUpdater.WindowsServiceName);
        try
        {
            var state = service.Status switch { ServiceControllerStatus.Running => GuardService.Running, ServiceControllerStatus.Stopped => GuardService.Stopped, _ => GuardService.Changing };
            return (state, service.StartType == ServiceStartMode.Disabled, PidOf(service));
        }
        catch (InvalidOperationException) { return (GuardService.Missing, false, 0); }
    }

    private void Kill(GuardStep step, int pid, DateTimeOffset now)
    {
        if (pid <= 0) return;
        if (step.Reason is { } reason)
        {
            Write("ERROR", $"Der Agent arbeitet seit {(now - step.Since!.Value).TotalMinutes:0} Minuten nicht mehr und wird neu gestartet");
            _files.AddHang(now);
            _files.Note(reason, step.Since);
            _files.SetEnd(GuardEnd.Guard);
        }
        else Write("WARN ", "Der Dienst des Agents hängt beim Starten oder Beenden, sein Prozess wird beendet");
        using (var process = Process.GetProcessById(pid)) process.Kill();
        if (step.Reason is null) return;
        using var service = new ServiceController(AgentUpdater.WindowsServiceName);
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        TryStart(service);
    }

    private void Start(GuardStep step)
    {
        using var service = new ServiceController(AgentUpdater.WindowsServiceName);
        Write("WARN ", "Der Agent läuft nicht, starte ihn");
        if (!TryStart(service)) return;
        if (step.Reason is { } reason) _files.Note(reason, step.Since, reason == GuardReason.Crashed ? _files.TakeCrash() : null);
        _files.SetEnd(GuardEnd.Guard); // sonst notiert der Agent den Absturz beim Start noch einmal
    }

    /// <summary>Windows startet einen abgestürzten Dienst auch selbst. Wer schneller ist, spielt keine Rolle.</summary>
    private bool TryStart(ServiceController service)
    {
        try
        {
            service.Refresh();
            if (service.Status == ServiceControllerStatus.Stopped) service.Start();
            return true;
        }
        catch (InvalidOperationException ex)
        {
            service.Refresh();
            if (service.Status != ServiceControllerStatus.Stopped) return true;
            Write("ERROR", $"Der Agent startet nicht: {ex.InnerException?.Message ?? ex.Message}");
            return false;
        }
    }

    private static int PidOf(ServiceController service)
    {
        using var handle = service.ServiceHandle;
        return QueryServiceStatusEx(handle, 0, out var status, Marshal.SizeOf<StatusProcess>(), out _) ? status.ProcessId : throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StatusProcess
    {
        public int ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(SafeHandle service, int infoLevel, out StatusProcess status, int size, out int needed);
}
