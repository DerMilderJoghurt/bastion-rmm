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

    public static FileProperties Properties(string path, TimeSpan budget, CancellationToken ct, bool computeSize = true)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists) throw new IOException("Nicht gefunden.");
        long size = 0, files = 0, folders = 0;
        var incomplete = false;
        if (info is DirectoryInfo d && computeSize)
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
        else if (info is FileInfo fi) size = fi.Length;

        static DateTimeOffset? Time(Func<DateTime> get) { try { return get(); } catch (Exception) { return null; } }
        var unix = OperatingSystem.IsWindows() ? null : UnixOwner(info.FullName);
        var readOnly = OperatingSystem.IsWindows() ? info.Attributes.HasFlag(FileAttributes.ReadOnly) : UnixReadOnly(info);
        return new FileProperties(info.FullName, info is DirectoryInfo, size, files, folders,
            Time(() => info.CreationTimeUtc), Time(() => info.LastWriteTimeUtc), Time(() => info.LastAccessTimeUtc),
            Attributes(info), OperatingSystem.IsWindows() ? Owner(info) : unix?.Owner, incomplete,
            SizeKnown: info is FileInfo || computeSize, ReadOnly: readOnly,
            Hidden: OperatingSystem.IsWindows() ? info.Attributes.HasFlag(FileAttributes.Hidden) : info.Name.StartsWith('.'),
            Group: unix?.Group, Mode: OperatingSystem.IsWindows() ? null : ModeText(info),
            Access: OperatingSystem.IsWindows() ? WindowsAccess(info) : UnixAccess(info, unix),
            CanHide: OperatingSystem.IsWindows());
    }

    /// <summary>Schreibgeschützt und Versteckt setzen. Unter Linux/macOS: Schreibrechte entziehen bzw. dem Besitzer zurückgeben.</summary>
    public static void SetAttributes(string path, bool? readOnly, bool? hidden)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        if (!info.Exists) throw new IOException("Nicht gefunden.");
        if (OperatingSystem.IsWindows())
        {
            var a = info.Attributes;
            if (readOnly is { } ro) a = ro ? a | FileAttributes.ReadOnly : a & ~FileAttributes.ReadOnly;
            if (hidden is { } h) a = h ? a | FileAttributes.Hidden : a & ~FileAttributes.Hidden;
            info.Attributes = a;
            return;
        }
        if (readOnly is { } r)
        {
            const UnixFileMode write = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
            info.UnixFileMode = r ? info.UnixFileMode & ~write : info.UnixFileMode | UnixFileMode.UserWrite;
        }
        if (hidden is not null && hidden != info.Name.StartsWith('.'))
            throw new NotSupportedException("Versteckt heißt unter Linux und macOS: Name beginnt mit einem Punkt. Bitte umbenennen.");
    }

    private static bool UnixReadOnly(FileSystemInfo info)
    {
        try { return (info.UnixFileMode & (UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0; }
        catch (Exception) { return false; }
    }

    /// <summary>"rwxr-xr-x (755)" aus den Unix-Rechten.</summary>
    internal static string? ModeText(FileSystemInfo info)
    {
        try { return ModeText(info.UnixFileMode); } catch (Exception) { return null; }
    }

    internal static string ModeText(UnixFileMode m)
    {
        static string Triple(bool r, bool w, bool x) => $"{(r ? 'r' : '-')}{(w ? 'w' : '-')}{(x ? 'x' : '-')}";
        var text = Triple(m.HasFlag(UnixFileMode.UserRead), m.HasFlag(UnixFileMode.UserWrite), m.HasFlag(UnixFileMode.UserExecute))
                   + Triple(m.HasFlag(UnixFileMode.GroupRead), m.HasFlag(UnixFileMode.GroupWrite), m.HasFlag(UnixFileMode.GroupExecute))
                   + Triple(m.HasFlag(UnixFileMode.OtherRead), m.HasFlag(UnixFileMode.OtherWrite), m.HasFlag(UnixFileMode.OtherExecute));
        return $"{text} ({Convert.ToString((int)m & 0x1FF, 8)})";
    }

    /// <summary>"Lesen, Schreiben, Ausführen" aus "rwx".</summary>
    internal static string RightsText(string rwx, bool dir)
    {
        var parts = new List<string>();
        if (rwx.Length > 0 && rwx[0] == 'r') parts.Add(dir ? "Auflisten" : "Lesen");
        if (rwx.Length > 1 && rwx[1] == 'w') parts.Add("Schreiben");
        if (rwx.Length > 2 && rwx[2] is 'x' or 's' or 't') parts.Add(dir ? "Öffnen" : "Ausführen");
        return parts.Count == 0 ? "Keine" : string.Join(", ", parts);
    }

    private static (string? Owner, string? Group)? UnixOwner(string path)
    {
        var output = Run("stat", OperatingSystem.IsMacOS() ? ["-f", "%Su:%Sg", path] : ["-c", "%U:%G", path]);
        if (output is null) return null;
        var p = output.Trim().Split(':', 2);
        return p.Length == 2 ? (p[0], p[1]) : null;
    }

    private static IReadOnlyList<FileAccessEntry>? UnixAccess(FileSystemInfo info, (string? Owner, string? Group)? owner)
    {
        var dir = info is DirectoryInfo;
        // POSIX-ACL, wenn getfacl da ist und mehr als die drei Grundeinträge liefert.
        if (OperatingSystem.IsLinux() && Run("getfacl", ["-cp", info.FullName]) is { } acl)
        {
            var parsed = ParseGetfacl(acl, owner?.Owner, owner?.Group, dir);
            if (parsed.Count > 0) return parsed;
        }
        UnixFileMode m;
        try { m = info.UnixFileMode; } catch (Exception) { return null; }
        var t = ModeText(m);
        return
        [
            new($"Besitzer: {owner?.Owner ?? "?"}", RightsText(t[..3], dir), true),
            new($"Gruppe: {owner?.Group ?? "?"}", RightsText(t[3..6], dir), true),
            new("Andere", RightsText(t[6..9], dir), true),
        ];
    }

    /// <summary>Ausgabe von <c>getfacl -cp</c>: user::rwx, user:name:r-x, group::r-x, mask::rwx, other::r--, default:… (vererbt).</summary>
    internal static List<FileAccessEntry> ParseGetfacl(string text, string? owner, string? group, bool dir)
    {
        var list = new List<FileAccessEntry>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var inherited = line.StartsWith("default:", StringComparison.Ordinal);
            if (inherited) line = line["default:".Length..];
            var p = line.Split(':');
            if (p.Length < 3) continue;
            var rights = RightsText(p[2], dir);
            var account = (p[0], p[1]) switch
            {
                ("user", "") => $"Besitzer: {owner ?? "?"}",
                ("user", var u) => $"Benutzer: {u}",
                ("group", "") => $"Gruppe: {group ?? "?"}",
                ("group", var g) => $"Gruppe: {g}",
                ("mask", _) => "Maske (Obergrenze)",
                ("other", _) => "Andere",
                _ => null,
            };
            if (account is null) continue;
            list.Add(new FileAccessEntry(inherited ? account + " (Standard für neue Einträge)" : account, rights, true, inherited));
        }
        return list.Count > 3 || list.Any(e => e.Inherited) ? list : list.Count == 3 ? list : [];
    }

    private static IReadOnlyList<FileAccessEntry>? WindowsAccess(FileSystemInfo info)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            System.Security.AccessControl.FileSystemSecurity security = info is DirectoryInfo d
                ? d.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access)
                : ((FileInfo)info).GetAccessControl(System.Security.AccessControl.AccessControlSections.Access);
            var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
            var list = new List<FileAccessEntry>();
            foreach (System.Security.AccessControl.FileSystemAccessRule rule in rules)
            {
                string account;
                try { account = rule.IdentityReference.Translate(typeof(System.Security.Principal.NTAccount)).Value; }
                catch (Exception) { account = rule.IdentityReference.Value; }
                list.Add(new FileAccessEntry(account, WindowsRights(rule.FileSystemRights),
                    rule.AccessControlType == System.Security.AccessControl.AccessControlType.Allow, rule.IsInherited));
            }
            return list.Take(64).ToList();
        }
        catch (Exception) { return null; }
    }

    /// <summary>Gängige Kombinationen lesbar, sonst die Flag-Namen.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static string WindowsRights(System.Security.AccessControl.FileSystemRights r)
    {
        const System.Security.AccessControl.FileSystemRights sync = System.Security.AccessControl.FileSystemRights.Synchronize;
        return (r & ~sync) switch
        {
            System.Security.AccessControl.FileSystemRights.FullControl & ~sync => "Vollzugriff",
            System.Security.AccessControl.FileSystemRights.Modify & ~sync => "Ändern",
            System.Security.AccessControl.FileSystemRights.ReadAndExecute & ~sync => "Lesen, Ausführen",
            System.Security.AccessControl.FileSystemRights.Read & ~sync => "Lesen",
            System.Security.AccessControl.FileSystemRights.Write & ~sync => "Schreiben",
            (System.Security.AccessControl.FileSystemRights.ReadAndExecute | System.Security.AccessControl.FileSystemRights.Write) & ~sync => "Lesen, Ausführen, Schreiben",
            _ when (int)r == unchecked((int)0x10000000) => "Vollzugriff (nur Unterobjekte)",
            _ when (int)r == unchecked((int)0xA0000000) => "Lesen, Ausführen (nur Unterobjekte)",
            _ when (int)r == unchecked((int)0xE0010000) => "Ändern (nur Unterobjekte)",
            _ => r.ToString(),
        };
    }

    private static string? Run(string file, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (Exception) { } return null; }
            return p.ExitCode == 0 ? output : null;
        }
        catch (Exception) { return null; }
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
