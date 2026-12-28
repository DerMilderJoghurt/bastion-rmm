using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Roles;

/// <summary>Ein Windows-Dienst und das Programm dahinter.</summary>
/// <param name="Command">Ganzer Aufruf, wie er in der Registrierung steht.</param>
internal sealed record ServiceProgram(string Name, string Display, string Program, string Command, string Version);

/// <summary>Findet Dienste an ihrem Programm. Den Namen legt bei PostgreSQL, MySQL und Apache jeder selbst fest.</summary>
internal static class ServicePrograms
{
    [SupportedOSPlatform("windows")]
    public static List<ServiceProgram> Find(params string[] programs)
    {
        var found = new List<ServiceProgram>();
        using var all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (var name in all?.GetSubKeyNames() ?? [])
        {
            using var key = all!.OpenSubKey(name);
            if (key?.Text("ImagePath") is not { Length: > 0 } command || !programs.Any(p => command.Contains(p, StringComparison.OrdinalIgnoreCase)) || key.GetValue("Start") is not int) continue;
            var program = Environment.ExpandEnvironmentVariables(ProgramOf(command));
            if (!programs.Contains(Path.GetFileName(program), StringComparer.OrdinalIgnoreCase)) continue;
            var version = "";
            try { version = CleanText.Of(FileVersionInfo.GetVersionInfo(program).ProductVersion) ?? ""; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            found.Add(new(name, key.Text("DisplayName") is { Length: > 0 } d && d[0] != '@' ? d : name, program, command, version));
        }
        return found;
    }

    [SupportedOSPlatform("windows")]
    public static bool Runs(string name) => ServiceActions.Collect()?.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Status == "running";

    /// <summary>Pfad des Programms am Anfang eines Aufrufs, mit oder ohne Anführungszeichen.</summary>
    internal static string ProgramOf(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"')) return command[1..].Split('"')[0];
        var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? command.Split(' ')[0] : command[..(end + 4)];
    }

    /// <summary>Wert einer Angabe im Aufruf: <c>-D "C:\Daten"</c> oder <c>--datadir=C:\Daten</c>.</summary>
    internal static string? Option(string command, string name)
    {
        var at = command.IndexOf(name, StringComparison.Ordinal);
        if (at < 0) return null;
        // Bei „"--defaults-file=C:\my.ini"“ steht das Anführungszeichen vor der ganzen Angabe.
        var whole = at > 0 && command[at - 1] == '"';
        var rest = command[(at + name.Length)..].TrimStart('=', ' ');
        var value = whole ? rest.Split('"')[0] : rest.StartsWith('"') ? rest[1..].Split('"')[0] : rest.Split(' ')[0];
        return value.Length > 0 ? value.Trim() : null;
    }
}
