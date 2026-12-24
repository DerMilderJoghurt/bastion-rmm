using System.Diagnostics.Eventing.Reader;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Veeam Agent für Windows (ab 0.79.0). Der freie Agent hat keine Schnittstelle: Ergebnisse stehen im Ereignisprotokoll „Veeam Agent“ (110 = gestartet, 190 = beendet),
/// der Fortschritt nur im Protokoll des Auftrags. https://helpcenter.veeam.com/docs/agentforwindows/userguide/appendix_events.html
/// </summary>
internal static partial class VeeamAgent
{
    internal sealed record Event(int Id, DateTimeOffset At, int Level, string? Job, string Message, IReadOnlyList<string> Values);
    /// <param name="Lines">Die letzten Zeilen des Protokolls.</param>
    internal sealed record Log(string Name, DateTimeOffset Written, IReadOnlyList<string> Lines, string? JobId, IReadOnlyList<(DateTime At, string Text)>? Notable = null);

    private const string Root = @"C:\ProgramData\Veeam\Endpoint", LogName = "Veeam Agent";
    private const int Tail = 3000;
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    /// <summary>Kennung eines Auftrags je Protokolldatei. Sie ändert sich nicht, die Suche danach geht durch große Dateien.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase);

    public static string Manager => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Veeam", "Endpoint Backup", "Veeam.EndPoint.Manager.exe");
    public static bool Installed => File.Exists(Manager);

    [SupportedOSPlatform("windows")]
    public static List<BackupJob>? Jobs() => Installed ? Build(Events(), Logs(all: true), DateTimeOffset.UtcNow) : null;
    public static List<BackupProgress> Running() => Logs(all: false).Select(l => (l, p: Progress(l, DateTimeOffset.UtcNow))).Where(x => x.p.Running).Select(x => new BackupProgress(BackupAreas.VeeamAgent, x.l.JobId, x.l.Name, x.p.Percent)).ToList();

