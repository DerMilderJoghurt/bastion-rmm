using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Updates;

/// <summary>Eine getauschte, aber noch nicht bestätigte Version.</summary>
/// <param name="Installed">Pfad der Programmdatei, die der Dienst startet.</param>
public sealed record UpdateProbation(string From, string To, string Installed, DateTimeOffset Utc);

/// <summary>
/// Wächter nach einem Update (ab 0.57.0): Eine Kopie der alten Programmdatei bleibt als „previous“ liegen und läuft neben dem Dienst weiter, bis die neue
/// Version ihr erstes Inventar beim Server abgeliefert hat. Schafft sie das nicht, obwohl der Server erreichbar ist, tauscht der Wächter zurück.
/// </summary>
public sealed class UpdateGuard(IOptions<AgentOptions> options, AgentTrial trial, ILogger<UpdateGuard> logger)
{
    public const string Command = "guard-update";
    /// <summary>So lange hat die neue Version Zeit. Das erste Inventar dauert auf langsamen Geräten einige Minuten.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);
    /// <summary>Danach gibt der Wächter auf, wenn der Server die ganze Zeit nicht erreichbar war. Der nächste Start des Agents startet ihn neu.</summary>
    private static readonly TimeSpan GiveUp = TimeSpan.FromHours(24);

    private string DirectoryPath => Path.Combine(options.Value.DataDirectory, "update");
    private string ProbationFile => Path.Combine(DirectoryPath, "probation.json");
    private string PidFile => Path.Combine(DirectoryPath, "guard.pid");
    private string ResultFile => Path.Combine(DirectoryPath, "result.json");

    public static string PreviousOf(string installed)
        => Path.Combine(Path.GetDirectoryName(installed)!, Path.GetFileNameWithoutExtension(installed) + "-previous" + Path.GetExtension(installed));

    public UpdateProbation? Probation => Read<UpdateProbation>(ProbationFile);
    public void Begin(UpdateProbation probation) => Write(ProbationFile, probation);
    public void Confirm() { if (File.Exists(ProbationFile)) File.Delete(ProbationFile); } // der Ordner fehlt vor dem ersten Update

    /// <summary>Ergebnis, das der wieder laufende alte Agent dem Server noch melden muss.</summary>
    public AgentUpdateReportDto? Result => Read<AgentUpdateReportDto>(ResultFile);
    public void ResultReported() => File.Delete(ResultFile);

    public bool IsRunning
    {
        get
        {
            try
            {
                if (!File.Exists(PidFile) || !int.TryParse(File.ReadAllText(PidFile), out var pid)) return false;
                using var process = Process.GetProcessById(pid);
                return !process.HasExited && process.ProcessName.StartsWith("bastion-agent-p", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { return false; }
        }
    }

    /// <summary>Startet den Wächter aus der alten Programmdatei und wartet, bis er sich vom Dienst gelöst hat.</summary>
    public async Task StartAsync(string previous, CancellationToken ct)
    {
        File.Delete(PidFile);
        string[] args = [Command, .. Environment.GetCommandLineArgs().Skip(1)];
        // systemd beendet mit dem Dienst alle seine Prozesse. Der Wächter braucht deshalb eine eigene Einheit.
        var ownUnit = OperatingSystem.IsLinux() && Microsoft.Extensions.Hosting.Systemd.SystemdHelpers.IsSystemdService();
        var info = ownUnit
            ? new ProcessStartInfo("systemd-run", ["--quiet", "--collect", $"--unit=bastion-agent-update-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", .. DataDirectoryForUnit(), previous, .. args])
            : new ProcessStartInfo(previous, args);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.WorkingDirectory = Path.GetDirectoryName(previous);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Der Wächter startet nicht.");
        for (var i = 0; i < 60 && !IsRunning; i++)
        {
            if (process.HasExited && process.ExitCode != 0) break;
            await Task.Delay(500, ct);
        }
        if (!IsRunning) throw new InvalidOperationException("Der Wächter für das Update startet nicht.");
    }

    private static string[] DataDirectoryForUnit()
        => Environment.GetEnvironmentVariable("BASTION_DATA_DIR") is { Length: > 0 } dir ? [$"--setenv=BASTION_DATA_DIR={dir}"] : [];

    /// <summary>Sondermodus der alten Programmdatei.</summary>
    public async Task<int> RunAsync()
    {
        if (Probation is not { } probation) return 0;
        // launchd beendet mit dem Dienst dessen Prozessgruppe, eine eigene Sitzung gehört nicht dazu.
        if (OperatingSystem.IsMacOS()) SetSid();
        File.WriteAllText(PidFile, Environment.ProcessId.ToString());
        if (OperatingSystem.IsWindows()) StartWindowsService();

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < GiveUp)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (Probation is not { } current || current.To != probation.To) return 0; // bestätigt
            if (watch.Elapsed < Patience) continue;
            if (await trial.ConnectAsync() is { } unreachable)
            {
                // Auch die alte Version kommt nicht durch: Dann liegt es nicht am Update.
                logger.LogInformation("Server nicht erreichbar, warte weiter: {Message}", unreachable);
                await Task.Delay(TimeSpan.FromMinutes(1));
                continue;
            }
            if (Probation is null) return 0;
            RollBack(probation);
            return 0;
        }
        return 1;
    }

