using System.Text;

namespace Bastion.Agent.Remote.Background;

/// <summary>Macht aus dem, was der Techniker auswählt oder eintippt, eine Befehlszeile für Windows.</summary>
internal static class CommandLines
{
    /// <summary>Endungen, die „Datei ausführen“ annimmt.</summary>
    public static readonly string[] Extensions = [".exe", ".msi", ".msc", ".bat", ".cmd", ".ps1"];

    public static string? BuiltIn(string key, string system, string? pwsh)
    {
        var tool = (string name) => Quote(system + "\\" + name);
        return key switch
        {
            "cmd" => Terminal(tool("cmd.exe"), system),
            "powershell" => Terminal(tool(@"WindowsPowerShell\v1.0\powershell.exe") + " -NoLogo", system),
            "pwsh" => pwsh is null ? null : Terminal(Quote(pwsh) + " -NoLogo", system),
            // Die neue Oberfläche des Task-Managers zeichnet ohne sichtbaren Bildschirm nichts, -d öffnet unter Windows 11 die klassische.
            "taskmgr" => tool("Taskmgr.exe") + (Environment.OSVersion.Version.Build >= 22000 ? " -d" : ""),
            "regedit" => Quote(Path.GetDirectoryName(system) + "\\regedit.exe") + " -m",
            "services" or "eventvwr" or "compmgmt" => tool("mmc.exe") + " " + tool(key + ".msc"),
            _ => null,
        };
    }

    /// <summary>Konsolenprogramme immer im klassischen Fenster: Windows Terminal zeichnet auf einer verborgenen Arbeitsfläche nichts.</summary>
    public static string Terminal(string commandLine, string system)
        => Environment.OSVersion.Version.Build >= 17763 ? Quote(system + "\\conhost.exe") + " " + commandLine : commandLine;

    /// <summary>Datei nach ihrer Endung öffnen; null, wenn die Endung nicht vorgesehen ist.</summary>
    public static string? File(string path, string? arguments, string system)
    {
        if (path.Contains('"')) return null;
        var rest = string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments.Trim();
        return Extension(path) switch
        {
            ".exe" or ".com" or ".scr" => Quote(path) + rest,
            ".msi" => $"{Quote(system + "\\msiexec.exe")} /i {Quote(path)}{rest}",
            ".msc" => $"{Quote(system + "\\mmc.exe")} {Quote(path)}{rest}",
            ".cpl" => $"{Quote(system + "\\control.exe")} {Quote(path)}{rest}",
            // cmd entfernt das äußere Paar Anführungszeichen, deshalb doppelt. /k lässt das Ergebnis stehen.
            ".bat" or ".cmd" => Terminal($"{Quote(system + "\\cmd.exe")} /k \"{Quote(path)}{rest}\"", system),
            ".ps1" => Terminal($"{Quote(system + @"\WindowsPowerShell\v1.0\powershell.exe")} -NoLogo -NoExit -ExecutionPolicy Bypass -File {Quote(path)}{rest}", system),
            _ => null,
        };
    }

    /// <summary>Freie Eingabe wie im Fenster „Ausführen“: Steht vorn eine Datei, die Windows nicht selbst startet (z. B. devmgmt.msc), öffnet sie das passende Programm.</summary>
    public static string Command(string input, string system)
    {
        var text = Environment.ExpandEnvironmentVariables(input.Trim());
        var (first, rest) = Split(text);
        if (Extension(first) is ".msc" or ".cpl" or ".bat" or ".cmd" or ".ps1" or ".msi")
        {
            var path = first.Contains('\\') ? first : System.IO.File.Exists(system + "\\" + first) ? system + "\\" + first : first;
            return File(path, rest, system) ?? text;
        }
        return Extension(first) is "" or ".exe" && Path.GetFileNameWithoutExtension(first.Replace('\\', '/')).ToLowerInvariant() is "cmd" or "powershell" or "pwsh" or "wsl" or "netsh" or "diskpart" or "nslookup"
            ? Terminal(text, system) : text;
    }

    internal static (string First, string Arguments) Split(string text)
    {
        if (text.StartsWith('"') && text.IndexOf('"', 1) is > 0 and var end) return (text[1..end], text[(end + 1)..].Trim());
        var space = text.IndexOf(' ');
        return space < 0 ? (text, "") : (text[..space], text[(space + 1)..].Trim());
    }

    private static string Extension(string path)
    {
        var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[dot..].ToLowerInvariant();
    }

    /// <summary>Pfad in Anführungszeichen. Ein Anführungszeichen im Pfad gibt es unter Windows nicht, es fiele aus der Befehlszeile heraus.</summary>
    public static string Quote(string path) => new StringBuilder("\"").Append(path.Replace("\"", "")).Append('"').ToString();
}
