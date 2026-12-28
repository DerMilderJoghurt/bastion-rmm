using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Trägt nach dem Neustart nach, was die Prüfung vor dem Start von Windows ergeben hat (ab 0.103.2). Im Ereignisprotokoll steht davon nichts, Defender schreibt nur eine eigene Logdatei.
/// Der Auftrag liegt solange im Datenordner, denn dazwischen läuft der Agent nicht.
/// </summary>
internal static partial class OfflineResult
{
    /// <param name="AskedUtc">Wann die Prüfung angefordert war. Älteres in der Logdatei gehört nicht dazu.</param>
    /// <param name="Scan">Das Ergebnis, null = steht noch aus.</param>
    internal sealed record Order(DateTimeOffset AskedUtc, string By, AvScanDto? Scan = null);

    /// <param name="Threats">Zahl der Funde, null = steht nicht da.</param>
    /// <param name="Code">Womit die Prüfung endete, null = kein Ende gefunden.</param>
    internal sealed record Run(TimeSpan Length, int? Threats, string? Code);

    internal const string Product = "Microsoft Defender";
    /// <summary>So lange wartet der Agent nach dem Start auf ein Ergebnis, und so lange auf den Neustart.</summary>
    internal static readonly TimeSpan Late = TimeSpan.FromMinutes(3), Forget = TimeSpan.FromDays(7);
    private const int MaxLog = 8 * 1024 * 1024;

    private static string OrderFile => Path.Combine(AgentPaths.DefaultDataDirectory(), "defender-offline.json");
    private static string LogFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft Antimalware", "Support", "msssWrapper.log");

    [GeneratedRegex(@"^(START|FINISH|[A-Z]+)\t(\d{4}/\d\d/\d\d \d\d:\d\d:\d\d)")] private static partial Regex Head();
    [GeneratedRegex(@"Number of threats from scan: (\d{1,6})", RegexOptions.IgnoreCase)] private static partial Regex Count();
    [GeneratedRegex(@"Offline scan completed with (0x[0-9A-Fa-f]{8})", RegexOptions.IgnoreCase)] private static partial Regex End();

