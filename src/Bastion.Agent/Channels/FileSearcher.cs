using System.Diagnostics;
using System.IO.Enumeration;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>Bedingungen einer Suche, vorbereitet für viele Namen.</summary>
internal sealed class SearchFilter
{
    private readonly string[] _words;
    private readonly HashSet<string> _extensions;
    private readonly FileSearch _search;

    public SearchFilter(FileSearch search)
    {
        _search = search;
        _words = (search.Text ?? "").Normalize().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _extensions = (search.Extensions ?? []).Select(e => e.Trim().TrimStart('.')).Where(e => e.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_words.Length > 20 || _extensions.Count > 200 || _words.Any(w => w.Length > 255)) throw new ArgumentException("Die Suche ist zu lang.");
        if (_words.Length == 0 && _extensions.Count == 0 && search is { MinSize: null, MaxSize: null, After: null, Before: null })
            throw new ArgumentException("Bitte einen Namen eingeben oder einen Filter wählen.");
    }

    /// <summary>Grenzt schon der Name ein? Nur dann lohnt das Verzeichnis von NTFS, es kennt weder Größe noch Datum.</summary>
    public bool ByName => _words.Length > 0 || _extensions.Count > 0;

    private bool OnlyFiles => _extensions.Count > 0 || _search.MinSize is not null || _search.MaxSize is not null || _search.Folders == false;

    public bool Name(string name, bool dir)
    {
        if (dir ? OnlyFiles : _search.Folders == true) return false;
        if (_extensions.Count > 0 && !_extensions.Contains(Path.GetExtension(name).TrimStart('.'))) return false;
        if (_words.Length == 0) return true;
        // macOS zerlegt Umlaute in Buchstabe und Punkte.
        if (!System.Text.Ascii.IsValid(name)) { try { name = name.Normalize(); } catch (ArgumentException) { } }
        foreach (var word in _words)
            if (word.AsSpan().IndexOfAny('*', '?') >= 0 ? !FileSystemName.MatchesSimpleExpression(word, name) : !name.Contains(word, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public bool Details(long size, DateTimeOffset modified)
        => (_search.MinSize is not { } min || size >= min) && (_search.MaxSize is not { } max || size <= max)
           && (_search.After is not { } after || modified >= after) && (_search.Before is not { } before || modified < before);
}

/// <summary>
/// Dateisuche (ab 0.66.0). Unter Windows liest sie bei NTFS das Verzeichnis des Laufwerks am Stück (<see cref="NtfsNames"/>),
/// sonst geht sie Ordner für Ordner durch.
/// </summary>
internal sealed class FileSearcher(FileSearch search, Action<IReadOnlyList<FileEntry>, FileScan> report, CancellationToken ct)
{
    public const int MaxHits = 1000;
    private readonly SearchFilter _filter = new(search);
    private readonly List<FileEntry> _batch = [];
    private readonly Stopwatch _since = Stopwatch.StartNew();
    private int _hits;
    private long _files, _folders, _unreadable;

    /// <returns>Umfang; More = 1, wenn es mehr Treffer gibt als angezeigt.</returns>
    public FileScan Run(IEnumerable<string> roots)
    {
        var mounts = FolderWalk.Mounts();
        foreach (var root in roots)
        {
            if (_hits >= MaxHits) break;
            if (!Volume(root)) Folders(root, mounts);
        }
        if (_batch.Count > 0) Flush(null);
        return Scan(null) with { More = _hits >= MaxHits ? 1 : 0 };
    }

    private FileScan Scan(string? current) => new(_files, _folders, _unreadable, Current: current);

    private void Flush(string? current)
    {
        report([.. _batch], Scan(current));
        _batch.Clear();
        _since.Restart();
    }

    private void Tick(string? current)
    {
        ct.ThrowIfCancellationRequested();
        if (_since.ElapsedMilliseconds > 400) Flush(current);
    }

    private void Hit(string path, string name, bool dir, long size, DateTimeOffset? modified, bool hidden)
    {
        _batch.Add(new FileEntry(name, dir, size, modified, hidden, path));
        _hits++;
    }

    private void Folders(string root, HashSet<string> mounts)
    {
        // Obere Ebenen zuerst: Was jemand sucht, liegt selten zwanzig Ordner tief.
        // Was in einem versteckten Ordner liegt, gilt auch als versteckt.
        var open = new Queue<(string Path, bool Hidden)>([(root, false)]);
        while (_hits < MaxHits && open.TryDequeue(out var next))
        {
            var (dir, away) = next;
            Tick(dir);
            if (FolderWalk.Read(dir, mounts) is not { } entries) { _unreadable++; continue; }
            foreach (var e in entries)
            {
                if (e.Dir) _folders++; else _files++;
                var path = Path.Combine(dir, e.Name);
                if (_filter.Name(e.Name, e.Dir) && _filter.Details(e.Size, e.Modified))
                {
                    Hit(path, e.Name, e.Dir, e.Size, e.Modified == default ? null : e.Modified, away || e.Hidden);
                    if (_hits >= MaxHits) return;
                }
                if (e.Descend) open.Enqueue((path, away || e.Hidden));
            }
        }
    }

    /// <returns>false, wenn das Laufwerk Ordner für Ordner zu durchsuchen ist.</returns>
    private bool Volume(string root)
    {
        if (!OperatingSystem.IsWindows() || !_filter.ByName || Path.GetPathRoot(root) != root) return false;
        List<string> found;
        try
        {
            if (new DriveInfo(root).DriveFormat != "NTFS") return false;
            found = NtfsNames.Find(root, _filter.Name, (files, folders) => { (_files, _folders) = (files, folders); Tick(root); });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
        var places = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in found)
        {
            Tick(root);
            try
            {
                FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                if (!info.Exists) continue; // Verwaltungsdateien von NTFS und eben Gelöschtes
                var size = info is FileInfo f ? f.Length : 0;
                if (!_filter.Details(size, info.LastWriteTimeUtc)) continue;
                Hit(path, info.Name, info is DirectoryInfo, size, info.LastWriteTimeUtc, Hidden(info.Attributes, info.Name) || InHidden(Path.GetDirectoryName(path), places));
                if (_hits >= MaxHits) break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return true;
    }

    private static bool Hidden(FileAttributes attributes, string name) => (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || name.StartsWith('.');

    /// <summary>Ob einer der Ordner darüber versteckt ist. Das Laufwerk selbst trägt die Attribute auch, zählt aber nicht.</summary>
    private static bool InHidden(string? dir, Dictionary<string, bool> known)
    {
        if (dir is null || Path.GetDirectoryName(dir) is not { } above) return false;
        if (known.TryGetValue(dir, out var hidden)) return hidden;
        try { hidden = Hidden(File.GetAttributes(dir), Path.GetFileName(dir)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return known[dir] = hidden || InHidden(above, known);
    }
}
