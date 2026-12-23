using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Bastion.Agent.Channels;

/// <summary>Ein Eintrag beim Durchlaufen. Size ist der belegte Platz, bei Ordnern 0.</summary>
internal readonly record struct WalkEntry(string Name, bool Dir, bool Descend, bool Mount, long Size, DateTimeOffset Modified, bool Hidden);

/// <summary>
/// Liest Ordner für Speicheranalyse und Suche. Verknüpfungen folgt es nie, und es bleibt auf dem Laufwerk, auf dem es
/// anfängt: Unter „/“ zählen damit weder /proc noch eingehängte Platten oder Netzlaufwerke mit.
/// </summary>
internal static class FolderWalk
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;
    private const long SparseCheck = 16 * 1024 * 1024;
    private static readonly EnumerationOptions Options = new() { IgnoreInaccessible = false, AttributesToSkip = 0 };

    /// <summary>Eingehängte Laufwerke. Unter Windows leer, dort sind sie Verknüpfungen.</summary>
    public static HashSet<string> Mounts()
        => OperatingSystem.IsWindows() ? [] : DriveInfo.GetDrives().Select(d => Path.TrimEndingDirectorySeparator(d.Name)).ToHashSet(StringComparer.Ordinal);

    /// <returns>null, wenn sich der Ordner nicht lesen lässt.</returns>
    public static List<WalkEntry>? Read(string dir, HashSet<string> mounts)
    {
        try { return new FileSystemEnumerable<WalkEntry>(dir, (ref FileSystemEntry e) => Map(ref e, mounts), Options).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static WalkEntry Map(ref FileSystemEntry e, HashSet<string> mounts)
    {
        var name = e.FileName.ToString();
        var dir = e.IsDirectory;
        // Vor allem anderen: Schon die Frage nach den Attributen kann bei einem toten Netzlaufwerk hängen.
        if (dir && mounts.Count > 0 && mounts.Contains(e.ToFullPath())) return new(name, true, false, true, 0, default, name.StartsWith('.'));
        try
        {
            var attributes = e.Attributes;
            var hidden = (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 || name.StartsWith('.');
            if (dir) return new(name, true, !IsLink(e.ToFullPath(), attributes), false, 0, e.LastWriteTimeUtc, hidden);
            return new(name, false, false, false, Occupied(ref e, attributes), e.LastWriteTimeUtc, hidden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(name, dir, false, false, 0, default, false); } // gerade gelöscht
    }

    /// <summary>Unter Windows sind auch Ordner von OneDrive „Reparse Points“, aber keine Verknüpfungen.</summary>
    private static bool IsLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
        if (!OperatingSystem.IsWindows()) return true;
        try { return new DirectoryInfo(path).LinkTarget is not null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private static long Occupied(ref FileSystemEntry e, FileAttributes attributes)
    {
        if (OperatingSystem.IsWindows())
        {
            const FileAttributes special = FileAttributes.SparseFile | FileAttributes.Compressed | FileAttributes.Offline | FileAttributes.ReparsePoint | RecallOnOpen | RecallOnDataAccess;
            return (attributes & special) == 0 ? e.Length : OnDisk(e.ToFullPath()) ?? e.Length;
        }
        if ((attributes & FileAttributes.ReparsePoint) != 0) return 0;
        var length = e.Length;
        return length < SparseCheck || !OperatingSystem.IsLinux() ? length : Math.Min(length, BlocksOf(e.ToFullPath()) ?? length);
    }

    /// <summary>Belegter Platz einer einzelnen Datei, wie ihn die Speicheranalyse zählt.</summary>
    public static long Occupied(FileInfo file)
    {
        if (!OperatingSystem.IsWindows()) return file.LinkTarget is not null ? 0 : OperatingSystem.IsLinux() && file.Length >= SparseCheck ? Math.Min(file.Length, BlocksOf(file.FullName) ?? file.Length) : file.Length;
        return OnDisk(file.FullName) is { } size ? Math.Min(size, file.Length) : file.Length;
    }

    /// <summary>Nur in der Cloud liegende, komprimierte und lückenhafte Dateien belegen weniger, als ihre Größe sagt.</summary>
    [SupportedOSPlatform("windows")]
    private static long? OnDisk(string path)
    {
        var low = GetCompressedFileSizeW(path.Length >= 260 ? @"\\?\" + path : path, out var high);
        return low == uint.MaxValue && Marshal.GetLastPInvokeError() != 0 ? null : ((long)high << 32) | low;
    }

    /// <summary>Wirklich belegter Platz unter Linux, etwa bei Abbildern virtueller Festplatten.</summary>
    [SupportedOSPlatform("linux")]
    private static long? BlocksOf(string path)
    {
        const int here = -100, noFollow = 0x100, wantBlocks = 0x400, blocksAt = 48;
        var buffer = new byte[256];
        try { return statx(here, path, noFollow, wantBlocks, buffer) == 0 ? BitConverter.ToInt64(buffer, blocksAt) * 512 : null; }
        catch (EntryPointNotFoundException) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetCompressedFileSizeW(string path, out uint high);
    [DllImport("libc", SetLastError = true)] private static extern int statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, byte[] buffer);
}
