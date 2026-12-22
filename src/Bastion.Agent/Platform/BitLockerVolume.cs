using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>Art eines Schlüsselschutzes, Werte wie in Win32_EncryptableVolume.</summary>
internal enum ProtectorType : uint { Any = 0, Tpm = 1, ExternalKey = 2, RecoveryKey = 3, TpmPin = 4, TpmStartupKey = 5, TpmPinStartupKey = 6 }

/// <summary>Ein Laufwerk, wie Windows es BitLocker anbietet. Von den Regeln in BitLockerControl getrennt, damit sich diese ohne Windows prüfen lassen.</summary>
internal interface IBitLockerVolume
{
    string Drive { get; }
    string? Label { get; }
    /// <summary>0 = Systemlaufwerk, 1 = festes Datenlaufwerk, 2 = Wechseldatenträger.</summary>
    uint Kind { get; }
    /// <summary>0 = aus, 1 = an, 2 = gesperrt.</summary>
    uint Protection();
    /// <summary>0 = entschlüsselt, 1 = verschlüsselt, 2 = verschlüsselt gerade, 3 = entschlüsselt gerade, 4 und 5 = dabei angehalten.</summary>
    (uint Status, int Percent) Conversion();
    int? Method();
    IReadOnlyList<string> Protectors(ProtectorType type);
    string? RecoveryKey(string protectorId);
    string AddRecoveryKey();
    string AddTpm();
    string AddExternalKey();
    void DeleteProtector(string protectorId);
    bool AutoUnlockEnabled();
    void EnableAutoUnlock(string protectorId);
    /// <summary>Nur Systemlaufwerk: Es bewahrt Entsperrschlüssel von Datenlaufwerken auf.</summary>
    bool StoresUnlockKeys();
    void ClearUnlockKeys();
    void Encrypt(bool usedSpaceOnly);
    void EncryptAfterHardwareTest(bool usedSpaceOnly);
    void ResumeConversion();
    void Decrypt();
    /// <param name="restarts">Nur beim Systemlaufwerk: 0 = bis zum Fortsetzen.</param>
    void Suspend(int restarts);
    void Resume();
    int? RestartsLeft();
    /// <summary>0 = nichts offen, 1 = fehlgeschlagen, 2 = läuft beim nächsten Neustart.</summary>
    uint HardwareTest();
}

/// <summary>Von Windows abgelehnt. Die Meldung ist für den Techniker, enthält also nie einen Schlüssel.</summary>
internal sealed class BitLockerException(uint code) : Exception(Text(code))
{
    public uint Code { get; } = code;

    internal static string Text(uint code) => code switch
    {
        0x80310000 => "Das Laufwerk ist gesperrt.",
        0x80284008 or 0x8028400F => "Windows findet keinen nutzbaren TPM-Chip.",
        0x80310018 => "Der TPM-Chip ist noch nicht eingerichtet. Prüfe ihn auf dem Gerät mit tpm.msc.",
        0x8031001E => "Die Clustergröße des Laufwerks passt nicht zu BitLocker.",
        0x80310020 => "Das Systemlaufwerk ist nicht durch BitLocker geschützt.",
        0x80310023 => "Der TPM-Chip kann nur das Laufwerk schützen, von dem Windows gerade läuft.",
        0x80310028 => "Das geht nur beim Systemlaufwerk.",
        0x80310029 => "Auf dem Systemlaufwerk liegen Schlüssel, mit denen Datenlaufwerke automatisch entsperrt werden.",
        0x8031002C => "Eine Gruppenrichtlinie verlangt ein Kennwort zur Wiederherstellung.",
        0x8031002D => "Das Laufwerk wurde schon mit einem anderen Verfahren teilweise verschlüsselt.",
        0x8031002E => "Dem Laufwerk fehlt ein Schlüsselschutz.",
        0x80310031 => "Diesen Schlüsselschutz gibt es schon.",
        0x80310039 => "Das Laufwerk ist nicht vollständig entschlüsselt.",
        _ => $"{new System.ComponentModel.Win32Exception(unchecked((int)code)).Message.TrimEnd('.')} (0x{code:X8}).",
    };
}

/// <summary>Spricht mit Windows über WMI (Win32_EncryptableVolume).</summary>
[SupportedOSPlatform("windows")]
internal sealed class WmiBitLockerVolume(ManagementObject volume, string drive) : IBitLockerVolume, IDisposable
{
    private const uint UsedSpaceOnly = 1;

