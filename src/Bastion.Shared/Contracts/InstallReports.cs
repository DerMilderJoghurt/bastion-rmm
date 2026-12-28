using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Bastion.Shared.Contracts;

/// <summary>Wie eine von Bastion gestartete Installation, Aktualisierung oder Deinstallation ausging (ab Agent 0.82.0).</summary>
/// <param name="Action">Siehe <see cref="InstallActions"/>.</param>
/// <param name="Key">Kennung, mit der sich derselbe Schritt wiederholen lässt, z. B. „winget:Mozilla.Firefox“ oder die Kennung aus der Software-Liste.</param>
/// <param name="Source">winget, msi, inno, nsis, exe, windows, apt, brew …</param>
/// <param name="Code">Exit-Code von winget, msiexec, apt … oder die Fehlernummer von Windows Update.</param>
/// <param name="Inner">Exit-Code des Installationsprogramms, das winget gestartet hat.</param>
/// <param name="Custom">Mit eigenen Parametern gestartet. Die kennt der Server nicht, sie können Lizenzschlüssel enthalten.</param>
/// <param name="Log">Ausgabe und Protokoll in UTF-8, mit GZip gepackt. Nur bei einem Fehler.</param>
/// <param name="Gone">Nur Windows-Updates: Bastion hatte nichts mehr zu tun, siehe <see cref="GoneUpdates"/> (ab Agent 0.94.4).</param>
/// <param name="Partial">Nur Windows-Updates: Windows hat es installiert, dabei aber Fehler gemeldet (ab Agent 0.94.5). <see cref="Ok"/> ist dann wahr, <see cref="Code"/> nennt die Fehlernummer.</param>
/// <param name="Program">Nur eigene Pakete: Das steht danach in der Software-Liste (ab Agent 0.98.0). Daran erkennt Bastion das Paket auf allen Geräten.</param>
public sealed record InstallReportDto(string Action, string Key, string Title, string Source, bool Ok, DateTimeOffset AtUtc, string? Version = null, int? Code = null, int? Inner = null,
    string? Message = null, string? JobId = null, bool AsUser = false, bool Custom = false, byte[]? Log = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Gone = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Partial = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SoftwareDto? Program = null);

/// <summary>Warum es für ein Windows-Update nichts mehr zu tun gab.</summary>
public static class GoneUpdates
{
    /// <summary>In der Zwischenzeit hat es jemand anderes installiert, zum Beispiel der Defender seine Signatur selbst.</summary>
    public const string Installed = "installed";
    /// <summary>Windows bietet es nicht mehr an.</summary>
    public const string Missing = "missing";
}

public static class InstallActions
{
    public const string Install = "install", Upgrade = "upgrade", Uninstall = "uninstall";
    /// <summary>Neu installieren: darüber oder erst deinstallieren (ab 0.80.0).</summary>
    public const string Reinstall = "reinstall", CleanReinstall = "cleanreinstall";
    public static readonly IReadOnlyList<string> All = [Install, Upgrade, Uninstall, Reinstall, CleanReinstall];
}

/// <summary>Protokolle von Installationsprogrammen: lesen, kürzen, Geheimes ausblenden, packen.</summary>
public static partial class InstallLog
{
    /// <summary>So viele Zeichen bleiben höchstens. Ein ausführliches Protokoll von Windows Installer hat leicht mehrere MB.</summary>
    public const int Max = 200_000;
    private const int Around = 60;

    /// <summary>MSI schreibt UTF-16, andere UTF-8 oder die alte Codepage des Systems. Nullzeichen fallen weg.</summary>
    public static string Decode(ReadOnlySpan<byte> data) => Text(data).Replace("\0", "");

    private static string Text(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data[2..]);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data[2..]);
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) data = data[3..];
        try { return new UTF8Encoding(false, true).GetString(data); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(data); }
    }

    /// <summary>Behält den Anfang der Fehlerstelle und das Ende. Dazwischen steht, wie viele Zeilen fehlen.</summary>
    public static string Shorten(string text, int max = Max)
    {
        if (text.Length <= max) return text;
        var lines = text.Split('\n');
        var spot = Array.FindIndex(lines, l => Stop().IsMatch(l));
        var from = lines.Length;
        for (var room = max * 2 / 3; from > 0 && room - lines[from - 1].Length - 1 > 0; from--) room -= lines[from - 1].Length + 1;
        var parts = new List<string>();
        var next = 0;
        void Gap(int until) { if (until > next) parts.Add($"[… {(until - next).ToString(CultureInfo.InvariantCulture)} Zeilen ausgelassen …]"); }
        if (spot >= 0 && spot < from)
        {
            var (start, end) = (Math.Max(0, spot - Around), Math.Min(from, spot + 10));
            Gap(start);
            parts.AddRange(lines[start..end].Select(l => l.Length > 2000 ? l[..2000] + " …" : l));
            next = end;
        }
        Gap(from);
        parts.AddRange(lines[from..]);
        var result = string.Join('\n', parts);
        return result.Length <= max ? result : result[^max..];
    }

    /// <summary>Blendet Kennwörter, Tokens und Lizenzschlüssel aus. Installationsprogramme schreiben ihre Parameter gern ins Protokoll.</summary>
    public static string Mask(string text)
        => string.Join('\n', text.Split('\n').Select(line =>
        {
            line = LogSecrets.Mask(line);
            return line.Contains('=') || line.Contains(':') ? Keys().Replace(line, "$1" + LogSecrets.Hidden) : line;
        }));

    public static byte[] Pack(string text)
    {
        using var to = new MemoryStream();
        using (var zip = new GZipStream(to, CompressionLevel.Optimal)) zip.Write(Encoding.UTF8.GetBytes(Mask(Shorten(Clean(text)))));
        return to.ToArray();
    }

    /// <summary>null, wenn es kein gepackter Text ist oder er entpackt zu groß wäre.</summary>
    public static string? Unpack(byte[]? data)
    {
        if (data is not { Length: > 0 }) return null;
        try
        {
            using var zip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            var room = new byte[Max * 4 + 1];
            var read = zip.ReadAtLeast(room, room.Length, throwOnEndOfStream: false);
            return read == room.Length ? null : Clean(Encoding.UTF8.GetString(room, 0, read));
        }
        catch (InvalidDataException) { return null; }
    }

    private static string Clean(string text) => text.Replace("\0", "").Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');

    [GeneratedRegex(@"\b(?:Return value|Rückgabewert) 3\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Stop();
    [GeneratedRegex("""(\b[\w.\-]*(?:pidkey|serial(?:number|nr|key)?|licen[sc]e(?:key|code)?|lizenz(?:schl[uü]ssel|code)?|productkey|activation(?:key|code)|passphrase|password|kennwort)\s*(?:=|:)\s*"?)[^\s"';,|]{4,}""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Keys();
}
