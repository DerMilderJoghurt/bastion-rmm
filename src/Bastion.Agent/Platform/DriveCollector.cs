using System.Management;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>Feste Laufwerke bzw. echte Dateisysteme mit Größe und freiem Platz.</summary>
public static class DriveCollector
{
    private static readonly HashSet<string> UnixFileSystems = new(StringComparer.OrdinalIgnoreCase)
    {
        "ext2", "ext3", "ext4", "xfs", "btrfs", "zfs", "f2fs", "jfs", "reiserfs", "apfs", "hfs", "hfsplus", "ntfs", "ntfs3", "exfat", "vfat", "fuseblk",
    };

    public static IReadOnlyList<DriveDto> Collect()
    {
        if (OperatingSystem.IsWindows())
        {
            // Speicherverwaltung zeigt auch Partitionen ohne Buchstaben und SSDs. Fehlt sie (ältere Systeme): DriveInfo.
            // Antwortet sie nur gerade nicht, fehlen in der einfachen Liste SSDs und Partitionen ohne Buchstaben.
            try
            {
                if (WindowsVolumes.Collect() is { } volumes) return volumes;
                Gaps.Note();
            }
            catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass) { }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { Gaps.Note(); }
        }
        var system = SystemRoot();
        var result = new List<DriveDto>();
        var seen = new HashSet<(long, long)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize < 512L * 1024 * 1024) continue;
                if (!OperatingSystem.IsWindows())
                {
                    if (!UnixFileSystems.Contains(d.DriveFormat)) continue;
                    // macOS: Systemvolumes unter /System/Volumes gehören zum Startvolume.
                    if (OperatingSystem.IsMacOS() && d.Name.StartsWith("/System/Volumes", StringComparison.Ordinal)) continue;
                    if (d.Name.StartsWith("/boot", StringComparison.Ordinal) || d.Name.StartsWith("/snap", StringComparison.Ordinal)) continue;
                    // Bind-Mounts desselben Dateisystems nur einmal zeigen.
                    if (!seen.Add((d.TotalSize, d.TotalFreeSpace / (64 * 1024 * 1024)))) continue;
                }
                result.Add(new DriveDto(
                    Name: d.Name.TrimEnd('\\') is { Length: > 0 } n ? n : d.Name,
                    // Unter Linux/macOS liefert .NET als Bezeichnung nur den Einhängepunkt.
                    Label: Safe(() => d.VolumeLabel) is { } label && label != d.Name ? label : null,
                    Format: Safe(() => d.DriveFormat),
                    TotalBytes: d.TotalSize,
                    FreeBytes: d.AvailableFreeSpace,
                    IsSystem: string.Equals(d.RootDirectory.FullName, system, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result.Take(32).ToList();
    }

    private static string SystemRoot()
        => OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\" : "/";

    private static string? Safe(Func<string> get)
    {
        try { var v = get(); return string.IsNullOrWhiteSpace(v) ? null : v; }
        catch (Exception) { return null; }
    }
}