    [SupportedOSPlatform("windows")]
    private static List<Event> Events()
    {
        var list = new List<Event>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(LogName, PathType.LogName, "*[System[(EventID=110 or EventID=190 or EventID=191 or EventID=23010 or EventID=23090)]]") { ReverseDirection = true });
            for (var n = 0; n < 2000 && reader.ReadEvent(TimeSpan.FromSeconds(5)) is { } record; n++)
                using (record)
                {
                    if (record.TimeCreated is not { } at) continue;
                    string message;
                    try { message = CleanText.Of(record.FormatDescription()) ?? ""; } catch (EventLogException) { message = ""; }
                    var values = record.Properties.Select(p => CleanText.Of(p.Value?.ToString()) ?? "").ToList();
                    if (message.Length == 0) message = string.Join(" ", values);
                    list.Add(new(record.Id, new DateTimeOffset(at).ToUniversalTime(), record.Level ?? 0, JobName(message), message, values));
                }
        }
        catch (EventLogNotFoundException) { }
        return list;
    }

    /// <summary>Der Name steht in Anführungszeichen, je nach Version einfache oder doppelte.</summary>
    internal static string? JobName(string message) => Quoted().Match(message) is { Success: true } m ? m.Groups[2].Value.Trim() is { Length: > 0 } name ? name.StartsWith("EndpointBackup ", StringComparison.Ordinal) ? name[15..] : name : null : null;

    /// <param name="all">false = nur, was gerade geschrieben wird.</param>
    private static List<Log> Logs(bool all)
    {
        if (!Directory.Exists(Root)) return [];
        var list = new List<Log>();
        foreach (var file in new DirectoryInfo(Root).EnumerateFiles("Job.*.Backup.log", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 })
            .Where(f => !f.Name.Contains("Deployer", StringComparison.OrdinalIgnoreCase)).GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(f => f.LastWriteTimeUtc)!))
            if (all || DateTime.UtcNow - file.LastWriteTimeUtc < Fresh)
                try { list.Add(new(file.Name["Job.".Length..^".Backup.log".Length], file.LastWriteTimeUtc, DateTime.UtcNow - file.LastWriteTimeUtc < Fresh ? ReadTail(file.FullName) : [], JobId(file.FullName), all ? ReadNotable(file.FullName) : null)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SystemInventory.Notice?.Invoke("Protokoll von Veeam Agent", ex.Message); }
        return list;
    }

    /// <summary>Veeam schreibt weiter in die Datei, deshalb ohne Sperre öffnen und nur das Ende lesen.</summary>
    private static List<string> ReadTail(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(stream.Length, 2_000_000), SeekOrigin.End);
        using var reader = new StreamReader(stream);
        var lines = new Queue<string>();
        while (reader.ReadLine() is { } line) { if (string.IsNullOrWhiteSpace(line)) continue; lines.Enqueue(line); if (lines.Count > Tail) lines.Dequeue(); }
        return [.. lines];
    }

    /// <summary>Fehler, Warnungen und Ergebnisse aus dem Protokoll, für die Einzelheiten der letzten Läufe. Ältere Teile packt Veeam in Archive.</summary>
    private static List<(DateTime At, string Text)> ReadNotable(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Seek(-Math.Min(stream.Length, 10_000_000), SeekOrigin.End);
        using var reader = new StreamReader(stream);
        return Notable(Lines(reader));
        static IEnumerable<string> Lines(StreamReader reader) { while (reader.ReadLine() is { } line) yield return line; }
    }

    /// <summary>Zeilen beginnen mit „[05.01.2024 10:05:55] &lt;21&gt; Error    “, in der Uhrzeit des Geräts.</summary>
    internal static List<(DateTime At, string Text)> Notable(IEnumerable<string> lines)
    {
        var list = new List<(DateTime, string)>();
        foreach (var line in lines)
        {
            if (LogLine().Match(line) is not { Success: true } m || !DateTime.TryParseExact(m.Groups[1].Value, "dd.MM.yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)) continue;
            var (level, text) = (m.Groups[2].Value, CleanText.Of(m.Groups[3].Value)!.Trim());
            if (text.Length == 0 || level is not ("Error" or "Warning") && !Result().IsMatch(text)) continue;
            text = $"{(level == "Info" ? "" : level + ": ")}{(text.Length > 400 ? text[..400] + " …" : text)}";
            if (list.Count == 0 || list[^1].Item2 != text) list.Add((at, text));
        }
        return list;
    }

    private static string? JobId(string path)
    {
        lock (Known) if (Known.TryGetValue(path, out var id)) return id;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        for (var n = 0; n < 20_000 && reader.ReadLine() is { } line; n++)
            if (IdIn(line) is { } found) { lock (Known) return Known[path] = found; }
        return null;
    }

    internal static string? IdIn(string line) => IdText().Match(line) is { Success: true } m && Guid.TryParse(m.Groups[1].Value, out var id) && id != Guid.Empty ? id.ToString() : null;

    /// <summary>Nur ein Protokoll, das gerade geschrieben wird und nicht mit dem Ende des Auftrags aufhört, gehört zu einer laufenden Sicherung.</summary>
    internal static (bool Running, int? Percent) Progress(Log log, DateTimeOffset now)
    {
        if (now - log.Written > Fresh || log.Lines.Count == 0) return (false, null);
        var (stopped, at, percent) = (-1, -1, 0);
        for (var i = 0; i < log.Lines.Count; i++)
        {
            if (log.Lines[i].Contains("Veeam Agent Job Stopped", StringComparison.OrdinalIgnoreCase)) stopped = i;
            if (Percent().Match(log.Lines[i]) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var p)) (at, percent) = (i, Math.Min(p, 100));
        }
        return stopped >= 0 && stopped >= log.Lines.Count - 1 ? (false, null) : (true, at > stopped ? percent : null);
    }

    internal static List<BackupJob> Build(IReadOnlyList<Event> events, IReadOnlyList<Log> logs, DateTimeOffset now)
    {
        // Ein gelöschter Auftrag verschwindet, außer er wurde danach unter demselben Namen neu angelegt oder lief noch einmal.
        var gone = events.Where(e => e.Id == 23090 && e.Job is not null).GroupBy(e => FileKey(e.Job!)).ToDictionary(g => g.Key, g => g.Max(e => e.At));
        var jobs = events.Where(e => e.Job is not null && e.Id != 23090).Select(e => e.Job!).Concat(logs.Select(l => l.Name)).GroupBy(FileKey)
            .Where(g => !gone.TryGetValue(g.Key, out var at) || events.Any(e => e.Id != 23090 && e.At > at && e.Job is not null && FileKey(e.Job) == g.Key)).Select(g => (g.Key, Name: g.First())).ToList();
        return jobs.Select(j =>
        {
            var own = events.Where(e => e.Job is not null && FileKey(e.Job) == j.Key).OrderBy(e => e.At).ToList();
            var (runs, start) = (new List<BackupRun>(), (DateTimeOffset?)null);
            foreach (var e in own)
                if (e.Id == 110) start = e.At;
                else if (e.Id == 190 && IsResult(e)) { runs.Add(new(start ?? e.At, e.At, e.Level switch { 1 or 2 => "bad", 3 => "warn", _ => "ok" }, null, Size(e.Message), null, Note(e))); start = null; }
            runs.Reverse();
            var log = logs.FirstOrDefault(l => FileKey(l.Name) == j.Key);
            for (var i = 0; i < Math.Min(runs.Count, BackupAreas.DetailedPerJob); i++) runs[i] = runs[i] with { More = More(runs[i], own, log) };
            if (log is not null && Progress(log, now) is { Running: true } p) runs.Insert(0, new(start ?? log.Written, null, null, Percent: p.Percent));
            var id = log?.JobId ?? own.SelectMany(e => e.Values).Select(v => Guid.TryParse(v, out var g) && g != Guid.Empty ? g.ToString() : null).OfType<string>().GroupBy(v => v).Where(g => g.Count() > 1 || jobs.Count == 1).MaxBy(g => g.Count())?.Key;
            return new BackupJob(BackupAreas.VeeamAgent, id, j.Name, "Dieses Gerät", "agent", "normal full standalone", runs, Note: jobs.Count > 1 && id is null ? "Bei mehreren Aufträgen braucht der Start die Job-ID. Sie steht im Veeam Agent im letzten Schritt des Auftrags." : null);
        }).ToList();
    }

    /// <summary>Ereignisse und die wichtigen Zeilen aus dem Protokoll zu einem Lauf.</summary>
    private static BackupMore? More(BackupRun run, IEnumerable<Event> events, Log? log)
    {
        var (from, to) = (run.Start.AddSeconds(-5), (run.End ?? run.Start).AddMinutes(1));
        var lines = events.Where(e => e.At >= from && e.At <= to && e.Message.Length > 0).Select(e => (At: e.At.LocalDateTime, Text: $"Windows-Ereignis {e.Id}: {Regex.Replace(e.Message, @"\s+", " ").Trim()}"))
            .Concat((log?.Notable ?? []).Where(l => l.At >= from.LocalDateTime && l.At <= to.LocalDateTime)).OrderBy(l => l.At).ToList();
        var neck = lines.Select(l => Bottleneck().Match(l.Text)).LastOrDefault(m => m.Success)?.Groups[1].Value;
        return lines.Count == 0 ? null : new(Neck: BackupText.Neck(neck), Log: BackupText.Fit([.. lines.Select(l => $"{l.At:HH:mm:ss}  {l.Text}")]));
    }

    /// <summary>„… finished with Success/Warning/Failed“. Andere Meldungen mit dieser Nummer gehören zu keinem Lauf. Ohne lesbaren Text zählt die Nummer allein.</summary>
    private static bool IsResult(Event e) => !e.Message.Contains(' ') || e.Message.Contains("finished with", StringComparison.OrdinalIgnoreCase);

    /// <summary>Im Dateinamen des Protokolls ersetzt Veeam Leer- und Sonderzeichen.</summary>
    private static string FileKey(string name) => new([.. name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_')]);

    /// <summary>Bei Erfolg steht in der Meldung nichts Neues.</summary>
    private static string? Note(Event e)
    {
        if (e.Level is not (1 or 2 or 3)) return null;
        var text = Regex.Replace(e.Message, @"\s+", " ").Trim();
        var at = text.IndexOf("Job details:", StringComparison.OrdinalIgnoreCase);
        return (at >= 0 ? text[(at + 12)..].Trim() : text) is { Length: > 0 } note ? note.Length > 600 ? note[..600] + " …" : note : null;
    }

    private static long? Size(string message)
        => SizeText().Match(message) is { Success: true } m && double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var n) ? (long)(n * Math.Pow(1024, "BKMGT".IndexOf(char.ToUpperInvariant(m.Groups[2].Value[0])))) : null;

    [GeneratedRegex(@"^\[(\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}:\d{2})(?:\.\d+)?\]\s*<\d+>\s*(\w+)\s+(.*)$")] private static partial Regex LogLine();
    [GeneratedRegex(@"session result|bottleneck|has been completed|processed size|transferred", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Result();
    [GeneratedRegex(@"primary bottleneck:\s*(\w+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Bottleneck();
    [GeneratedRegex("(['\"„])(.+?)['\"“]")] private static partial Regex Quoted();
    [GeneratedRegex(@"Job progress: '(\d{1,3})%'")] private static partial Regex Percent();
    [GeneratedRegex(@"job\s*(?:\[?id\]?|uid)\b[^0-9a-fA-F]{0,12}([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})", RegexOptions.IgnoreCase)] private static partial Regex IdText();
    [GeneratedRegex(@"(?:backup size|transferred)\D{0,12}(\d+(?:[.,]\d+)?)\s*([KMGT]?B)\b", RegexOptions.IgnoreCase)] private static partial Regex SizeText();
}
