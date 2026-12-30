using System.Diagnostics;
using System.Text;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Uninstall;

/// <summary>
/// Deinstalliert den Agent, nachdem das Gerät im RMM entfernt wurde. Das Skript aus packaging/ läuft dazu im Temp-Ordner
/// weiter, stoppt den Dienst und löscht alles, was der Agent angelegt hat.
/// </summary>
public sealed class AgentUninstaller(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    IHostApplicationLifetime lifetime,
    Updates.UpdateGuard guard,
    RustDesk.RustDeskManager rustDesk,
    Updates.PackageSetup packages,
    Actions.AdminAccountKeeper adminAccount,
    ILogger<AgentUninstaller> logger)
{
    /// <summary>Das Skript braucht höchstens etwa zehn Minuten. Läuft der Agent danach noch, ist es gescheitert.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(15);

    private readonly Lock _lock = new();
    private System.Diagnostics.Stopwatch? _running;
    /// <summary>Die Zugangsdaten sind weg, ein zweiter Versuch ist nicht möglich.</summary>
    private bool _final;

    /// <summary>Läuft die Deinstallation, darf sich der Agent nicht neu verbinden oder neu registrieren.</summary>
    public bool IsUninstalling { get { lock (_lock) return _running is { } r && (_final || r.Elapsed < Patience); } }

    private bool Begin()
    {
        lock (_lock)
        {
            if (_running is { } r && (_final || r.Elapsed < Patience)) return false;
            _running = System.Diagnostics.Stopwatch.StartNew();
            return true;
        }
    }

    private void Reset() { lock (_lock) _running = null; }

    /// <summary>
    /// Merker im Datenordner, den Systemsteuerung, uninstall.ps1 und uninstall.sh vor dem Stoppen des Dienstes anlegen.
    /// Der endende Dienst erkennt daran die Deinstallation und meldet sie dem Server (ab 0.62.0).
    /// </summary>
    internal const string LocalMarker = "uninstalling";

    internal static void MarkLocal(string dataDirectory) => File.WriteAllText(Path.Combine(dataDirectory, LocalMarker), "");

    public bool IsLocalUninstall => File.Exists(Path.Combine(options.Value.DataDirectory, LocalMarker));

    /// <summary>Läuft der Dienst wieder, wurde eine frühere Deinstallation nicht zu Ende geführt oder der Agent neu installiert.</summary>
    public void ForgetLocal()
    {
        if (!IsLocalUninstall) return;
        try { File.Delete(Path.Combine(options.Value.DataDirectory, LocalMarker)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Merker der Deinstallation nicht gelöscht: {Message}", ex.Message); }
    }

    /// <summary>Der Wächter eines eben installierten Updates darf den Agent nach der Deinstallation nicht zurückholen.</summary>
    public async Task FinishLocalAsync()
    {
        guard.Confirm();
        await ReleaseAccountAsync();
    }

    private async Task ReleaseAccountAsync()
    {
        try { await adminAccount.ReleaseAsync(); }
        catch (Exception ex) { logger.LogWarning("Admin-Konto nicht freigegeben: {Message}", ex.Message); }
        // Ohne Bastion installiert sonst niemand mehr Updates.
        try { if (Actions.WindowsAutomatic.Release()) logger.LogInformation("Automatische Updates von Windows wieder eingestellt wie vorher"); }
        catch (Exception ex) { logger.LogWarning("Einstellungen von Windows Update nicht wiederhergestellt: {Message}", ex.Message); }
    }

    private static bool IsInstalled(string? program) => program is not null && string.Equals(Path.GetFileName(program), OperatingSystem.IsWindows() ? "bastion-agent.exe" : "bastion-agent", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Deinstalliert und meldet dem Server am Ende das Ergebnis (ab 0.95.0). Die Zugangsdaten löscht erst das Skript: Bricht es ab,
    /// etwa weil das Gerät ausgeschaltet wird, meldet sich der Agent beim nächsten Start wieder und versucht es noch einmal.
    /// </summary>
    /// <param name="start">Sagt dem Server Bescheid und holt den Beleg für die Meldung am Ende.</param>
    public async Task RunReportedAsync(Func<Task<UninstallTicketDto?>> start)
    {
        if (!OperatingSystem.IsWindows() || !Begin()) return;
        logger.LogWarning("Gerät wird im RMM entfernt, Agent wird deinstalliert");
        UninstallTicketDto? ticket;
        try { ticket = await start(); }
        catch (Exception ex)
        {
            // Ohne Beleg könnte niemand das Ende melden. Der Server schickt den Auftrag beim nächsten Verbinden noch einmal.
            logger.LogWarning("Beginn der Deinstallation nicht gemeldet, der Agent bleibt vorerst: {Message}", ex.Message);
            Reset();
            return;
        }
        if (ticket is null || stateStore.Load() is not { } state)
        {
            logger.LogInformation("Das Entfernen ist nicht mehr angefordert, der Agent bleibt");
            Reset();
            return;
        }

        var installed = Environment.ProcessPath;
        var (installDir, dataDir) = (Path.GetDirectoryName(installed) ?? "", options.Value.DataDirectory);
        var job = new UninstallReporter.Job(state.ServerUrl, state.ServerCertificate ?? options.Value.ServerCertificateThumbprint, state.AgentId, ticket.Ticket, installDir, dataDir, await ReleaseAsync());
        if (!IsInstalled(installed))
        {
            logger.LogWarning("Agent läuft nicht als installierte Programmdatei, nur Zugangsdaten gelöscht und beendet");
            lock (_lock) _final = true;
            stateStore.Delete();
            await UninstallReporter.SendAsync(job, new(job.AgentId, job.Ticket, true), TimeSpan.FromSeconds(30));
            lifetime.StopApplication();
            return;
        }
        try
        {
            RequireSafe(installDir, dataDir);
            var folder = UninstallReporter.NewFolder(Path.GetTempPath());
            // Etwa bei voller Festplatte: Weg soll der Agent trotzdem. Der Server zeigt dann, dass die Bestätigung fehlt.
            try { UninstallReporter.Prepare(folder, installed!, job); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Das Ergebnis der Deinstallation lässt sich nicht melden: {Message}", ex.Message); }
            logger.LogInformation("Starte Deinstallation, das Ergebnis meldet {Folder}", folder);
            StartReportedScript(installDir, dataDir, folder);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Deinstallation nicht gestartet");
            Reset();
            await UninstallReporter.SendAsync(job, new(job.AgentId, job.Ticket, false, [new(UninstallLeft.Start, ex.Message)], Log: string.Join('\n', job.Notes)), TimeSpan.FromMinutes(5));
        }
        // Das Skript stoppt den Dienst selbst.
    }

    /// <summary>Für Server vor 0.98.0: Bestätigt (der Server löscht dann das Gerät) und startet die Deinstallation.</summary>
    public async Task RunAsync(Func<Task> confirmToServer)
    {
        if (!Begin()) return;
        lock (_lock) _final = true;
        logger.LogWarning("Gerät wurde im RMM entfernt, Agent wird deinstalliert");

        var installed = Environment.ProcessPath;

        try { await confirmToServer(); }
        catch (Exception ex) { logger.LogWarning("Bestätigung an den Server fehlgeschlagen: {Message}", ex.Message); }

        // Zugangsdaten sofort weg, selbst wenn das Skript scheitert: der Agent kann sich so nicht mehr anmelden.
        stateStore.Delete();
        await ReleaseAsync();

        if (!IsInstalled(installed))
        {
            logger.LogWarning("Agent läuft nicht als installierte Programmdatei, nur Zugangsdaten gelöscht und beendet");
            lifetime.StopApplication();
            return;
        }

        var installDir = Path.GetDirectoryName(installed)!;
        var dataDir = options.Value.DataDirectory;
        logger.LogInformation("Starte Deinstallation");
        if (OperatingSystem.IsWindows()) StartWindowsScript(installDir, dataDir, Path.GetTempPath());
        else StartUnixScript(installDir, dataDir, Path.GetTempPath());
        // Das Skript stoppt den Dienst selbst.
    }

    /// <summary>Gibt zurück, was Bastion auf dem Gerät eingerichtet hat, bevor das Skript den Agent entfernt.</summary>
    /// <returns>Was dabei nicht geklappt hat. Das meiste davon versucht das Skript noch einmal.</returns>
    private async Task<List<string>> ReleaseAsync()
    {
        List<string> notes = [];
        void Note(string text) { logger.LogWarning("{Problem}", text); notes.Add(text); }
        guard.Confirm(); // sonst holt der Wächter eines eben installierten Updates den Agent zurück
        try { Channels.LinkHandler.Unregister(); }
        catch (Exception ex) { Note($"Zuordnung der Bastion-Links nicht entfernt: {ex.Message}"); }

        using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        {
            try { await rustDesk.ReleaseAsync(limit.Token); }
            catch (Exception ex) { Note($"RustDesk nicht entfernt: {ex.Message}"); }
        }

        try { await packages.ReleaseAsync(); }
        catch (Exception ex) { Note($"Paketquellen nicht entfernt: {ex.Message}"); }

        await ReleaseAccountAsync();
        return notes;
    }

    /// <summary>Das Skript aus packaging/. Der Agent hat es dabei, damit jeder Weg dasselbe entfernt (ab 0.72.0).</summary>
    internal static byte[] PackagedScript(string os)
    {
        using var stream = typeof(AgentUninstaller).Assembly.GetManifestResourceStream($"uninstall-{os}") ?? throw new InvalidOperationException("Das Skript zum Deinstallieren fehlt.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string NewScript(string temp, string extension) => Path.Combine(temp, $"bastion-uninstall-{Guid.NewGuid():N}{extension}");

    internal static void StartWindowsScript(string installDir, string dataDir, string temp)
    {
        var (packaged, own) = (NewScript(temp, ".ps1"), NewScript(temp, ".cmd"));
        var script = WindowsScript(installDir, dataDir, packaged); // prüft die Ordner, bevor etwas geschrieben wird
        File.WriteAllBytes(packaged, PackagedScript("windows"));
        File.WriteAllText(own, script, Encoding.ASCII);
        StartHidden(own, temp);
    }

    /// <summary>Wie <see cref="StartWindowsScript"/>, aber in einem eigenen Ordner und mit der Meldung am Ende.</summary>
    private static void StartReportedScript(string installDir, string dataDir, string folder)
    {
        var (packaged, own) = (Path.Combine(folder, "uninstall.ps1"), Path.Combine(folder, "uninstall.cmd"));
        File.WriteAllBytes(packaged, PackagedScript("windows"));
        File.WriteAllText(own, WindowsScript(installDir, dataDir, packaged, folder), Encoding.ASCII);
        StartHidden(own, Path.GetDirectoryName(folder)!);
    }

    private static void StartHidden(string script, string workingDirectory)
        => Process.Start(new ProcessStartInfo("cmd.exe", ["/d", "/c", script]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDirectory })?.Dispose();

    private static void StartUnixScript(string installDir, string dataDir, string temp)
    {
        var (packaged, own) = (NewScript(temp, ".sh"), NewScript(temp, ".sh"));
        var script = UnixScript(installDir, dataDir, packaged);
        File.WriteAllBytes(packaged, PackagedScript(OperatingSystem.IsMacOS() ? "macos" : "linux"));
        File.WriteAllText(own, script, new UTF8Encoding(false));
        // „set -m“ gibt dem Skript eine eigene Prozessgruppe, launchd beendet mit dem Dienst nur dessen Gruppe.
        Process.Start(new ProcessStartInfo("/bin/sh", ["-c", "set -m 2>/dev/null; /bin/sh \"$0\" </dev/null >/dev/null 2>&1 &", own]) { UseShellExecute = false, WorkingDirectory = temp })?.Dispose();
    }

    /// <summary>
    /// Windows: Kindprozesse überleben das Stoppen des Dienstes. Die Zeilen nach dem PowerShell-Skript greifen,
    /// wenn eine Richtlinie es sperrt, und bei einem abweichenden Ordner.
    /// </summary>
    /// <param name="report">Ordner mit dem Programm, das am Ende das Ergebnis meldet (<see cref="UninstallReporter"/>).</param>
    internal static string WindowsScript(string installDir, string dataDir, string packaged, string? report = null)
    {
        RequireSafe(installDir, dataDir);
        string In(string file) => $@"{report}\{file}";
        var run = $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{packaged}\" -Quiet";
        // Umlaute in der Ausgabe kommen nur mit der Codepage 65001 heil an.
        run = report is null ? $"{run} >nul 2>&1" : $"""
            chcp 65001 >nul
            {run} -ResultFile "{In(UninstallReporter.ProblemsFile)}" >"{In(UninstallReporter.OutputFile)}" 2>&1
            >"{In(UninstallReporter.CodeFile)}" echo %errorlevel%
            """;
        var end = report is null ? $"""
            del "{packaged}"
            del "%~f0"
            """ : $"""
            set "DOTNET_BUNDLE_EXTRACT_BASE_DIR={In("net")}"
            if exist "{In(UninstallReporter.Program)}" "{In(UninstallReporter.Program)}" {UninstallReporter.Command} "{report}" >nul 2>&1
            rmdir /s /q "{report}"
            """;
        return $"""
            @echo off
            rem Bastion Agent entfernen (vom Agent selbst gestartet)
            timeout /t 3 /nobreak >nul
            {run}
            schtasks.exe /delete /tn {Guard.GuardKeeper.ServiceName} /f >nul 2>&1
            sc.exe delete {Guard.GuardKeeper.ServiceName} >nul 2>&1
            net stop {Guard.GuardKeeper.ServiceName} >nul 2>&1
            net stop BastionAgent >nul 2>&1
            sc.exe delete BastionAgent >nul 2>&1
            reg.exe delete "HKLM\{Platform.InstalledProgram.RegistryPath}" /f /reg:64 >nul 2>&1
            if exist "{installDir}" timeout /t 3 /nobreak >nul
            if exist "{installDir}" rmdir /s /q "{installDir}"
            if exist "{dataDir}" rmdir /s /q "{dataDir}"
            {end}
            """.ReplaceLineEndings("\r\n");
    }

    /// <summary>Linux und macOS: Die eigenen Ordner zusätzlich, falls sie vom üblichen Platz abweichen.</summary>
    internal static string UnixScript(string installDir, string dataDir, string packaged)
    {
        RequireSafe(installDir, dataDir);
        return $"""
            #!/bin/sh
            # Bastion Agent entfernen (vom Agent selbst gestartet)
            sleep 2
            rm -f "$0"
            /bin/sh '{packaged}' --from-agent
            rm -rf '{installDir}' '{dataDir}'
            rm -f '{packaged}'
            """;
    }

    /// <summary>Schutz vor bösen Überraschungen: nur eigene, eindeutige Verzeichnisse werden gelöscht.</summary>
    internal static void RequireSafe(params string[] dirs)
    {
        foreach (var dir in dirs)
        {
            var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(full);
            var ok = name.Contains("bastion", StringComparison.OrdinalIgnoreCase)
                     && full.Count(c => c is '/' or '\\') >= 2
                     && full.IndexOfAny(['"', '\'', '%', '&', '|', '<', '>', '^', '\n', '\r', '`', '$']) < 0;
            if (!ok)
                throw new InvalidOperationException($"Verzeichnis '{dir}' wird aus Sicherheitsgründen nicht automatisch gelöscht.");
        }
    }
}
