using System.Diagnostics;
using System.Text;
using Bastion.Agent.Services;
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
    private int _started;

    /// <summary>Läuft die Deinstallation, darf sich der Agent nicht neu verbinden oder neu registrieren.</summary>
    public bool IsUninstalling => Volatile.Read(ref _started) == 1;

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
    }

    /// <summary>Bestätigt dem Server (der dann das Gerät löscht) und startet die Deinstallation.</summary>
    public async Task RunAsync(Func<Task> confirmToServer)
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        logger.LogWarning("Gerät wurde im RMM entfernt, Agent wird deinstalliert");

        var installed = Environment.ProcessPath;
        var exeName = OperatingSystem.IsWindows() ? "bastion-agent.exe" : "bastion-agent";
        var isInstalled = installed is not null && string.Equals(Path.GetFileName(installed), exeName, StringComparison.OrdinalIgnoreCase);

        try { await confirmToServer(); }
        catch (Exception ex) { logger.LogWarning("Bestätigung an den Server fehlgeschlagen: {Message}", ex.Message); }

        guard.Confirm(); // sonst holt der Wächter eines eben installierten Updates den Agent zurück
        try { Channels.LinkHandler.Unregister(); }
        catch (Exception ex) { logger.LogWarning("Zuordnung der Bastion-Links nicht entfernt: {Message}", ex.Message); }

        // Zugangsdaten sofort weg, selbst wenn das Skript scheitert: der Agent kann sich so nicht mehr anmelden.
        stateStore.Delete();

        using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
        {
            try { await rustDesk.ReleaseAsync(limit.Token); }
            catch (Exception ex) { logger.LogWarning("RustDesk nicht entfernt: {Message}", ex.Message); }
        }

        try { await packages.ReleaseAsync(); }
        catch (Exception ex) { logger.LogWarning("Paketquellen nicht entfernt: {Message}", ex.Message); }

        await ReleaseAccountAsync();

        if (!isInstalled)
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
        await Task.CompletedTask;
        // Das Skript stoppt den Dienst selbst.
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
        Process.Start(new ProcessStartInfo("cmd.exe", ["/d", "/c", own]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = temp })?.Dispose();
    }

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
    internal static string WindowsScript(string installDir, string dataDir, string packaged)
    {
        RequireSafe(installDir, dataDir);
        return $"""
            @echo off
            rem Bastion Agent entfernen (vom Agent selbst gestartet)
            timeout /t 3 /nobreak >nul
            powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{packaged}" -Quiet >nul 2>&1
            schtasks.exe /delete /tn {Guard.GuardKeeper.ServiceName} /f >nul 2>&1
            sc.exe delete {Guard.GuardKeeper.ServiceName} >nul 2>&1
            net stop {Guard.GuardKeeper.ServiceName} >nul 2>&1
            net stop BastionAgent >nul 2>&1
            sc.exe delete BastionAgent >nul 2>&1
            reg.exe delete "HKLM\{Platform.InstalledProgram.RegistryPath}" /f /reg:64 >nul 2>&1
            if exist "{installDir}" timeout /t 3 /nobreak >nul
            if exist "{installDir}" rmdir /s /q "{installDir}"
            if exist "{dataDir}" rmdir /s /q "{dataDir}"
            del "{packaged}"
            del "%~f0"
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
