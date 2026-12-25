namespace Bastion.Shared.Contracts;

/// <summary>
/// Woher PowerShell 7 und ffmpeg offiziell kommen (ab 0.80.0) und welche Dateien daraus Bastion braucht. Server und Agent halten sich an dieselben Regeln.
/// </summary>
public static class ToolSources
{
    public const string PowerShell = "pwsh", Ffmpeg = "ffmpeg";

    /// <summary>Repository auf GitHub. PowerShell veröffentlicht Microsoft selbst, die Builds von BtbN verlinkt ffmpeg.org für Windows.</summary>
    public static string? Repository(string name) => name switch { PowerShell => "PowerShell/PowerShell", Ffmpeg => "BtbN/FFmpeg-Builds", _ => null };

    /// <summary>Der Agent lädt nur aus den Veröffentlichungen dieser Repositorys, auch wenn ihm jemand etwas anderes nennt.</summary>
    public static bool IsOfficial(string name, string? url)
        => Repository(name) is { } repo && url is not null && url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.Ordinal)
           && !url.Contains("..", StringComparison.Ordinal) && !url.Contains('\\') && !url.Contains('?') && !url.Contains('#');

    /// <summary>Damit startet das Programm.</summary>
    public static string? Program(string name) => name switch { PowerShell => "pwsh.exe", Ffmpeg => "ffmpeg.exe", _ => null };

    /// <summary>
    /// Wohin eine Datei aus dem Paket gehört, null = überflüssig. Von ffmpeg reichen das Programm, seine Bibliotheken und die Lizenz, alles in einem Ordner.
    /// Das offizielle Paket enthält auch Dokumentation, Entwicklerdateien und weitere Programme. Andere Pakete bleiben, wie sie sind.
    /// </summary>
    public static string? Keep(string name, string entry)
    {
        if (name != Ffmpeg) return entry;
        var file = entry[(entry.LastIndexOf('/') + 1)..];
        var folder = entry[..^file.Length].TrimEnd('/');
        folder = folder[(folder.LastIndexOf('/') + 1)..];
        return file == "LICENSE.txt" || (folder == "bin" || !entry.Contains('/')) && (file == "ffmpeg.exe" || file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) ? file : null;
    }
}
