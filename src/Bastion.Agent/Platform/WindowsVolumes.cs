using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Volumes über die Speicherverwaltung von Windows (MSFT_Partition/MSFT_Volume/MSFT_PhysicalDisk): auch Partitionen
/// ohne Laufwerksbuchstaben (EFI, Wiederherstellung) und ob das Volume auf einer SSD liegt.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsVolumes
{
    private const string EfiGpt = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
    private const string RecoveryGpt = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";

    public static IReadOnlyList<DriveDto>? Collect()
    {
        var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
        scope.Connect();
        var ssdDisks = new HashSet<uint>();
        foreach (var disk in Query(scope, "SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk"))
            if (Convert.ToUInt16(disk["MediaType"] ?? 0) == 4 && uint.TryParse(disk["DeviceId"] as string, out var n)) ssdDisks.Add(n);

        // Volume-Pfad (\\?\Volume{…}\) → Partition
        var partitions = new Dictionary<string, (uint Disk, string? Gpt, int Mbr, bool System, bool Boot)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Query(scope, "SELECT DiskNumber, AccessPaths, GptType, MbrType, IsSystem, IsBoot FROM MSFT_Partition"))
        {
            if (p["AccessPaths"] is not string[] paths) continue;
            var info = (Convert.ToUInt32(p["DiskNumber"] ?? 0u), (p["GptType"] as string)?.ToLowerInvariant(), Convert.ToInt32(p["MbrType"] ?? 0),
                p["IsSystem"] is true, p["IsBoot"] is true);
            foreach (var path in paths.Where(x => x.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase))) partitions[path] = info;
        }

        var systemLetter = char.ToUpperInvariant(Environment.SystemDirectory[0]);
        var result = new List<DriveDto>();
        foreach (var v in Query(scope, "SELECT Path, DriveLetter, DriveType, FileSystem, FileSystemLabel, Size, SizeRemaining FROM MSFT_Volume"))
        {
            // DriveType 3 = fest. Wechseldatenträger und CD-Laufwerke bleiben draußen.
            if (Convert.ToUInt32(v["DriveType"] ?? 0u) != 3) continue;
            var letter = v["DriveLetter"] is char c && c != '\0' ? char.ToUpperInvariant(c) : (char?)null;
            var size = Convert.ToInt64(v["Size"] ?? 0L);
            var free = Convert.ToInt64(v["SizeRemaining"] ?? 0L);
            var label = Clean(v["FileSystemLabel"] as string);
            var format = Clean(v["FileSystem"] as string);
            partitions.TryGetValue(v["Path"] as string ?? "", out var part);
            var kind = letter is not null ? null
                : part.Gpt == EfiGpt || part.Mbr == 0xEF || (part.System && format is "FAT32" or "FAT") ? "efi"
                : part.Gpt == RecoveryGpt || part.Mbr == 0x27 ? "recovery"
                : "volume";
            result.Add(new DriveDto(
                Name: letter is { } l ? $"{l}:" : "",
                Label: label,
                Format: format,
                TotalBytes: size,
                FreeBytes: free,
                IsSystem: letter == systemLetter || kind is "efi" or "recovery" || part.System,
                Ssd: ssdDisks.Contains(part.Disk) && partitions.ContainsKey(v["Path"] as string ?? ""),
                Kind: kind));
        }
        if (result.Count == 0) return null;
        // Laufwerke mit Buchstaben zuerst (C:, D:, …), dann die übrigen Partitionen.
        return result.OrderBy(d => d.Name.Length == 0).ThenBy(d => d.Name).ThenBy(d => d.Kind).Take(32).ToList();
    }

    private static IEnumerable<ManagementBaseObject> Query(ManagementScope scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql));
        using var results = searcher.Get();
        foreach (var o in results) yield return o;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