    /// <summary>Alte Programmdatei wieder an ihren Platz, Ergebnis für den Server ablegen, Dienst neu starten.</summary>
    private void RollBack(UpdateProbation probation)
    {
        logger.LogWarning("Agent {To} meldet sich nicht beim Server, zurück auf {From}", probation.To, probation.From);
        if (OperatingSystem.IsWindows())
        {
            StopWindowsService();
            new Guard.GuardFiles(options.Value.DataDirectory).SetEnd(Guard.GuardEnd.Restart); // nicht gewollt beendet
        }
        KillRemaining(probation.Installed);
        SwapBack(probation.Installed);
        Write(ResultFile, new AgentUpdateReportDto(probation.To, AgentUpdateStage.RolledBack,
            $"Version {probation.To} hat sich nach dem Wechsel {Patience.TotalMinutes:0} Minuten lang nicht beim Server gemeldet. {probation.From} läuft wieder."));
        Confirm();
        if (OperatingSystem.IsWindows()) StartWindowsService();
        else if (OperatingSystem.IsMacOS()) Run("launchctl", "kickstart", "-k", "system/de.bastion-rmm.agent");
        else Run("systemctl", "restart", "bastion-agent");
    }

    /// <summary>Hängt die neue Version beim Beenden, darf sie nicht neben der alten weiterlaufen.</summary>
    private static void KillRemaining(string installed)
    {
        if (!OperatingSystem.IsWindows()) return; // systemd und launchd erledigen das beim Neustart des Dienstes
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installed)))
            using (process)
            {
                try { if (string.Equals(process.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase)) process.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
    }

    /// <summary>
    /// Kopiert die vorherige Version zurück. Verschieben geht nicht: Der Wächter läuft selbst daraus, und .NET lädt Teile davon erst bei Bedarf nach.
    /// </summary>
    internal static void SwapBack(string installed)
    {
        var previous = PreviousOf(installed);
        if (!File.Exists(previous)) throw new FileNotFoundException("Die vorherige Version fehlt.", previous);
        string failed = installed + ".failed", copy = installed + ".new";
        File.Copy(previous, copy, overwrite: true);
        File.Delete(failed);
        if (File.Exists(installed)) File.Move(installed, failed);
        File.Move(copy, installed);
    }

    private static void Run(string program, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false });
        process?.WaitForExit(TimeSpan.FromSeconds(60));
    }

    private void StartWindowsService()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var service = new System.ServiceProcess.ServiceController(AgentUpdater.WindowsServiceName);
        try
        {
            // Direkt nach dem Tausch beendet sich der alte Dienst erst noch. Läuft er beim Neustart des Wächters schon, ist nichts zu tun.
            if (service.Status != System.ServiceProcess.ServiceControllerStatus.Running || Probation is { } p && DateTimeOffset.UtcNow - p.Utc < TimeSpan.FromMinutes(1))
                service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(90));
            else return;
            service.Start();
        }
        // Die Dienstverwaltung startet ihn dann über die Wiederherstellungsoptionen.
        catch (Exception ex) when (ex is System.ServiceProcess.TimeoutException or InvalidOperationException) { logger.LogWarning("Dienst nicht gestartet: {Message}", ex.Message); }
    }

    private void StopWindowsService()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var service = new System.ServiceProcess.ServiceController(AgentUpdater.WindowsServiceName);
        try
        {
            if (service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) return;
            service.Stop();
            service.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
        }
        catch (Exception ex) when (ex is System.ServiceProcess.TimeoutException or InvalidOperationException) { logger.LogWarning("Dienst nicht sauber beendet: {Message}", ex.Message); }
    }

    private T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    private void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    [DllImport("libc", EntryPoint = "setsid")]
    private static extern int SetSid();
}
