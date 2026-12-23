using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Agent.Services;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>
/// Der Agent als installierte Anwendung (ab 0.56.0). Windows: Eintrag unter „Installierte Apps“, den der Dienst bei jedem Start
/// auffrischt, damit ihn auch per Update aktualisierte Agents bekommen. Linux und Mac: eigene Zeile in der Software-Liste.
/// </summary>
public static class InstalledProgram
{
    public const string UninstallCommand = "uninstall";
    /// <summary>Ohne Rückfrage deinstallieren (ab 0.65.0): nach der Antwort im Fenster und für Skripte.</summary>
    public const string QuietSwitch = "--quiet";
    public const string DisplayName = "Bastion RMM Agent", Publisher = "Bastion RMM";
    public const string RegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\BastionRMM Agent";

    /// <summary>
    /// Werte des Windows-Eintrags. Bewusst ohne QuietUninstallString: In Bastion entfernt man den Agent über „Gerät entfernen“
    /// mit eigenem Recht, nicht über die Software-Liste.
    /// </summary>
    internal static Dictionary<string, object> Values(string exe, string version, DateTime installed, long bytes) => new()
    {
        ["DisplayName"] = DisplayName,
        ["DisplayVersion"] = version,
        ["Publisher"] = Publisher,
        ["DisplayIcon"] = $"{exe},0", // mit Index, damit Windows das leere Symbol älterer Versionen nicht aus dem Zwischenspeicher nimmt
        ["InstallLocation"] = exe[..Math.Max(0, exe.LastIndexOf('\\'))],
        ["InstallDate"] = installed.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture),
        ["EstimatedSize"] = (int)Math.Min(int.MaxValue, bytes / 1024),
        ["UninstallString"] = $"\"{exe}\" {UninstallCommand}",
        ["NoModify"] = 1,
        ["NoRepair"] = 1,
    };

    [SupportedOSPlatform("windows")]
    public static void Register()
    {
        if (Environment.ProcessPath is not { } exe) return;
        var file = new FileInfo(exe);
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.CreateSubKey(RegistryPath);
        foreach (var (name, value) in Values(exe, InventoryCollector.AgentVersion, Directory.GetCreationTime(file.DirectoryName!), file.Length))
            key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
    }

    [SupportedOSPlatform("windows")]
    public static void Unregister()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        hklm.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
    }

    /// <summary>Zeile für die Software-Liste unter Linux und auf dem Mac.</summary>
    public static SoftwareDto Entry()
    {
        var dir = Path.GetDirectoryName(Environment.ProcessPath);
        return new SoftwareDto("agent|bastion", DisplayName, InventoryCollector.AgentVersion, Publisher, dir, "agent", "machine", null,
            dir is null ? null : DateOnly.FromDateTime(Directory.GetCreationTime(dir)), null, false);
    }

    /// <summary>
    /// „Deinstallieren“ in den Windows-Einstellungen: fragt nach, holt bei Bedarf Administratorrechte und entfernt den Agent restlos.
    /// Ohne Bildschirm (Dienst, Skript als SYSTEM) entfällt die Rückfrage, dort könnte niemand antworten.
    /// </summary>
    public static int RunUninstall(string dataDirectory, bool quiet = false)
    {
        if (!OperatingSystem.IsWindows()) { Console.Error.WriteLine("Bitte das Skript uninstall.sh verwenden."); return 1; }
        var exe = Environment.ProcessPath!;
        if (!quiet && Process.GetCurrentProcess().SessionId != 0 && !UninstallQuestion.Ask()) return 1;
        if (!Environment.IsPrivilegedProcess)
        {
            try { using var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(exe, $"{UninstallCommand} {QuietSwitch}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }); return 0; }
            catch (System.ComponentModel.Win32Exception) { return 1; } // Rückfrage abgelehnt
        }
        try { Channels.LinkHandler.Unregister(); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        try { Uninstall.AgentUninstaller.MarkLocal(dataDirectory); } // damit der Dienst sich beim Beenden abmeldet
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex.Message); }
        // In den Temp-Ordner von Windows, nicht in den des Benutzers: Dort könnte ein anderes Programm das Skript vor dem Start austauschen.
        var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        Uninstall.AgentUninstaller.StartWindowsScript(Path.GetDirectoryName(exe)!, dataDirectory, temp);
        return 0;
    }
}