    /// <summary>Null, wenn Windows die Schnittstelle nicht hat, auf Servern also meist das Feature.</summary>
    public static List<WmiBitLockerVolume>? All()
    {
        var list = new List<WmiBitLockerVolume>();
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption"),
                new ObjectQuery("SELECT * FROM Win32_EncryptableVolume"));
            using var results = searcher.Get();
            foreach (var o in results)
            {
                var found = (ManagementObject)o;
                if (list.Count < 32 && found["DriveLetter"] is string { Length: 2 } letter) list.Add(new WmiBitLockerVolume(found, letter));
                else found.Dispose();
            }
            return list;
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
        {
            list.ForEach(v => v.Dispose());
            return null;
        }
    }

    public string Drive => drive;
    public string? Label => BitLockerCollector.LabelOf(drive);
    // Ohne Angabe wie ein Wechseldatenträger behandeln: Dann fasst Bastion das Laufwerk nicht an.
    public uint Kind => volume["VolumeType"] is { } type ? Convert.ToUInt32(type) : 2;

    public uint Protection() => Number(Call("GetProtectionStatus"), "ProtectionStatus");

    public (uint Status, int Percent) Conversion()
    {
        var r = Call("GetConversionStatus");
        return (Number(r, "ConversionStatus"), (int)Math.Min(100, Number(r, "EncryptionPercentage")));
    }

    public int? Method()
    {
        var (code, r) = Invoke("GetEncryptionMethod");
        return code == 0 ? unchecked((int)Number(r, "EncryptionMethod")) : null;
    }

    public IReadOnlyList<string> Protectors(ProtectorType type)
        => Call("GetKeyProtectors", ("KeyProtectorType", (uint)type))["VolumeKeyProtectorID"] as string[] ?? [];

    public string? RecoveryKey(string protectorId)
    {
        var (code, r) = Invoke("GetKeyProtectorNumericalPassword", ("VolumeKeyProtectorID", protectorId));
        return code == 0 ? r["NumericalPassword"] as string : null;
    }

    public string AddRecoveryKey() => Added(Call("ProtectKeyWithNumericalPassword"));
    public string AddTpm() => Added(Call("ProtectKeyWithTPM"));
    public string AddExternalKey() => Added(Call("ProtectKeyWithExternalKey"));
    public void DeleteProtector(string protectorId) => Call("DeleteKeyProtector", ("VolumeKeyProtectorID", protectorId));

    public bool AutoUnlockEnabled()
    {
        var (code, r) = Invoke("IsAutoUnlockEnabled");
        return code == 0 && r["IsAutoUnlockEnabled"] is true;
    }

    public void EnableAutoUnlock(string protectorId) => Call("EnableAutoUnlock", ("VolumeKeyProtectorID", protectorId));

    public bool StoresUnlockKeys()
    {
        var (code, r) = Invoke("IsAutoUnlockKeyStored");
        return code == 0 && r["IsAutoUnlockKeyStored"] is true;
    }

    public void ClearUnlockKeys() => Call("ClearAllAutoUnlockKeys");

    // Verfahren 0: was Windows oder die Gruppenrichtlinie vorgibt.
    public void Encrypt(bool usedSpaceOnly) => Call("Encrypt", ("EncryptionMethod", 0u), ("EncryptionFlags", usedSpaceOnly ? UsedSpaceOnly : 0u));
    public void EncryptAfterHardwareTest(bool usedSpaceOnly) => Call("EncryptAfterHardwareTest", ("EncryptionMethod", 0u), ("EncryptionFlags", usedSpaceOnly ? UsedSpaceOnly : 0u));
    public void ResumeConversion() => Call("ResumeConversion");
    public void Decrypt() => Call("Decrypt");

    // Die Zahl der Neustarts kennt Windows nur beim Systemlaufwerk.
    public void Suspend(int restarts)
    {
        if (Kind == 0) Call("DisableKeyProtectors", ("DisableCount", (uint)restarts));
        else Call("DisableKeyProtectors");
    }

    public void Resume() => Call("EnableKeyProtectors");

    public int? RestartsLeft()
    {
        var (code, r) = Invoke("GetSuspendCount");
        return code == 0 ? (int)Number(r, "SuspendCount") : null;
    }

    public uint HardwareTest()
    {
        var (code, r) = Invoke("GetHardwareTestStatus");
        return code == 0 ? Number(r, "TestStatus") : 0;
    }

    public void Dispose() => volume.Dispose();

    private ManagementBaseObject Call(string method, params (string Name, object Value)[] args)
    {
        var (code, result) = Invoke(method, args);
        return code == 0 ? result : throw new BitLockerException(code);
    }

    private (uint Code, ManagementBaseObject Result) Invoke(string method, params (string Name, object Value)[] args)
    {
        // Auch ohne Werte mitgeben: Bei manchen Methoden sind alle Angaben freiwillig. Null, wenn die Methode keine kennt.
        using var input = volume.GetMethodParameters(method);
        foreach (var (name, value) in args) input![name] = value;
        var result = volume.InvokeMethod(method, input, null);
        return (Convert.ToUInt32(result["ReturnValue"]), result);
    }

    private static uint Number(ManagementBaseObject result, string name) => Convert.ToUInt32(result[name] ?? 0u);
    private static string Added(ManagementBaseObject result) => (string)result["VolumeKeyProtectorID"];
}
