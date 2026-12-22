using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Liest Zustand und Wiederherstellungsschlüssel der BitLocker-Laufwerke (ab 0.54.0). Nur lesen: Der Agent schaltet
/// BitLocker weder ein noch aus. Schlüssel gehen ausschließlich mit dem Inventar an den Server, nie ins Log oder ins Agent-Fenster.
/// </summary>
public static class BitLockerCollector
{
    private const uint NumericalPassword = 3;

    /// <summary>Null, wenn es BitLocker auf dem Gerät nicht gibt.</summary>
    public static IReadOnlyList<BitLockerVolumeDto>? Collect() => OperatingSystem.IsWindows() ? Volumes() : null;

    [SupportedOSPlatform("windows")]
    private static List<BitLockerVolumeDto>? Volumes()
    {
        var list = new List<BitLockerVolumeDto>();
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption"),
                new ObjectQuery("SELECT * FROM Win32_EncryptableVolume"));
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using var volume = (ManagementObject)o;
                if (volume["DriveLetter"] is not string { Length: 2 } drive) continue;
                var status = Convert.ToUInt32(volume["ProtectionStatus"] ?? 2u);
                // 2 = unbekannt, das Laufwerk ist gesperrt. Dann gibt Windows auch keine Schlüssel heraus.
                list.Add(new BitLockerVolumeDto(drive, LabelOf(drive), status switch { 0 => false, 1 => true, _ => null }, MethodName(Method(volume)), Keys(volume)));
                if (list.Count == 32) break;
            }
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass) { return null; }
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static int? Method(ManagementObject volume)
    {
        using var r = volume.InvokeMethod("GetEncryptionMethod", null, null);
        return Convert.ToUInt32(r["ReturnValue"]) == 0 ? unchecked((int)Convert.ToUInt32(r["EncryptionMethod"])) : null;
    }

    [SupportedOSPlatform("windows")]
    private static List<RecoveryKeyDto> Keys(ManagementObject volume)
    {
        var keys = new List<RecoveryKeyDto>();
        using var args = volume.GetMethodParameters("GetKeyProtectors");
        args["KeyProtectorType"] = NumericalPassword;
        using var found = volume.InvokeMethod("GetKeyProtectors", args, null);
        if (Convert.ToUInt32(found["ReturnValue"]) != 0 || found["VolumeKeyProtectorID"] is not string[] ids) return keys;
        foreach (var id in ids.Take(8))
        {
            using var one = volume.GetMethodParameters("GetKeyProtectorNumericalPassword");
            one["VolumeKeyProtectorID"] = id;
            using var r = volume.InvokeMethod("GetKeyProtectorNumericalPassword", one, null);
            if (Convert.ToUInt32(r["ReturnValue"]) == 0 && r["NumericalPassword"] is string key && RecoveryKeyDto.IsValid(id.Trim('{', '}'), key))
                keys.Add(new RecoveryKeyDto(id.Trim('{', '}').ToUpperInvariant(), key));
        }
        return keys;
    }

    private static string? LabelOf(string drive)
    {
        try { return new DriveInfo(drive).VolumeLabel is { Length: > 0 } label ? label : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static string? MethodName(int? method) => method switch
    {
        null => null, 0 => "", 1 => "AES 128 mit Diffuser", 2 => "AES 256 mit Diffuser", 3 => "AES 128", 4 => "AES 256",
        5 => "Hardware", 6 => "XTS-AES 128", 7 => "XTS-AES 256", _ => null,
    };
}
