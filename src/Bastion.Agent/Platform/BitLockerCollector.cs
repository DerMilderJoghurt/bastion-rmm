using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Liest Zustand und Wiederherstellungsschlüssel der BitLocker-Laufwerke (ab 0.54.0). Nur lesen, gesteuert wird in
/// Actions/BitLockerControl. Schlüssel gehen ausschließlich an den Server, nie ins Log oder ins Agent-Fenster.
/// </summary>
public static class BitLockerCollector
{
    /// <summary>Ohne Laufwerke steht dabei, woran es liegt. Nur unter Windows, sonst beides null.</summary>
    /// <param name="failed">Bekommt den Fehler, wenn Windows die Abfrage abgelehnt hat.</param>
    public static (IReadOnlyList<BitLockerVolumeDto>? Volumes, BitLockerIssueDto? Issue) Collect(Action<Exception>? failed = null)
    {
        if (!OperatingSystem.IsWindows()) return (null, null);
        try { return Volumes() is { } volumes ? (volumes, null) : (null, new(IsServer() ? BitLockerIssueDto.Feature : BitLockerIssueDto.Unavailable)); }
        catch (Exception ex) when (ex is ManagementException or BitLockerException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            failed?.Invoke(ex);
            return (null, new(BitLockerIssueDto.Error, Gaps.Reason(ex)));
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsServer() => Actions.BitLockerActions.Edition().Server;

    [SupportedOSPlatform("windows")]
    private static List<BitLockerVolumeDto>? Volumes()
    {
        var volumes = WmiBitLockerVolume.All();
        try { return volumes?.Select(Read).ToList(); }
        finally { volumes?.ForEach(v => v.Dispose()); }
    }

    internal static BitLockerVolumeDto Read(IBitLockerVolume volume)
    {
        // 2 = unbekannt, das Laufwerk ist gesperrt. Dann gibt Windows auch keine Schlüssel heraus.
        bool? on = Try(volume.Protection, 2u) switch { 0 => false, 1 => true, _ => null };
        return new BitLockerVolumeDto(volume.Drive, volume.Label, on, MethodName(Try(volume.Method, null)), Try(() => Keys(volume), []), Try(() => StateOf(volume), null));
    }

    /// <summary>Siehe <see cref="BitLockerStates"/>.</summary>
    internal static string StateOf(IBitLockerVolume volume)
    {
        var protection = volume.Protection();
        if (protection is not (0 or 1)) return BitLockerStates.Locked;
        return volume.Conversion().Status switch
        {
            0 => volume.Kind == 0 && volume.HardwareTest() == 2 ? BitLockerStates.TestPending : BitLockerStates.Off,
            2 => BitLockerStates.Encrypting,
            3 => BitLockerStates.Decrypting,
            4 => BitLockerStates.EncryptPaused,
            5 => BitLockerStates.DecryptPaused,
            _ when protection == 1 => BitLockerStates.On,
            // Neuere PCs kommen verschlüsselt, aber ohne Schlüsselschutz. Ein Wiederherstellungsschlüssel allein zählt nicht:
            // Damit den Schutz einzuschalten hieße, dass ihn jemand bei jedem Start eintippen muss.
            _ => volume.Protectors(ProtectorType.Any).Count > volume.Protectors(ProtectorType.RecoveryKey).Count ? BitLockerStates.Suspended : BitLockerStates.Waiting,
        };
    }

    internal static List<RecoveryKeyDto> Keys(IBitLockerVolume volume)
    {
        var keys = new List<RecoveryKeyDto>();
        foreach (var id in volume.Protectors(ProtectorType.RecoveryKey).Take(8))
            if (volume.RecoveryKey(id) is { } key && RecoveryKeyDto.IsValid(KeyId(id), key)) keys.Add(new RecoveryKeyDto(KeyId(id), key));
        return keys;
    }

    /// <summary>Kennung ohne Klammern und in Großbuchstaben, so wie sie auch der Startbildschirm zeigt.</summary>
    internal static string KeyId(string protectorId) => protectorId.Trim('{', '}').ToUpperInvariant();

    private static T Try<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex) when (ex is BitLockerException or ManagementException) { return fallback; }
    }

    internal static string? LabelOf(string drive)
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
