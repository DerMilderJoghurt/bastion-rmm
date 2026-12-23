using System.Diagnostics;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Speicheranalyse (ab 0.66.0): durchläuft ein Laufwerk oder einen Ordner einmal und merkt sich die Größe jedes Unterordners.
/// Danach kommt jeder Ordner darin sofort, ohne neu zu rechnen.
/// </summary>
internal sealed class SpaceAnalysis
{
    public const int MaxEntries = 1000;
    private static readonly StringComparison Names = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private sealed class Folder(string name, Folder? parent)
    {
        public string Name { get; } = name;
        public Folder? Parent { get; } = parent;
        public List<Folder>? Children { get; set; }
        public long Size { get; set; }
        public long Files { get; set; }
        public long Folders { get; set; }
        public long Unreadable { get; set; }
    }

    private readonly string _path;
    private readonly Folder _root;
    private readonly DateTimeOffset _at = DateTimeOffset.UtcNow;
    private readonly HashSet<string> _mounts;
    /// <summary>Die Zeit reichte nicht für alles.</summary>
    public bool Incomplete { get; private set; }

    private SpaceAnalysis(string path)
    {
        _path = Path.TrimEndingDirectorySeparator(path);
        _root = new Folder("", null);
        _mounts = FolderWalk.Mounts();
    }

    /// <param name="progress">Kommt etwa zweimal je Sekunde mit bisherigem Umfang und Größe.</param>
    public static SpaceAnalysis Run(string path, TimeSpan budget, Action<FileScan, long>? progress, CancellationToken ct)
    {
        if (!Directory.Exists(path)) throw new IOException("Ordner nicht gefunden.");
        var analysis = new SpaceAnalysis(path);
        analysis.Scan(budget, progress, ct);
        return analysis;
    }

    private void Scan(TimeSpan budget, Action<FileScan, long>? progress, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var next = TimeSpan.FromMilliseconds(400);
        long files = 0, size = 0;
        var all = new List<Folder> { _root };
        var open = new Stack<(Folder Folder, string Path)>();
        open.Push((_root, _path.Length == 0 ? "/" : _path.EndsWith(':') ? _path + '\\' : _path));
        while (open.TryPop(out var at))
        {
            ct.ThrowIfCancellationRequested();
            if (watch.Elapsed > budget) { Incomplete = true; break; }
            if (watch.Elapsed > next)
            {
                next = watch.Elapsed + TimeSpan.FromMilliseconds(500);
                progress?.Invoke(new FileScan(files, all.Count - 1, Current: at.Path), size);
            }
            if (FolderWalk.Read(at.Path, _mounts) is not { } entries)
            {
                if (at.Folder == _root) throw new UnauthorizedAccessException("Der Ordner lässt sich nicht lesen.");
                at.Folder.Unreadable = 1;
                continue;
            }
            foreach (var e in entries)
            {
                if (!e.Dir) { at.Folder.Size += e.Size; at.Folder.Files++; files++; size += e.Size; continue; }
                if (!e.Descend) continue;
                var child = new Folder(e.Name, at.Folder);
                (at.Folder.Children ??= []).Add(child);
                all.Add(child);
                open.Push((child, Path.Combine(at.Path, e.Name)));
            }
        }
        // Eltern stehen immer vor ihren Kindern, rückwärts ist also jeder Ordner fertig, bevor er weitergezählt wird.
        for (var i = all.Count - 1; i > 0; i--)
        {
            var (folder, parent) = (all[i], all[i].Parent!);
            parent.Size += folder.Size;
            parent.Files += folder.Files;
            parent.Folders += folder.Folders + 1;
            parent.Unreadable += folder.Unreadable;
        }
    }

    private Folder? Find(string path)
    {
        var p = Path.TrimEndingDirectorySeparator(path);
        if (!p.StartsWith(_path, Names) || p.Length > _path.Length && p[_path.Length] != Path.DirectorySeparatorChar) return null;
        var folder = _root;
        foreach (var part in p[_path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            if ((folder = folder!.Children?.Find(c => string.Equals(c.Name, part, Names))) is null) return null;
        return folder;
    }

    /// <returns>null, wenn dieser Ordner nicht zur Analyse gehört.</returns>
    public (List<FileEntry> Entries, long Total, FileScan Scan)? Show(string path)
    {
        if (Find(path) is not { } folder) return null;
        var entries = FolderWalk.Read(path, _mounts) ?? throw new IOException("Der Ordner lässt sich nicht mehr lesen.");
        var sizes = (folder.Children ?? []).ToDictionary(c => c.Name, c => c.Size, StringComparer.Ordinal);
        var all = entries.Select(e => new FileEntry(e.Name, e.Dir, e.Dir ? sizes.GetValueOrDefault(e.Name) : e.Size, e.Modified == default ? null : e.Modified, e.Hidden, Mount: e.Mount))
            .OrderByDescending(e => e.Size).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rest = all.Skip(MaxEntries).ToList();
        return (all.Take(MaxEntries).ToList(), folder.Size, new FileScan(folder.Files, folder.Folders, folder.Unreadable, rest.Count, rest.Sum(e => e.Size), _at));
    }

    /// <summary>Größe eines Eintrags vor dem Löschen, für <see cref="Removed"/>.</summary>
    public long SizeOf(string path)
    {
        if (Directory.Exists(path)) return Find(path)?.Size ?? 0;
        try { return FolderWalk.Occupied(new FileInfo(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Zieht etwas Gelöschtes ab, damit dafür nicht das ganze Laufwerk neu zu lesen ist.</summary>
    public void Removed(string path, long size)
    {
        long files = 1, folders = 0, unreadable = 0;
        Folder? parent;
        if (Find(path) is { } folder)
        {
            if ((parent = folder.Parent) is null) return;
            (size, files, folders, unreadable) = (folder.Size, folder.Files, folder.Folders + 1, folder.Unreadable);
            parent.Children!.Remove(folder);
        }
        else parent = Path.GetDirectoryName(path) is { } dir ? Find(dir) : null;
        for (; parent is not null; parent = parent.Parent)
        {
            parent.Size = Math.Max(0, parent.Size - size);
            parent.Files = Math.Max(0, parent.Files - files);
            parent.Folders -= folders;
            parent.Unreadable -= unreadable;
        }
    }
}
