using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;

namespace Bastion.Agent.Roles;

/// <summary>Ein Fehler aus dem Protokoll eines Webservers. Adresse des Besuchers und Suchbegriffe liest der Agent gar nicht erst aus.</summary>
internal sealed record WebHit(string Site, DateTimeOffset At, string Method, string Path, int Code, int Sub)
{
    public string Shown => Sub > 0 ? $"{Code}.{Sub}" : Code.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Fehler der letzten 24 Stunden aus den Protokollen vom IIS (Format W3C). Gleich gebaut wie weblog.go für nginx und Apache.</summary>
internal static partial class WebLogs
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    private const long Tail = 24L << 20;
    private const int MaxFiles = 40, MaxErrors = 300;

    /// <summary>So schreibt http.sys Fehler auf, die der IIS gar nicht sieht, etwa „503“ bei einem angehaltenen Anwendungspool.</summary>
    private static string KernelLogs => Path.Combine(Environment.SystemDirectory, "LogFiles", "HTTPERR");

    /// <param name="folders">Nummer der Seite und ihr Ordner mit Protokollen.</param>
    public static List<WebHit> Read(IEnumerable<(string Site, string Folder)> folders, DateTimeOffset now, string? kernel = null)
    {
        var hits = new List<WebHit>();
        var since = now - Window;
        foreach (var (site, folder) in folders.Append(("", kernel ?? KernelLogs)))
            foreach (var file in Files(folder, since))
                try
                {
                    // Der IIS hält die Datei von heute offen.
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var fields = "";
                    if (stream.Length > Tail) { fields = Header(stream); stream.Seek(-Tail, SeekOrigin.End); }
                    using var reader = new StreamReader(stream);
                    hits.AddRange(Parse(reader, site, fields, since));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return hits;
    }

    private static IEnumerable<string> Files(string folder, DateTimeOffset since)
    {
        try { return Directory.Exists(folder) ? [.. new DirectoryInfo(folder).EnumerateFiles("*.log").Where(f => f.LastWriteTimeUtc > since.UtcDateTime).OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxFiles).Select(f => f.FullName)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string Header(Stream stream)
    {
        var start = new byte[4096];
        var n = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        return System.Text.Encoding.UTF8.GetString(start, 0, n).Split('\n').FirstOrDefault(l => l.StartsWith("#Fields:", StringComparison.Ordinal)) ?? "";
    }

    internal static IEnumerable<WebHit> Parse(TextReader reader, string site, string header, DateTimeOffset since)
    {
        var (date, time, method, path, code, sub, siteAt) = Columns(header);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("#Fields:", StringComparison.Ordinal)) { (date, time, method, path, code, sub, siteAt) = Columns(line); continue; }
            if (line.Length == 0 || line[0] == '#' || code < 0 || path < 0 || time < 0) continue;
            var parts = line.Split(' ');
            if (parts.Length <= Math.Max(Math.Max(code, path), time) || !int.TryParse(parts[code], out var status) || status < 400) continue;
            // Ohne Spalte „date“ lässt sich der Tag nicht sagen, solche Zeilen zählen nicht. Die Zeiten sind immer UTC.
            if (date < 0 || !DateTimeOffset.TryParseExact($"{parts[date]} {parts[time]}", "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) || at < since) continue;
            yield return new(siteAt >= 0 && siteAt < parts.Length ? parts[siteAt] : site, at, method >= 0 && method < parts.Length ? parts[method] : "", Quiet(parts[path]), status, sub >= 0 && sub < parts.Length && int.TryParse(parts[sub], out var s) ? s : 0);
        }
    }

    private static (int Date, int Time, int Method, int Path, int Code, int Sub, int Site) Columns(string header)
    {
        var names = header.TrimEnd('\r').Split(' ').Skip(1).ToList();
        int At(string name) => names.IndexOf(name);
        return (At("date"), At("time"), At("cs-method"), Math.Max(At("cs-uri-stem"), At("cs-uri")), At("sc-status"), At("sc-substatus"), At("s-siteid"));
    }

    [GeneratedRegex("^(?:[0-9]{3,}|[0-9a-fA-F-]{16,}|.{60,})$")]
    private static partial Regex LongId { get; }
    [GeneratedRegex("[^@]+@[^@]+")]
    private static partial Regex MailId { get; }

    /// <summary>Kürzt eine Adresse: ohne Suchbegriffe, Nummern, Kennungen und Mailadressen. So fallen auch gleiche Fehler zusammen.</summary>
    internal static string Quiet(string path)
    {
        path = path.Split('?', ';')[0];
        path = string.Join('/', path.Split('/').Select(p => LongId.IsMatch(p) || MailId.IsMatch(p) ? "…" : p));
        return path.Length > 200 ? path[..200] + " …" : path;
    }

    internal static string Meaning(int code, int sub) => (code, sub) switch
    {
        (403, 14) => "Es gibt keine Startseite in diesem Ordner", (403, 4) => "Nur mit https erlaubt", (404, 13) => "Die Datei ist größer als erlaubt", (404, 3) => "Für diese Dateiart ist nichts eingerichtet", (500, 19) => "Die Datei web.config ist fehlerhaft", (500, 30) or (500, 31) or (502, 5) => "Das Programm der Seite startet nicht",
        (400, _) => "Die Anfrage war fehlerhaft", (401, _) => "Anmeldung nötig oder falsch", (403, _) => "Zugriff nicht erlaubt", (404, _) => "Diese Seite gibt es nicht", (405, _) => "Diese Art von Anfrage ist nicht erlaubt", (408, _) => "Der Besucher hat zu lange gebraucht", (413, _) => "Die Datei ist größer als erlaubt", (429, _) => "Zu viele Anfragen",
        (500, _) => "Das Programm der Seite ist abgestürzt", (502, _) => "Das Programm hinter der Seite läuft nicht", (503, _) => "Die Seite ist überlastet oder abgeschaltet", (504, _) => "Das Programm hinter der Seite antwortet nicht rechtzeitig",
        ( >= 500, _) => "Fehler auf dem Server", _ => "Die Anfrage wurde abgelehnt",
    };

    /// <param name="names">Nummer der Seite → Name.</param>
    public static List<Dictionary<string, object?>> Rows(IReadOnlyList<WebHit> hits, IReadOnlyDictionary<string, string> names)
        => [.. hits.GroupBy(h => (Site: names.GetValueOrDefault(h.Site) ?? "", h.Path, h.Code, h.Sub)).Select(g => (g.Key, Count: g.Count(), Last: g.Max(h => h.At), g.First().Shown))
            .OrderByDescending(g => g.Key.Code >= 500).ThenByDescending(g => g.Count).ThenBy(g => g.Key.Path, StringComparer.Ordinal).Take(MaxErrors)
            .Select(g => new Dictionary<string, object?>
            {
                ["id"] = $"iis|{g.Key.Site}|{g.Shown}|{g.Key.Path}", ["instance"] = "iis", ["title"] = g.Key.Path, ["site"] = g.Key.Site, ["code"] = g.Shown, ["count"] = (long)g.Count, ["last"] = g.Last.ToUnixTimeMilliseconds(),
                ["meaning"] = Meaning(g.Key.Code, g.Key.Sub), ["server"] = g.Key.Code >= 500 ? 1L : 0L, ["type"] = "iis", ["tone"] = g.Key.Code >= 500 ? "bad" : g.Key.Code is 404 or 401 ? "outline" : "warn",
            })];
}
