using System.Diagnostics;
using System.Text;
using Bastion.Agent.Services;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Uninstall;

/// <summary>
/// Deinstalliert den Agent, nachdem das Gerät im RMM entfernt wurde. Ein kleines Skript im Temp-Ordner
/// stoppt den Dienst und löscht Dienst, Programm, Konfiguration und Zugangsdaten.
/// </summary>
public sealed class AgentUninstaller(
    IOptions<AgentOptions> options,
    AgentStateStore stateStore,
    IHostApplicationLifetime lifetime,
    Updates.UpdateGuard guard,
    RustDesk.RustDeskManager rustDesk,
    ILogger<AgentUninstaller> logger)
{
    private int _started;

    /// <summary>Läuft die Deinstallation, darf sich der Agent nicht neu verbinden oder neu registrieren.</summary>
    public bool IsUninstalling => Volatile.Read(ref _started) == 1;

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
        else Start(OperatingSystem.IsMacOS() ? MacScript(installDir, dataDir) : LinuxScript(installDir, dataDir), Path.GetTempPath(), ".sh", new UTF8Encoding(false), "/bin/sh");
        await Task.CompletedTask;
        // Das Skript stoppt den Dienst selbst; unter Windows überlebt es das, unter Linux/macOS stoppt es ihn zuletzt.
    }

    internal static void StartWindowsScript(string installDir, string dataDir, string temp)
        => Start(WindowsScript(installDir, dataDir), temp, ".cmd", Encoding.ASCII, "cmd.exe", "/d", "/c");

    private static void Start(string script, string temp, string extension, Encoding encoding, string shell, params string[] args)
    {
        var path = Path.Combine(temp, $"bastion-uninstall-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(path, script, encoding);
        Process.Start(new ProcessStartInfo(shell, [.. args, path]) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = temp })?.Dispose();
    }

    /// <summary>Windows: Kindprozesse überleben das Stoppen des Dienstes, daher erst stoppen, dann löschen.</summary>
    internal static string WindowsScript(string installDir, string dataDir)
    {
        RequireSafe(installDir, dataDir);
        return $"""
            @echo off
            rem Bastion Agent entfernen (vom Agent selbst gestartet)
            timeout /t 3 /nobreak >nul
            net stop BastionAgent >nul 2>&1
            sc.exe delete BastionAgent >nul 2>&1
            reg.exe delete "HKLM\{Platform.InstalledProgram.RegistryPath}" /f /reg:64 >nul 2>&1
            timeout /t 3 /nobreak >nul
            rmdir /s /q "{installDir}"
            rmdir /s /q "{dataDir}"
            del "%~f0"
            """.Replace("\n", "\r\n");
    }

    /// <summary>
    /// Linux: systemd beendet beim Stoppen alle Prozesse des Dienstes, auch dieses Skript.
    /// Darum zuerst alles löschen und den Dienst ganz am Ende stoppen.
    /// </summary>
    internal static string LinuxScript(string installDir, string dataDir)
    {
        RequireSafe(installDir, dataDir);
        return $"""
            #!/bin/sh
            # Bastion Agent entfernen (vom Agent selbst gestartet)
            sleep 2
            systemctl disable bastion-agent >/dev/null 2>&1 || true
            rm -f /etc/systemd/system/bastion-agent.service
            systemctl daemon-reload >/dev/null 2>&1 || true
            rm -rf '{installDir}' '{dataDir}'
            rm -f "$0"
            systemctl stop bastion-agent >/dev/null 2>&1 || true
            """;
    }

    /// <summary>macOS: wie Linux, launchd beendet beim Entladen auch dieses Skript, also zuletzt.</summary>
    internal static string MacScript(string installDir, string dataDir)
    {
        RequireSafe(installDir, dataDir);
        return $"""
            #!/bin/sh
            # Bastion Agent entfernen (vom Agent selbst gestartet)
            sleep 2
            PLIST=/Library/LaunchDaemons/de.bastion-rmm.agent.plist
            rm -f "$PLIST"
            rm -rf '{installDir}' '{dataDir}' /Library/Logs/BastionRMM
            rm -f "$0"
            launchctl bootout system/de.bastion-rmm.agent >/dev/null 2>&1 || true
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
