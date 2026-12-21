using System.Diagnostics;
using System.IO.Compression;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>Kopieren, Verschieben, Packen, Speicheranalyse und Eigenschaften für den Dateibrowser.</summary>
public static class FileOperations
{
    private static readonly EnumerationOptions Walk = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>Name ohne Pfad, auch bei Ordnern mit Schrägstrich am Ende.</summary>
    internal static string NameOf(string path)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("Ein Laufwerk lässt sich nicht kopieren oder verschieben.");
        return name;
    }

    /// <summary>Freier Name im Zielordner wie im Explorer: „Bericht - Kopie.txt“, „Bericht - Kopie (2).txt“.</summary>
    internal static string UniqueTarget(string dir, string name, bool isDir)
    {
        var candidate = Path.Combine(dir, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        var ext = isDir ? "" : Path.GetExtension(name);
        for (var i = 1; i < 10_000; i++)
        {
            candidate = Path.Combine(dir, $"{stem} - Kopie{(i > 1 ? $" ({i})" : "")}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new IOException("Kein freier Name im Zielordner.");
    }

    private static bool IsInside(string path, string dir)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var p = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
        var d = Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar;
        return p.StartsWith(d, comparison);
    }

    /// <summary>Kopiert oder verschiebt die Quellen in den Zielordner. Liefert die neuen Pfade.</summary>
    public static List<string> Transfer(IReadOnlyList<string> sources, string targetDir, bool move, bool overwrite, CancellationToken ct)
    {
        if (!Directory.Exists(targetDir)) throw new IOException("Zielordner nicht gefunden.");
        var result = new List<string>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            var isDir = Directory.Exists(source);
            if (!isDir && !File.Exists(source)) throw new IOException($"Nicht gefunden: {source}");
            var name = NameOf(source);
            if (isDir && IsInside(targetDir, source))
                throw new InvalidOperationException($"„{name}“ lässt sich nicht in sich selbst kopieren oder verschieben.");
            var sameDir = string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source)) ?? ""),
                Path.TrimEndingDirectorySeparator(targetDir), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            if (move && sameDir) { result.Add(source); continue; } // schon da
            var dest = overwrite && !sameDir ? Path.Combine(targetDir, name) : UniqueTarget(targetDir, name, isDir);

            if (move)
            {
                try
                {
                    if (isDir)
                    {
                        if (Directory.Exists(dest)) throw new IOException("Ziel existiert");
                        Directory.Move(source, dest);
                    }
                    else File.Move(source, dest, overwrite);
                }
                catch (IOException)
                {
                    // Anderes Laufwerk oder Ziel vorhanden: kopieren, dann Quelle löschen.
                    Copy(source, dest, isDir, overwrite, ct);
                    if (isDir) Directory.Delete(source, recursive: true); else File.Delete(source);
                }
            }
            else
            {
                Copy(source, dest, isDir, overwrite, ct);
            }
            result.Add(dest);
        }
        return result;
    }

    private static void Copy(string source, string dest, bool isDir, bool overwrite, CancellationToken ct)
    {
        if (!isDir)
        {
            File.Copy(source, dest, overwrite);
            return;
        }
        Directory.CreateDirectory(dest);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", Walk))
            Directory.CreateDirectory(Path.Combine(dest, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", Walk))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(file, Path.Combine(dest, Path.GetRelativePath(source, file)), overwrite);
        }
    }

    /// <summary>Packt die Quellen in ein ZIP (Ordner mit Inhalt). Nicht lesbare Dateien werden übersprungen.</summary>
    public static int WriteZip(IReadOnlyList<string> sources, Stream output, CancellationToken ct)
    {
        var skipped = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var source in sources)
        {
            var name = NameOf(source);
            if (File.Exists(source))
            {
                if (!AddFile(zip, source, name, ct)) skipped++;
                continue;
            }
            if (!Directory.Exists(source)) throw new IOException($"Nicht gefunden: {source}");
            var any = false;
            foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos("*", Walk))
            {
                ct.ThrowIfCancellationRequested();
                any = true;
                var rel = name + "/" + Path.GetRelativePath(source, entry.FullName).Replace('\\', '/');
                if (entry is DirectoryInfo)
                {
                    // Leere Ordner sollen erhalten bleiben.
                    if (!Directory.EnumerateFileSystemEntries(entry.FullName).Any()) zip.CreateEntry(rel + "/");
                }
                else if (!AddFile(zip, entry.FullName, rel, ct)) skipped++;
            }
            if (!any) zip.CreateEntry(name + "/");
        }
        return skipped;
    }

    private static bool AddFile(ZipArchive zip, string path, string entryName, CancellationToken ct)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            try { entry.LastWriteTime = File.GetLastWriteTime(path); } catch (ArgumentOutOfRangeException) { }
            using var stream = entry.Open();
            input.CopyTo(stream);
            ct.ThrowIfCancellationRequested();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Speicheranalyse: Größe jedes Eintrags im Ordner (Unterordner rekursiv), größte zuerst.</summary>
    public static (List<FileEntry> Entries, long Total, bool Incomplete) Usage(string dir, TimeSpan budget, CancellationToken ct)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists) throw new IOException("Ordner nicht gefunden.");
        var watch = Stopwatch.StartNew();
        var incomplete = false;
        var result = new List<FileEntry>();
        foreach (var e in info.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            ct.ThrowIfCancellationRequested();
            var hidden = (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || e.Name.StartsWith('.');
            if (e is FileInfo f)
            {
                result.Add(new FileEntry(f.Name, false, f.Length, f.LastWriteTimeUtc, hidden));
                continue;
            }
            long size = 0;
            if ((e.Attributes & FileAttributes.ReparsePoint) == 0 && !incomplete)
            {
                foreach (var file in ((DirectoryInfo)e).EnumerateFiles("*", Walk))
                {
                    try { size += file.Length; } catch (Exception) { }
                    if (watch.Elapsed > budget) { incomplete = true; break; }
                }
            }
            result.Add(new FileEntry(e.Name, true, size, e.LastWriteTimeUtc, hidden));
        }
        return (result.OrderByDescending(e => e.Size).ToList(), result.Sum(e => e.Size), incomplete);
    }

    public static FileProperties Properties(string path, TimeSpan budget, CancellationToken ct)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists) throw new IOException("Nicht gefunden.");
        long size = 0, files = 0, folders = 0;
        var incomplete = false;
        if (info is DirectoryInfo d)
        {
            var watch = Stopwatch.StartNew();
            foreach (var e in d.EnumerateFileSystemInfos("*", Walk))
            {
                ct.ThrowIfCancellationRequested();
                if (e is FileInfo f) { files++; try { size += f.Length; } catch (Exception) { } }
                else folders++;
                if (watch.Elapsed > budget) { incomplete = true; break; }
            }
        }
        else size = ((FileInfo)info).Length;

        static DateTimeOffset? Time(Func<DateTime> get) { try { return get(); } catch (Exception) { return null; } }
        return new FileProperties(info.FullName, info is DirectoryInfo, size, files, folders,
            Time(() => info.CreationTimeUtc), Time(() => info.LastWriteTimeUtc), Time(() => info.LastAccessTimeUtc),
            Attributes(info), Owner(info), incomplete);
    }

    private static string Attributes(FileSystemInfo info)
    {
        if (!OperatingSystem.IsWindows())
        {
            try { return info.UnixFileMode.ToString(); } catch (Exception) { return ""; }
        }
        var names = new List<string>();
        var a = info.Attributes;
        if (a.HasFlag(FileAttributes.ReadOnly)) names.Add("Schreibgeschützt");
        if (a.HasFlag(FileAttributes.Hidden)) names.Add("Versteckt");
        if (a.HasFlag(FileAttributes.System)) names.Add("System");
        if (a.HasFlag(FileAttributes.Archive)) names.Add("Archiv");
        if (a.HasFlag(FileAttributes.Compressed)) names.Add("Komprimiert");
        if (a.HasFlag(FileAttributes.Encrypted)) names.Add("Verschlüsselt");
        if (a.HasFlag(FileAttributes.ReparsePoint)) names.Add("Verknüpfung (Reparse-Punkt)");
        if (a.HasFlag(FileAttributes.Offline)) names.Add("Offline");
        return string.Join(", ", names);
    }

    private static string? Owner(FileSystemInfo info)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var security = info is DirectoryInfo d
                ? (System.Security.AccessControl.FileSystemSecurity)d.GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner)
                : ((FileInfo)info).GetAccessControl(System.Security.AccessControl.AccessControlSections.Owner);
            return security.GetOwner(typeof(System.Security.Principal.NTAccount))?.Value;
        }
        catch (Exception) { return null; }
    }
}