    public static void Ask(DateTimeOffset now, string by) => Write(new(now, by));
    public static void Drop() { try { File.Delete(OrderFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AntivirusActions.Log?.Invoke($"{OrderFile} nicht gelöscht: {ex.Message}"); } }

    private static void Write(Order order)
    {
        try { File.WriteAllText(OrderFile, JsonSerializer.Serialize(order, JsonSerializerOptions.Web)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AntivirusActions.Log?.Invoke($"Defender: Der Auftrag zur Prüfung beim Neustart ließ sich nicht merken, das Ergebnis fehlt dann in Bastion. {ex.Message}"); }
    }

    private static Order? Read()
    {
        try { return File.Exists(OrderFile) ? JsonSerializer.Deserialize<Order>(File.ReadAllText(OrderFile), JsonSerializerOptions.Web) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Gibt es ein Ergebnis? Einen Tag lang auch nach einem Neustart des Agents noch einmal, danach ist es vergessen.</summary>
    [SupportedOSPlatform("windows")]
    public static (AvScanDto Scan, bool Fresh)? Check(DateTimeOffset now, DateTimeOffset boot)
    {
        if (Read() is not { } order) return null;
        if (order.Scan is { } known)
        {
            if (now - (known.EndedUtc ?? order.AskedUtc) < TimeSpan.FromDays(1)) return (known, false);
            Drop();
            return null;
        }
        var (written, text) = Log();
        var scan = Judge(order, now, boot, written, text is null ? null : Parse(text), LastOffline());
        if (scan is null) { if (now - order.AskedUtc > Forget) Drop(); return null; }
        AntivirusActions.Log?.Invoke($"Defender: Prüfung beim Neustart, angefordert am {order.AskedUtc.ToLocalTime():dd.MM.yyyy HH:mm} von {order.By}. {scan.Result}");
        Write(order with { Scan = scan });
        return (scan, true);
    }

    /// <param name="written">Wann die Logdatei zuletzt geschrieben wurde. Die Zeiten darin stehen ohne Zeitzone da, deshalb zählt nur ihr Abstand.</param>
    /// <param name="last">Ende der letzten Prüfung laut Registrierung, zur Gegenprobe.</param>
    /// <returns>null = das Gerät ist seit dem Auftrag nicht neu gestartet, oder es ist noch zu früh.</returns>
    internal static AvScanDto? Judge(Order order, DateTimeOffset now, DateTimeOffset boot, DateTimeOffset? written, Run? run, DateTimeOffset? last)
    {
        if (boot <= order.AskedUtc) return null;
        AvScanDto Done(DateTimeOffset end, TimeSpan length, string text, bool ok) => new(Product, AvArea.Offline, end - length < order.AskedUtc ? order.AskedUtc : end - length, null, end, text, ok);
        if (written is { } at && at > order.AskedUtc && run is { Code: { } code })
        {
            if (code.TrimStart('0', 'x', 'X').Length > 0) return Done(at, run.Length, $"Die Prüfung beim Neustart ist mit dem Fehler {code} abgebrochen.", false);
            return Done(at, run.Length, run.Threats switch
            {
                null => "Fertig. Wie viel Defender gefunden hat, steht nicht in seinem Log.",
                0 => "Fertig, nichts gefunden.",
                1 => "Defender hat vor dem Start von Windows 1 Fund gemeldet und versucht, ihn zu entfernen. Starte zur Kontrolle eine vollständige Prüfung.",
                { } n => $"Defender hat vor dem Start von Windows {n} Funde gemeldet und versucht, sie zu entfernen. Starte zur Kontrolle eine vollständige Prüfung.",
            }, run.Threats is null or 0);
        }
        if (last is { } end_ && end_ > order.AskedUtc && end_ <= now) return Done(end_, TimeSpan.Zero, "Fertig. Wie viel Defender gefunden hat, steht nicht in seinem Log.", true);
        return now - boot < Late ? null : Done(boot, TimeSpan.Zero, "Das Gerät ist neu gestartet, die Prüfung ist dabei aber nicht gelaufen. Versuch es noch einmal.", false);
    }

    /// <summary>
    /// Je Eintrag eine Zeile mit Stufe und Zeit, darunter der Text. Neue Läufe hängt Defender an, es zählt der letzte „START“.
    /// </summary>
    internal static Run? Parse(string text)
    {
        DateTime? start = null, last = null;
        int? threats = null;
        string? code = null;
        foreach (var line in text.Replace("\0", "").Split('\n'))
        {
            if (Head().Match(line.TrimStart('\uFEFF')) is { Success: true } head)
            {
                if (!DateTime.TryParseExact(head.Groups[2].Value, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
                if (head.Groups[1].Value == "START") (start, threats, code) = (at, null, null);
                last = at;
            }
            else if (Count().Match(line) is { Success: true } count) threats = int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture);
            else if (End().Match(line) is { Success: true } end) code = end.Groups[1].Value;
        }
        return start is { } from && last is { } to ? new(to > from ? to - from : TimeSpan.Zero, threats, code) : null;
    }

    [SupportedOSPlatform("windows")]
    private static (DateTimeOffset? Written, string? Text) Log()
    {
        try
        {
            var file = new FileInfo(LogFile);
            if (!file.Exists || file.Length > MaxLog) return (null, null);
            // Am BOM erkennt .NET den Zeichensatz, meist UTF-16.
            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), System.Text.Encoding.Unicode, detectEncodingFromByteOrderMarks: true);
            return (file.LastWriteTimeUtc, reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, null); }
    }

    /// <summary>„LastOfflineScan“, acht Byte FILETIME in UTC.</summary>
    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? LastOffline()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Scan");
            return Time(key?.GetValue("LastOfflineScan") as byte[]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    internal static DateTimeOffset? Time(byte[]? value)
    {
        if (value is not { Length: 8 } || BitConverter.ToInt64(value) is not (> 0 and var ticks)) return null;
        try { return DateTimeOffset.FromFileTime(ticks).ToUniversalTime(); } catch (ArgumentOutOfRangeException) { return null; }
    }
}
