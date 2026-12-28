using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Agent.Updates;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Guard;

/// <summary>
/// Die Seite des Agents (ab 0.88.0): gibt Lebenszeichen, hält unter Windows den Dienst des Wächters aktuell und am Laufen und meldet dem Server
/// seine Eingriffe. Eine geplante Aufgabe startet den Wächter, falls auch er nicht läuft. Der Agent legt beides selbst an, so bekommen ihn auch Geräte, die nur ein Update erhalten.
/// </summary>
public sealed class GuardKeeper(IOptions<AgentOptions> options, IHostApplicationLifetime lifetime, ILogger<GuardKeeper> logger) : BackgroundService
{
    public const string ServiceName = "BastionAgentGuard", DisplayName = "Bastion Agent Wächter", Command = "guard", FileName = "bastion-guard.exe";
    private const string Description = "Startet den Bastion Agent neu, wenn er nicht läuft oder nicht mehr arbeitet.";

    private readonly GuardFiles _files = new(options.Value.DataDirectory);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private long _beat;
    private volatile Func<GuardReportDto, Task>? _report;
    private GuardStatusDto? _reported;
    private string? _problem, _taskProblem;
    private bool _checked;

    private static bool AsService => OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService()
        && string.Equals(Path.GetFileName(Environment.ProcessPath), "bastion-agent.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Der Agent oder ganz Windows endet gerade.</summary>
    private bool Ending => ShutdownWatcher.SystemIsShuttingDown || lifetime.ApplicationStopping.IsCancellationRequested;

    /// <summary>Die Verbindung zum Server kommt voran.</summary>
    public void Beat() => Interlocked.Increment(ref _beat);

    public void Connected(Func<GuardReportDto, Task> report)
    {
        (_reported, _report) = (null, report);
        Wake();
    }

    private void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    /// <summary>„minutes“ ist 0 zum Fortsetzen, leer heißt bis auf Weiteres. Gerechnet wird mit der Uhr des Geräts.</summary>
    public AgentActionResult Pause(AgentActionRequest request)
    {
        if (!AsService) return new(false, "Der Agent läuft hier nicht als Dienst und hat deshalb keinen Wächter.");
        var text = request.Args.GetValueOrDefault("minutes") ?? "";
        var minutes = 0;
        if (text.Length > 0 && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes > 366 * 24 * 60)) return new(false, "Die Dauer der Pause ist ungültig.");
        try
        {
            _files.SetPause(text == "0" ? null : new GuardPause(text.Length == 0 ? null : DateTimeOffset.UtcNow.AddMinutes(minutes), request.RequestedBy));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(false, $"Der Wächter ließ sich nicht umstellen: {ex.Message}"); }
        logger.LogInformation("Wächter {What} von {User}", text == "0" ? "fortgesetzt" : "pausiert", request.RequestedBy);
        Wake();
        return new(true, text == "0" ? "Der Wächter passt wieder auf." : "Der Wächter ist pausiert.");
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!AsService) return;
        await Task.Yield();
        Try(Begin);
        lifetime.ApplicationStopping.Register(() => Try(() => _files.SetEnd(ShutdownWatcher.SystemIsShuttingDown ? GuardEnd.Shutdown : ShutdownWatcher.StopRequested ? GuardEnd.Stop : GuardEnd.Restart)));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Try(() => _files.SetCrash($"{(e.ExceptionObject as Exception)?.GetType().Name}: {(e.ExceptionObject as Exception)?.Message}"));
        var ensure = DateTime.UtcNow.AddSeconds(20);
        while (!ct.IsCancellationRequested)
        {
            Try(() => _files.SetAlive(Interlocked.Read(ref _beat)));
            // Steht ein Update noch auf Probe, kommt vielleicht gleich die alte Version zurück.
            if (OperatingSystem.IsWindows() && DateTime.UtcNow >= ensure && !Ending && !_files.Uninstalling && !_files.Updating)
            {
                ensure = DateTime.UtcNow.AddMinutes(1);
                try { _problem = await EnsureAsync(ct); }
                // Fährt Windows herunter, antwortet die Dienststeuerung nicht mehr.
                catch (Exception ex) when (ex is not OperationCanceledException && (Ending || ShutdownWatcher.Announced is not null)) { logger.LogDebug("Wächter beim Herunterfahren nicht geprüft: {Message}", ex.Message); continue; }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (_problem != ex.Message) logger.LogWarning("Der Dienst des Wächters ließ sich nicht einrichten: {Message}", ex.Message);
                    _problem = ex.Message;
                }
                var task = await EnsureTaskAsync(ct);
                if (task is not null && task != _taskProblem) logger.LogWarning("{Message}", task);
                _taskProblem = task;
                _checked = true;
            }
            await ReportAsync();
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Wächter: {Message}", ex.Message); }
    }

    /// <summary>Hat der vorige Lauf kein Ende hinterlassen, ist er abgestürzt oder wurde hart beendet.</summary>
    private void Begin()
    {
        var crash = _files.TakeCrash();
        if (_files.End is null && _files.Alive is { } alive && alive.Pid != Environment.ProcessId && alive.Utc > PlatformInfoFactory.BootTime() && _files.Pause(DateTimeOffset.UtcNow) is null)
        {
            logger.LogWarning("Der vorige Lauf ist abgestürzt oder wurde hart beendet.{Reason}", crash is null ? "" : " " + crash);
            _files.Note(GuardReason.Crashed, alive.Utc, crash);
        }
        _files.SetEnd(null);
    }

    private async Task ReportAsync()
    {
        if (_report is not { } report || !_checked) return;
        var pause = _files.Pause(DateTimeOffset.UtcNow);
        var status = new GuardStatusDto(GuardKind.Service, _problem is null, _problem ?? _taskProblem, pause is not null, pause?.Until, pause?.By);
        var events = _files.Events();
        if (status == _reported && events.Count == 0) return;
        try
        {
            await report(new GuardReportDto(status, events)).WaitAsync(TimeSpan.FromMinutes(1));
            _files.Reported(events);
            _reported = status;
        }
        catch (HubException) { _report = null; } // ein Server vor 0.84.0. Die Eingriffe bleiben liegen.
        catch (Exception ex) { logger.LogDebug("Stand des Wächters nicht gemeldet: {Message}", ex.Message); }
    }

    /// <summary>Die Aufgabe startet nur den Wächter. Er kennt Pausen und Updates und startet dann den Agent. Dass er schon läuft, ist kein Fehler.</summary>
    internal const string TaskXml = $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>Bastion RMM</Author>
            <Description>Startet alle fünf Minuten den Dienst „{DisplayName}“, falls er nicht läuft.</Description>
          </RegistrationInfo>
          <Triggers>
            <BootTrigger><Enabled>true</Enabled></BootTrigger>
            <TimeTrigger>
              <Repetition><Interval>PT5M</Interval></Repetition>
              <StartBoundary>2026-01-01T00:00:00</StartBoundary>
              <Enabled>true</Enabled>
            </TimeTrigger>
          </Triggers>
          <Principals><Principal id="System"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
          </Settings>
          <Actions Context="System">
            <Exec><Command>%SystemRoot%\System32\cmd.exe</Command><Arguments>/d /c "sc.exe start {ServiceName} &gt;nul 2&gt;&amp;1 &amp; exit /b 0"</Arguments></Exec>
          </Actions>
        </Task>
        """;

    /// <summary>Hat jemand die Aufgabe abgeschaltet? Windows vermerkt das unter „Settings“, die Auslöser haben einen eigenen Schalter.</summary>
    internal static bool IsOff(string xml)
    {
        try
        {
            return System.Xml.Linq.XDocument.Parse(xml.TrimStart('\uFEFF', '\0')).Root is { } root
                && root.Elements().FirstOrDefault(e => e.Name.LocalName == "Settings")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Enabled")?.Value.Trim() is "false" or "0";
        }
        catch (System.Xml.XmlException) { return false; }
    }

    /// <summary>Die geplante Aufgabe. Eine deaktivierte schaltet der Agent wieder ein (ab 0.103.2), wie den angehaltenen Dienst auch. Wer den Wächter nicht will, hält ihn in Bastion an.</summary>
    /// <returns>Warum es sie nicht gibt, sonst null. Der Wächter passt trotzdem auf.</returns>
    [SupportedOSPlatform("windows")]
    private async Task<string?> EnsureTaskAsync(CancellationToken ct)
    {
        var known = Path.Combine(Environment.SystemDirectory, "Tasks", ServiceName);
        var off = false;
        try
        {
            if (File.Exists(known) && !(off = IsOff(await File.ReadAllTextAsync(known, ct)))) return null;
        }
        // Lesen darf sie sonst immer. Geht es gerade nicht, ist sie jedenfalls da.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogDebug("Geplante Aufgabe „{Name}“ nicht gelesen: {Message}", ServiceName, ex.Message); return null; }
        // Angehalten heißt angehalten, dann bleibt auch die Aufgabe, wie sie ist.
        if (off && _files.Pause(DateTimeOffset.UtcNow) is not null) return null;
        var file = Path.Combine(options.Value.DataDirectory, "guard", "task.xml");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, TaskXml, System.Text.Encoding.Unicode, ct);
            await RunAsync(ct, "schtasks.exe", "/create", "/tn", ServiceName, "/xml", file, "/f");
            if (off) logger.LogWarning("Geplante Aufgabe „{Name}“ war deaktiviert und ist wieder eingeschaltet", ServiceName);
            else logger.LogInformation("Geplante Aufgabe „{Name}“ eingerichtet", ServiceName);
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return $"Die geplante Aufgabe „{ServiceName}“ ließ sich nicht anlegen: {ex.Message}";
        }
        finally { Try(() => File.Delete(file)); }
    }

    /// <summary>Der Dienst muss da sein, laufen und dieselbe Version haben wie der Agent.</summary>
    /// <returns>Warum er nicht aufpasst, sonst null.</returns>
    [SupportedOSPlatform("windows")]
    private async Task<string?> EnsureAsync(CancellationToken ct)
    {
        var exe = Environment.ProcessPath!;
        var target = Path.Combine(Path.GetDirectoryName(exe)!, FileName);
        using var service = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase));
        if (service is { StartType: ServiceStartMode.Disabled }) return $"Der Dienst „{DisplayName}“ ist auf diesem Gerät deaktiviert.";

        var current = File.Exists(target) && FileVersionInfo.GetVersionInfo(target).ProductVersion == FileVersionInfo.GetVersionInfo(exe).ProductVersion && new FileInfo(target).Length == new FileInfo(exe).Length;
        if (!current)
        {
            if (service is { Status: not ServiceControllerStatus.Stopped })
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
            var fresh = target + ".new";
            File.Copy(exe, fresh, overwrite: true);
            // Ein beendeter Prozess gibt seine Datei erst nach einem Moment frei.
            for (var i = 0; ; i++)
            {
                try { File.Move(fresh, target, overwrite: true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 10) { await Task.Delay(1000, ct); }
            }
        }
        if (service is null)
        {
            await RunAsync(ct, "sc.exe", "create", ServiceName, "binPath=", $"\"{target}\" {Command}", "start=", "auto", "DisplayName=", DisplayName);
            await RunAsync(ct, "sc.exe", "description", ServiceName, Description);
            await RunAsync(ct, "sc.exe", "failure", ServiceName, "reset=", "86400", "actions=", "restart/10000/restart/10000/restart/60000");
            await RunAsync(ct, "sc.exe", "start", ServiceName);
            logger.LogInformation("Dienst „{Name}“ eingerichtet", DisplayName);
            return null;
        }
        service.Refresh();
        if (service.Status != ServiceControllerStatus.Stopped) return null;
        service.Start();
        if (current)
        {
            logger.LogWarning("Der Dienst „{Name}“ lief nicht und wurde gestartet", DisplayName);
            _files.Note(GuardReason.Guard);
        }
        else logger.LogInformation("Dienst „{Name}“ auf {Version} aktualisiert", DisplayName, InventoryCollector.AgentVersion);
        return null;
    }

    private static async Task RunAsync(CancellationToken ct, string program, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{program} startet nicht.");
        var texts = await Task.WhenAll(process.StandardOutput.ReadToEndAsync(ct), process.StandardError.ReadToEndAsync(ct)).WaitAsync(TimeSpan.FromSeconds(60), ct);
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException($"{program} {args[0]}: {string.Concat(texts).Replace("\0", "").Trim()}");
    }
}
