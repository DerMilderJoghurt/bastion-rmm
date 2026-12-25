using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Upkeep;

/// <param name="Position">Wo die Meldung anfängt. Fortsetzungszeilen haben keine.</param>
public sealed record LogLine(string Text, int Level, string? Position);

/// <summary>Teil eines Protokolls, die älteste Zeile zuerst.</summary>
/// <param name="Before">Von hier geht es weiter zurück; null = das war der Anfang.</param>
/// <param name="After">Von hier geht es weiter nach vorn.</param>
/// <param name="End">Neueres gibt es im Moment nicht.</param>
public sealed record LogPage(IReadOnlyList<LogLine> Lines, string? Before, string After, bool End);

/// <summary>Ab dieser Schwere und nur Meldungen, in denen der Suchtext vorkommt.</summary>
public sealed record LogQuery(string Level = AgentLogLevels.Info, string Search = "")
{
    internal bool Matches(string entry) => AgentLogLevels.Includes(Level, entry) && (Search.Length == 0 || entry.Contains(Search, StringComparison.CurrentCultureIgnoreCase));
}

/// <summary>
/// Ein Protokoll in Dateien (ab 0.76.1), je Tag eine oder mehrere: „bastion-2026-12-25-001.log“. Bewusst nicht in der Datenbank, denn gebraucht wird es vor allem
/// dann, wenn die Probleme hat. Eine Stelle heißt „2026-12-25-001:4711“, Datei und Byte. So kommen ältere und neue Zeilen lückenlos.
/// </summary>
public sealed partial class LogFiles(string folder, string name)
{
    /// <summary>Danach beginnt die nächste Datei. So lässt sich auch ein einzelner Tag mit sehr vielen Meldungen kürzen.</summary>
    internal const int MaxFile = 4 * 1024 * 1024;
    /// <summary>So viel liest eine Anfrage höchstens, wenn der Filter wenig findet.</summary>
    internal const long MaxScan = 24 * 1024 * 1024;

    private readonly Lock _lock = new();
    private FileStream? _file;
    private string _open = "";

    [GeneratedRegex(@"\A(\d{4}-\d{2}-\d{2}-\d{3}):(\d{1,10})\z")] private static partial Regex Place();
    [GeneratedRegex(@"\A(.+)-(\d{4}-\d{2}-\d{2}-\d{3})\.log\z")] private static partial Regex FileName();

    public string Name => name;
    private string PathOf(string part) => Path.Combine(folder, $"{name}-{part}.log");

