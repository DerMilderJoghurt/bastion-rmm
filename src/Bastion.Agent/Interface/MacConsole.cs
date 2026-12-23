using System.Diagnostics;
using System.Runtime.Versioning;

namespace Bastion.Agent.Interface;

/// <summary>Wer am Bildschirm des Macs arbeitet, und Programme dort öffnen (ab 0.60.0).</summary>
internal static class MacConsole
{
    /// <summary>Am Anmeldefenster gehört die Konsole root, dann ist niemand da.</summary>
    [SupportedOSPlatform("macos")]
    public static uint? User() => ParseUser(Run("/usr/bin/stat", "-f", "%u", "/dev/console").Output);

    internal static uint? ParseUser(string output) => uint.TryParse(output.Trim(), out var uid) && uid >= 500 ? uid : null;

    /// <summary>Der Dienst startet das Programm in der Sitzung des Benutzers und mit dessen Rechten. Ergebnis: Fehlertext oder null.</summary>
    [SupportedOSPlatform("macos")]
    public static Task<string?> OpenAsync(uint uid, string app) => Task.Run(() =>
    {
        var (code, output) = Run("/bin/launchctl", "asuser", uid.ToString(), "/usr/bin/sudo", "-n", "-u", $"#{uid}", "/usr/bin/open", "-g", app);
        return code == 0 ? null : output.Trim();
    });

    private static (int Code, string Output) Run(string file, params string[] args)
    {
        using var p = Bastion.Agent.Actions.VerboseLog.Start(new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(20000)) { p.Kill(); return (-1, "Zeitüberschreitung"); }
        return (p.ExitCode, output.Result + error.Result);
    }
}
