using System.Globalization;
using System.Text;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Agent-Log auf der Platte (ab 0.72.0): bleibt nach einem Neustart erhalten. Je Tag eine Datei, eine volle bekommt am selben Tag eine Nachfolgerin.
/// Nach <see cref="Days"/> Tagen oder über <see cref="MaxTotal"/> verschwinden die ältesten. Lesen darf sie nur der Administrator, wie den ganzen Datenordner.
/// Auch die Probe und der Wächter eines Updates schreiben hierher, deshalb öffnet jede Zeile die Datei kurz und allein.
/// </summary>
public sealed class LogFile(string directory, long maxFile = 5 * 1024 * 1024, long maxTotal = LogFile.MaxTotal, TimeProvider? time = null)
{
    public const int Days = 30;
    public const long MaxTotal = 50 * 1024 * 1024;
    private const string Pattern = "agent-????-??-??-???.log";
    private readonly Lock _gate = new();
    private DateTime _brokenUntil;
    private string? _current;
    private DateOnly _day;

    /// <summary>Lässt sich die Datei nicht schreiben, etwa weil die Platte voll ist, läuft der Agent ohne sie weiter.</summary>
    public void Add(string line)
    {
        lock (_gate)
        {
            var now = (time ?? TimeProvider.System).GetLocalNow().DateTime;
            if (now < _brokenUntil) return;
            try
            {
                var today = DateOnly.FromDateTime(now);
                if (_current is null || _day != today)
                {
                    CreateDirectory();
                    _day = today;
                    _current = Files().LastOrDefault(f => DayOf(f) == today) ?? PathOf(today, 1);
                    CleanUp();
                }
                if (File.Exists(_current) && new FileInfo(_current).Length >= maxFile)
                {
                    _current = PathOf(today, int.Parse(Path.GetFileNameWithoutExtension(_current)[^3..], CultureInfo.InvariantCulture) + 1);
                    CleanUp();
                }
                using var file = Retry(() => Open(_current));
                file.Seek(0, SeekOrigin.End);
                file.Write(Encoding.UTF8.GetBytes(line + "\n"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _current = null;
                _brokenUntil = now.AddMinutes(1);
            }
        }
    }

    /// <summary>Die letzten Zeilen aus allen Dateien, älteste zuerst; <paramref name="keep"/> entscheidet, welche zählen.</summary>
    public IReadOnlyList<string> Tail(int count, Func<string, bool>? keep = null)
    {
        lock (_gate)
        {
            var parts = new List<List<string>>();
            var found = 0;
            foreach (var path in Files().Reverse())
            {
                if (found >= count) break;
                try
                {
                    using var file = Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    using var reader = new StreamReader(file, Encoding.UTF8);
                    var lines = new List<string>();
                    var wanted = true;
                    while (reader.ReadLine() is { } line)
                    {
                        // Eine Zeile ohne Zeitangabe gehört zur Meldung davor.
                        if (AgentLogLevels.LevelOf(line) is not null) wanted = keep?.Invoke(line) != false;
                        if (wanted) lines.Add(line);
                    }
                    parts.Insert(0, lines);
                    found += lines.Count;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return parts.SelectMany(p => p).TakeLast(count).ToList();
        }
    }

    /// <summary>
    /// Ein Teil des Logs von hinten nach vorn (ab 0.74.0). Gelesen wird Datei für Datei, im Speicher steht nie mehr als der Teil selbst. <paramref name="cursor"/> ist
    /// die Stelle aus dem vorigen Teil („Datei:Zeile“), ab der es weiter zurück geht.
    /// </summary>
    public AgentLogPage Page(int count, Func<string, bool>? keep, string? search, string? cursor, int maxChars)
    {
        var (from, before) = cursor?.Split(':') is [var name, var number] && int.TryParse(number, out var n) ? (name, n) : (null, int.MaxValue);
        lock (_gate)
        {
            var parts = new List<List<(string At, string Line)>>();
            var found = 0;
            foreach (var path in Files().Reverse())
            {
                var file = Path.GetFileName(path);
                if (from is not null && string.CompareOrdinal(file, from) > 0) continue;
                if (found >= count) break;
                var limit = file == from ? before : int.MaxValue;
                var lines = new Queue<(string, string)>();
                try
                {
                    using var stream = Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var wanted = true;
                    for (var i = 0; i < limit && reader.ReadLine() is { } line; i++)
                    {
                        // Eine Zeile ohne Zeitangabe gehört zur Meldung davor.
                        if (AgentLogLevels.LevelOf(line) is not null) wanted = keep?.Invoke(line) != false && (string.IsNullOrEmpty(search) || line.Contains(search, StringComparison.OrdinalIgnoreCase));
                        if (!wanted) continue;
                        lines.Enqueue(($"{file}:{i}", line));
                        if (lines.Count > count - found) lines.Dequeue();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                parts.Insert(0, [.. lines]);
                found += lines.Count;
            }
            var all = parts.SelectMany(p => p).ToList();
            var (start, chars) = (all.Count, 0);
            while (start > 0 && (chars += all[start - 1].Line.Length + 1) <= maxChars) start--;
            var more = start > 0 || found >= count;
            return new AgentLogPage(all.Skip(start).Select(l => l.Line).ToList(), more && start < all.Count ? all[start].At : null);
        }
    }

    /// <summary>
    /// Die nächsten Zeilen hinter <paramref name="position"/> („Datei:Byte“) für den Server (ab 0.80.0), höchstens <paramref name="max"/> Byte aus einer Datei.
    /// Ein Stück endet vor dem Beginn einer Meldung, damit ihre Zeilen beisammenbleiben. null = es gibt nichts Neues.
    /// </summary>
    public (string To, byte[] Text)? Next(string? position, int max)
    {
        var (name, offset) = position?.Split(':') is [var n, var at] && long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var o) ? (n, o) : ("", 0L);
        lock (_gate)
        {
            var files = Files();
            // Gibt es die Datei nicht mehr, geht es mit der nächsten weiter. Ist gar keine neuer, wurde die Uhr zurückgestellt: dann die letzte.
            var rest = files.Where(f => string.CompareOrdinal(Path.GetFileName(f), name) >= 0).ToList();
            if (rest.Count == 0) rest = files.TakeLast(1).ToList();
            foreach (var path in rest)
            {
                var file = Path.GetFileName(path);
                try
                {
                    using var stream = Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    // Kürzer als beim letzten Mal: Der Agent wurde neu installiert und hat die Datei neu begonnen.
                    var start = file == name && offset <= stream.Length ? offset : 0;
                    if (start >= stream.Length) continue;
                    stream.Seek(start, SeekOrigin.Begin);
                    var text = new byte[(int)Math.Min(max, stream.Length - start)];
                    stream.ReadExactly(text);
                    if (start + text.Length < stream.Length) text = text[..Cut(text)];
                    return (string.Create(CultureInfo.InvariantCulture, $"{file}:{start + text.Length}"), text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return null;
        }
    }

    private static int Cut(byte[] text)
    {
        var last = 0;
        for (var i = text.Length; (i = Array.LastIndexOf(text, (byte)'\n', i - 1)) > 0;)
        {
            if (last == 0) last = i + 1;
            if (i + 26 <= text.Length && AgentLogLevels.LevelOf(Encoding.UTF8.GetString(text, i + 1, 25)) is not null) return i + 1;
        }
        return last > 0 ? last : text.Length;
    }

    private string PathOf(DateOnly day, int part) => Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"agent-{day:yyyy-MM-dd}-{Math.Min(part, 999):000}.log"));

    private static DateOnly? DayOf(string path)
        => DateOnly.TryParseExact(Path.GetFileName(path).AsSpan(6, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>Älteste zuerst, das ergibt sich aus dem Namen.</summary>
    private IReadOnlyList<string> Files()
    {
        try { return Directory.Exists(directory) ? Directory.GetFiles(directory, Pattern).Order(StringComparer.Ordinal).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Läuft, bevor eine neue Datei beginnt, und lässt ihr Platz.</summary>
    private void CleanUp()
    {
        var files = Files().Where(f => f != _current).ToList();
        var total = files.Sum(f => new FileInfo(f).Length);
        foreach (var file in files)
        {
            if (total + maxFile <= maxTotal && DayOf(file) is { } day && day > _day.AddDays(-Days)) continue;
            total -= new FileInfo(file).Length;
            File.Delete(file);
        }
    }

    private void CreateDirectory()
    {
        if (Directory.Exists(directory)) return;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory); // erbt die Rechte des Datenordners
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static FileStream Open(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static FileStream Retry(Func<FileStream> open)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return open(); }
            catch (IOException ex) when (attempt < 20 && ex is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(10); }
        }
    }

    /// <summary>
    /// Am Mac schreibt launchd die Ausgabe des Agents ohne Obergrenze in eine eigene Datei. Seit 0.72.0 steht das Log hier, dort landet nur noch, was .NET bei einem
    /// Absturz ausgibt. Eine zu groß gewordene Datei wird auf ihr Ende gekürzt.
    /// </summary>
    public static void Trim(string path, long limit = 5 * 1024 * 1024, int rest = 1024 * 1024)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length <= limit) return;
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var tail = new byte[rest];
            file.Seek(-rest, SeekOrigin.End);
            file.ReadExactly(tail);
            var line = Array.IndexOf(tail, (byte)'\n') + 1;
            file.SetLength(0);
            file.Seek(0, SeekOrigin.Begin);
            file.Write(tail, line, tail.Length - line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