    /// <summary>Teile mit ihrer Größe, der älteste zuerst.</summary>
    public IReadOnlyList<(string Part, long Size)> Parts()
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFiles($"{name}-*.log").Select(f => (FileName().Match(f.Name), f.Length)).Where(f => f.Item1.Success && f.Item1.Groups[1].Value == name)
                .Select(f => (f.Item1.Groups[2].Value, f.Length)).OrderBy(f => f.Item1, StringComparer.Ordinal)];
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    /// <summary>Hängt eine Meldung an. Ein voller Datenträger hält Bastion nicht an, die Ausgabe des Containers gibt es weiterhin.</summary>
    /// <param name="entry">Erste Zeile wie <see cref="Head"/>, alle weiteren eingerückt.</param>
    public void Add(DateOnly day, string entry)
    {
        var bytes = Encoding.UTF8.GetBytes(LogSecrets.Mask(entry).Replace("\0", "") + "\n");
        lock (_lock)
        {
            try
            {
                var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                // Nach der Zeitumstellung oder einer nachgeholten Zeile bleibt es beim laufenden Tag, die Dateien stehen immer in der Reihenfolge des Schreibens.
                if (_file is null || string.CompareOrdinal(date, _open[..10]) > 0 || _file.Length + bytes.Length > MaxFile) Next(date, bytes.Length);
                _file!.Write(bytes);
                _file.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Close(); }
        }
    }

    private void Next(string date, int size)
    {
        Close();
        Directory.CreateDirectory(folder);
        var (part, length) = Parts() is { Count: > 0 } all ? all[^1] : ("", 0);
        if (part.Length == 0 || string.CompareOrdinal(date, part[..10]) > 0) part = date + "-001";
        else if (length + size > MaxFile) part = $"{part[..10]}-{Math.Min(999, int.Parse(part[11..], CultureInfo.InvariantCulture) + 1):000}";
        var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite | FileShare.Delete };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        (_file, _open) = (new FileStream(PathOf(part), options), part);
    }

    public void Close()
    {
        lock (_lock) { _file?.Dispose(); _file = null; }
    }

    /// <summary>Löscht, was älter ist als die Frist oder zusammen zu viel Platz belegt, das Älteste zuerst. Der laufende Teil bleibt.</summary>
    public void Clean(DateOnly today, int days, long maxBytes)
    {
        var parts = Parts();
        var (oldest, total) = (today.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), parts.Sum(p => p.Size));
        foreach (var (part, size) in parts.SkipLast(1))
        {
            if (string.CompareOrdinal(part[..10], oldest) >= 0 && total <= maxBytes) break;
            try { File.Delete(PathOf(part)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            total -= size;
        }
    }

    // ---- Lesen ----
    private static (string Part, long At)? Parse(string? position) => position is not null && Place().Match(position) is { Success: true } m ? (m.Groups[1].Value, long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : null;

    public static bool IsPosition(string? position) => Parse(position) is not null;

    /// <summary>Stelle, an der dieser Tag beginnt.</summary>
    public static string StartOf(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "-000:0";

    /// <summary>Meldungen eines Teils zwischen zwei Stellen. Eine gerade erst halb geschriebene Zeile am Ende bleibt für das nächste Mal.</summary>
    private List<(long At, string Text)> Read(string part, long from, long? to, out long end)
    {
        end = from;
        byte[] bytes;
        try
        {
            using var file = new FileStream(PathOf(part), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = Math.Min(to ?? file.Length, file.Length) - from;
            if (length <= 0) return [];
            file.Position = from;
            bytes = new byte[length];
            bytes = bytes[..file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)];
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        var entries = new List<(long At, string Text)>();
        for (var start = 0; start < bytes.Length;)
        {
            var stop = Array.IndexOf(bytes, (byte)'\n', start);
            if (stop < 0) break;
            // Weiter, solange eingerückte Zeilen folgen.
            while (stop + 1 < bytes.Length && bytes[stop + 1] == ' ' && Array.IndexOf(bytes, (byte)'\n', stop + 1) is > 0 and var more) stop = more;
            entries.Add((from + start, Encoding.UTF8.GetString(bytes, start, stop - start)));
            start = stop + 1;
            end = from + start;
        }
        return entries;
    }

    private static IEnumerable<LogLine> Lines(string part, long at, string entry)
    {
        var level = AgentLogLevels.LevelOf(entry) ?? 1;
        var first = true;
        foreach (var line in entry.Split('\n')) { yield return new(line, level, first ? $"{part}:{at}" : null); first = false; }
    }

    /// <summary>Die letzten Zeilen vor einer Stelle.</summary>
    /// <param name="position">null = vom Ende.</param>
    public LogPage Older(string? position, LogQuery query, int count)
    {
        var parts = Parts();
        var place = Parse(position);
        var (found, lines, scanned) = (new List<IEnumerable<LogLine>>(), 0, 0L);
        string? before = null, after = null;
        for (var i = parts.Count - 1; i >= 0; i--)
        {
            var part = parts[i].Part;
            if (place is { } p && string.CompareOrdinal(part, p.Part) > 0) continue;
            if (lines >= count || scanned >= MaxScan) { before = $"{part}:{parts[i].Size}"; break; }
            var entries = Read(part, 0, place?.Part == part ? place.Value.At : null, out var end);
            after ??= $"{part}:{end}";
            scanned += end;
            for (var n = entries.Count - 1; n >= 0; n--)
            {
                if (lines >= count) { before = $"{part}:{entries[n + 1].At}"; break; }
                if (!query.Matches(entries[n].Text)) continue;
                var list = Lines(part, entries[n].At, entries[n].Text).ToList();
                found.Add(list);
                lines += list.Count;
            }
            if (before is not null) break;
        }
        found.Reverse();
        return new([.. found.SelectMany(f => f)], before, position ?? after ?? StartOf(DateOnly.MinValue), position is null);
    }

    /// <summary>Die nächsten Zeilen ab einer Stelle.</summary>
    public LogPage Newer(string position, LogQuery query, int count)
    {
        var place = Parse(position) ?? throw new ArgumentException("Keine Stelle in einem Protokoll.", nameof(position));
        var (found, scanned, after) = (new List<LogLine>(), 0L, position);
        var parts = Parts().Where(p => string.CompareOrdinal(p.Part, place.Part) >= 0).ToList();
        foreach (var (part, _) in parts)
        {
            if (found.Count >= count || scanned >= MaxScan) return new(found, position, after, false);
            var from = part == place.Part ? place.At : 0;
            var entries = Read(part, from, null, out var end);
            scanned += end - from;
            for (var n = 0; n < entries.Count; n++)
            {
                if (found.Count >= count) return new(found, position, $"{part}:{entries[n].At}", false);
                if (query.Matches(entries[n].Text)) found.AddRange(Lines(part, entries[n].At, entries[n].Text));
            }
            after = $"{part}:{end}";
        }
        return new(found, position, after, true);
    }

    public long Size => Parts().Sum(p => p.Size);

    /// <summary>Alles, was da ist, in einem Stück.</summary>
    public async Task WriteAsync(Stream target, CancellationToken ct)
    {
        foreach (var (part, size) in Parts())
        {
            try
            {
                await using var file = new FileStream(PathOf(part), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                await file.CopyToAsync(target, ct);
            }
            catch (FileNotFoundException) { }
        }
    }

    /// <summary>Beginn einer Meldung, geschrieben wie im Protokoll des Agents: „2026-12-25 08:15:00 WARN “.</summary>
    public static string Head(DateTime at, LogLevel level) => string.Create(CultureInfo.InvariantCulture, $"{at:yyyy-MM-dd HH:mm:ss} {level switch
    {
        LogLevel.Trace => "TRACE", LogLevel.Debug => "DEBUG", LogLevel.Information => "INFO ", LogLevel.Warning => "WARN ", LogLevel.Error => "ERROR", _ => "CRIT ",
    }}");
}
