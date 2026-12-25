using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Agent.Actions;

/// <summary>
/// Stille Deinstallation für Programme, die selbst keine nennen (ab 0.81.0). Viele sind mit Inno Setup oder NSIS verpackt, und deren
/// Deinstallation versteht immer dieselben Schalter.
/// </summary>
public static partial class SilentUninstall
{
    private const string Inno = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", Nsis = "/S";
    /// <summary>Die Kennung steht direkt hinter dem Programmteil, der samt Symbolen kaum größer als ein paar hundert KB ist.</summary>
    private const int NsisSearch = 2 * 1024 * 1024;
    private static readonly byte[] NsisMark = Encoding.ASCII.GetBytes("Nullsoft" + "Inst");
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), bool> Known = [];

    /// <param name="uninstall">UninstallString des Eintrags.</param>
    /// <param name="innoEntry">Der Eintrag stammt von Inno Setup, siehe <see cref="IsInnoEntry"/>.</param>
    /// <returns>Programm und Schalter oder null, wenn der Installer unbekannt ist.</returns>
    public static (string File, string Arguments)? Command(string? uninstall, bool innoEntry, Func<string, bool>? isNsis = null)
    {
        if (Split(uninstall) is not var (file, args)) return null;
        var quiet = innoEntry && InnoFile().IsMatch(file) ? Inno : (isNsis ?? IsNsis)(file) ? Nsis : null;
        // Nach vorne: „_?=Ordner“ muss bei NSIS das Letzte bleiben.
        return quiet is null ? null : (file, $"{quiet} {args}".TrimEnd());
    }

    public static bool IsInnoEntry(string key, IEnumerable<string> values)
        => key.EndsWith("_is1", StringComparison.OrdinalIgnoreCase) || values.Any(v => v.StartsWith("Inno Setup:", StringComparison.OrdinalIgnoreCase));

    /// <summary>Trennt Programm und Schalter, auch wenn der Pfad trotz Leerzeichen nicht in Anführungszeichen steht. Nur Programme auf lokalen Laufwerken.</summary>
    internal static (string File, string Arguments)? Split(string? line)
        => Line().Match(Environment.ExpandEnvironmentVariables(line ?? "").Trim()) is { Success: true } m ? (m.Groups["file"].Value, m.Groups["args"].Value.Trim()) : null;

    internal static bool IsNsis(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return false;
            return Known.GetOrAdd((file.ToUpperInvariant(), info.Length, info.LastWriteTimeUtc), _ =>
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var start = new byte[(int)Math.Min(info.Length, NsisSearch)];
                return start.AsSpan(0, stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false)).IndexOf(NsisMark) >= 0;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    [GeneratedRegex("""^(?:"(?<file>[A-Z]:\\[^"]+\.exe)"|(?<file>[A-Z]:\\[^"]+?\.exe)(?=\s|$))(?<args>.*)$""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Line();
    [GeneratedRegex(@"\\unins\d{3}\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InnoFile();
}
