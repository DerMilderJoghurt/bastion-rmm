using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bastion.Agent.Platform.Inventory;

/// <summary>
/// Ob das Gerät die Voraussetzungen von Windows 11 erfüllt (ab 0.79.0), nach https://www.microsoft.com/windows/windows-11-specifications.
/// Welche Prozessoren gehen, folgt aus Familie, Modell und Stepping, wie in Microsofts eigener Bereitschaftsprüfung. Die Grafik prüft auch die nicht.
/// </summary>
internal static partial class Windows11
{
    /// <summary>null = ließ sich nicht feststellen.</summary>
    /// <param name="Identifier">„Intel64 Family 6 Model 158 Stepping 10“.</param>
    /// <param name="Field1">„Platform Specific Field 1“, entscheidet bei zwei Baureihen von Intel.</param>
    /// <param name="ArmFeatures">Register „CP 4030“ bei ARM.</param>
    /// <param name="Tpm">Version des TPM, leer = keiner gefunden.</param>
    /// <param name="Disk">Größe der Systempartition, so rechnet auch Microsoft.</param>
    internal sealed record Facts(int Build, bool Is64Bit, string? Cpu, string? Vendor, string? Identifier, int? Field1, long? ArmFeatures, int? Threads, long? Mhz, long? Memory, long? Disk, string? Tpm, bool? Uefi, string? Model = null);

    private const long Gb = 1L << 30;

    internal static AreaRow Row(Facts f)
    {
        // Hart: Das Gerät selbst reicht nicht. Weich: Meist genügt eine Einstellung im BIOS.
        List<string> hard = [], soft = [], open = [];
        void Check(bool? ok, List<string> list, string reason, string unknown) { if (ok == false) list.Add(reason); else if (ok is null) open.Add(unknown); }
        Check(Supported(f), hard, "Prozessor steht nicht auf der Liste von Microsoft", "Prozessor nicht erkannt");
        Check(f.Is64Bit, hard, "Prozessor nur mit 32 Bit", "");
        Check(f.Threads is { } t ? t >= 2 : null, hard, "Nur ein Prozessorkern, nötig sind 2", "Anzahl der Kerne unbekannt");
        Check(f.Mhz is { } mhz ? mhz >= 1000 : null, hard, "Prozessor langsamer als 1 GHz", "Takt unbekannt");
        Check(f.Memory is { } ram ? ram >= 4 * Gb : null, hard, $"Nur {Size(f.Memory)} Arbeitsspeicher, nötig sind 4 GB", "Arbeitsspeicher unbekannt");
        Check(f.Disk is { } disk ? disk >= 64 * Gb : null, hard, $"Systemlaufwerk hat nur {Size(f.Disk)}, nötig sind 64 GB", "Größe des Systemlaufwerks unbekannt");
        var tpm = f.Tpm is null ? (int?)null : int.TryParse(f.Tpm.Split('.')[0], out var major) ? major : 0;
        Check(tpm is null ? null : tpm >= 2, tpm > 0 ? hard : soft, tpm > 0 ? $"TPM {f.Tpm}, nötig ist 2.0. Manche Geräte bieten dafür ein Firmware-Update" : "Kein TPM gefunden, oft ist er nur im BIOS ausgeschaltet", "TPM nicht lesbar");
        Check(f.Uefi, soft, "Windows startet im alten BIOS-Modus, nötig ist UEFI", "Startart unbekannt");

        var running = f.Build >= 22000;
        var (state, tone) = (hard.Count + soft.Count, open.Count) switch
        {
            (0, 0) => (running ? "Läuft schon" : "Geeignet", "ok"),
            (0, _) => (running ? "Läuft schon" : "Unklar", running ? "ok" : "info"),
            _ when running => ("Läuft, aber nicht unterstützt", "warn"),
            _ => hard.Count > 0 ? ("Nicht geeignet", "bad") : ("Erst BIOS umstellen", "warn"),
        };
        return new(("title", running ? "Windows 11" : f.Build >= 10240 ? "Windows 10" : "Älteres Windows"), ("state", state), ("tone", tone), ("reason", string.Join('\n', hard.Concat(soft).Concat(open))),
            ("cpu", f.Cpu), ("memory", f.Memory), ("disk", f.Disk), ("tpm", f.Tpm is "" ? "Nicht gefunden" : f.Tpm), ("boot", f.Uefi switch { true => "UEFI", false => "BIOS", _ => null }));
    }

