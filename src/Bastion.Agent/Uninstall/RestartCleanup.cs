using System.Diagnostics;
using System.Security;
using System.Text;

namespace Bastion.Agent.Uninstall;

/// <summary>
/// Hält ein anderes Programm nach der Deinstallation noch eine Datei fest, löscht eine einmalige Aufgabe den Rest beim nächsten Neustart (ab 0.95.1).
/// Ist der Agent bis dahin neu installiert, rührt sie nichts an. Deshalb nicht die Löschliste von Windows, die auch die neuen Dateien träfe.
/// </summary>
internal static class RestartCleanup
{
    /// <summary>Steht so auch in install.ps1 und uninstall.ps1.</summary>
    internal const string TaskName = "BastionAgentCleanup";

    internal static string TaskXml(IReadOnlyList<string> paths)
    {
        AgentUninstaller.RequireSafe([.. paths]);
        var remove = string.Join(" & ", paths.Select(p => $"rmdir /s /q \"{p}\""));
        var command = $"/d /c \"sc.exe query {Updates.AgentUpdater.WindowsServiceName} >nul 2>&1 || ({remove}) & schtasks.exe /delete /tn {TaskName} /f >nul 2>&1\"";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Bastion RMM</Author>
                <Description>Löscht einmalig, was nach der Deinstallation von Bastion RMM noch von einem Programm benutzt wurde.</Description>
              </RegistrationInfo>
              <Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers>
              <Principals><Principal id="System"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
              </Settings>
              <Actions Context="System">
                <Exec><Command>%SystemRoot%\System32\cmd.exe</Command><Arguments>{SecurityElement.Escape(command)}</Arguments></Exec>
              </Actions>
            </Task>
            """;
    }

    /// <returns>Warum es nicht geht, sonst null.</returns>
    public static async Task<string?> ScheduleAsync(string folder, IReadOnlyList<string> paths)
    {
        var file = Path.Combine(folder, "cleanup.xml");
        try
        {
            await File.WriteAllTextAsync(file, TaskXml(paths), Encoding.Unicode);
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe", ["/create", "/tn", TaskName, "/xml", file, "/f"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var (output, error) = (process.StandardOutput.ReadToEndAsync(limit.Token), process.StandardError.ReadToEndAsync(limit.Token));
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode == 0 ? null : Problem($"{await error} {await output}".Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) { return Problem(ex.Message); }
    }

    private static string Problem(string reason) => $"Der Rest lässt sich nicht beim nächsten Neustart löschen: {reason}";
}