    private static string Size(long? bytes) => bytes is { } b ? $"{Math.Round(b / (double)Gb, 1).ToString("0.#", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))} GB" : "?";

    [GeneratedRegex(@"Family (\d+) Model (\d+) Stepping (\d+)")] private static partial Regex Parts();

    /// <summary>null = Hersteller oder Baureihe nicht lesbar.</summary>
    internal static bool? Supported(Facts f)
    {
        if (f.Vendor is null) return null;
        if (f.Vendor.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)) return f.ArmFeatures is { } arm ? (arm >> 20 & 0xF) >= 2 : null;
        if (Parts().Match(f.Identifier ?? "") is not { Success: true } m) return f.Vendor is "GenuineIntel" or "AuthenticAMD" ? null : false;
        var (family, model, stepping) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        switch (f.Vendor)
        {
            case "AuthenticAMD": return family > 23 || family == 23 && model is not (1 or 17);
            case "GenuineIntel":
                // Diese zwei Geräte hat Microsoft trotz älterem Prozessor freigegeben.
                if (f.Cpu?.Contains("i7-7820HQ", StringComparison.OrdinalIgnoreCase) == true && f.Model is { } device && (device.Contains("Surface Studio 2", StringComparison.OrdinalIgnoreCase) || device.Contains("Precision 5520", StringComparison.OrdinalIgnoreCase))) return true;
                if (family < 6 || family == 6 && model <= 95 && model != 85) return false;
                if (family == 6 && stepping == 9 && (model is 142 or 158)) return f.Field1 is { } field ? field == (model == 142 ? 16 : 8) : null;
                return true;
            default: return false;
        }
    }

    /// <summary>null bei Windows Server.</summary>
    [SupportedOSPlatform("windows")]
    public static List<AreaRow>? Collect()
    {
        using (var version = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            if (version?.Text("InstallationType") is { } type && !type.Equals("Client", StringComparison.OrdinalIgnoreCase)) return null;
        using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        static long? Positive(long n) => n > 0 ? n : null;
        var drive = Path.GetPathRoot(Environment.SystemDirectory)!;
        var processor = WindowsSystem.TryQuery("Prozessor", WindowsSystem.Cim, "SELECT Name, MaxClockSpeed FROM Win32_Processor", o => new Tuple<string?, long>(WindowsSystem.Text(o, "Name"), WindowsSystem.Number(o, "MaxClockSpeed"))).FirstOrDefault();
        var memory = WindowsSystem.TryQuery("Arbeitsspeicher", WindowsSystem.Cim, "SELECT Capacity FROM Win32_PhysicalMemory", o => new Tuple<long>(WindowsSystem.Number(o, "Capacity"))).Sum(m => m.Item1);
        var model = WindowsSystem.TryQuery("Modell", WindowsSystem.Cim, "SELECT Model FROM Win32_ComputerSystem", o => WindowsSystem.Text(o, "Model")).FirstOrDefault();
        string? tpm;
        try { tpm = WindowsSystem.Query(@"\\.\root\CIMV2\Security\MicrosoftTpm", "SELECT SpecVersion FROM Win32_Tpm", o => WindowsSystem.Text(o, "SpecVersion")?.Split(',')[0].Trim()).FirstOrDefault() ?? ""; }
        catch (InvalidOperationException ex) { SystemInventory.Notice?.Invoke("TPM", ex.Message); tpm = null; }
        long? disk;
        try { disk = Positive(new DriveInfo(drive).TotalSize); } catch (IOException) { disk = null; }
        using var control = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control");
        using var secure = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        bool? uefi = control?.GetValue("PEFirmwareType") is int firmware ? firmware == 2 : secure?.GetValue("UEFISecureBootEnabled") is int ? true : null;
        return [Row(new(Environment.OSVersion.Version.Build, Environment.Is64BitOperatingSystem || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture is System.Runtime.InteropServices.Architecture.Arm64, processor?.Item1?.Trim() ?? cpu?.Text("ProcessorNameString"),
            cpu?.Text("VendorIdentifier")?.Trim(), cpu?.Text("Identifier"), cpu?.GetValue("Platform Specific Field 1") as int?, cpu?.GetValue("CP 4030") is { } raw ? Convert.ToInt64(raw) : null,
            Environment.ProcessorCount, Positive(processor?.Item2 ?? 0), Positive(memory), disk, tpm, uefi, model))];
    }
}
