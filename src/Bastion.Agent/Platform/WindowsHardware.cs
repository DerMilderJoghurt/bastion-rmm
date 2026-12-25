using System.Globalization;
using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>Hardware-Daten unter Windows über WMI und die Registrierung (ab 0.21.0).</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsHardware
{
    private static List<ManagementBaseObject> Query(string query, string scope = @"root\cimv2")
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            using var results = searcher.Get();
            return results.Cast<ManagementBaseObject>().ToList();
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Virtuelle Maschinen kennen z. B. keine Monitore. Alles andere ist eine Lücke.
            if (ex is not ManagementException { ErrorCode: ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass or ManagementStatus.NotFound or ManagementStatus.NotSupported }) Gaps.Note();
            return [];
        }
    }

    private static string? S(ManagementBaseObject o, string name) => HardwareCollector.Clean(o[name]?.ToString());
    private static long L(ManagementBaseObject o, string name) => o[name] is { } v && long.TryParse(v.ToString(), out var n) ? n : 0;

    public static FirmwareDto Firmware()
    {
        var cpus = Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
        var bios = Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault();
        var board = Query("SELECT Manufacturer, Product, SerialNumber FROM Win32_BaseBoard").FirstOrDefault();
        var enclosure = Query("SELECT ChassisTypes FROM Win32_SystemEnclosure").FirstOrDefault();
        string? date = null;
        if (bios is not null && S(bios, "ReleaseDate") is { Length: >= 8 } raw
            && DateTime.TryParseExact(raw[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new FirmwareDto(
            cpus.Select(c => S(c, "Name")).FirstOrDefault(n => n is not null),
            (int)cpus.Sum(c => L(c, "NumberOfLogicalProcessors")), (int)cpus.Sum(c => L(c, "NumberOfCores")), Math.Max(1, cpus.Count),
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToUpperInvariant(),
            bios is null ? null : S(bios, "Manufacturer"), bios is null ? null : S(bios, "SMBIOSBIOSVersion"), date,
            board is null ? null : S(board, "Manufacturer"), board is null ? null : S(board, "Product"), board is null ? null : S(board, "SerialNumber"),
            enclosure?["ChassisTypes"] is ushort[] { Length: > 0 } types ? types[0] : null, MachineId());
    }

    /// <summary>Hyper-V trägt die Kennung der VM in deren Registrierung ein. Sonst gilt die UUID aus dem SMBIOS, die auch Proxmox kennt.</summary>
    private static string? MachineId()
    {
        using var guest = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters");
        return HardwareCollector.Clean(guest?.GetValue("VirtualMachineId")?.ToString())
            ?? Query("SELECT UUID FROM Win32_ComputerSystemProduct").Select(p => S(p, "UUID")).FirstOrDefault();
    }

    public static IReadOnlyList<MemoryModuleDto> Memory()
        => Query("SELECT DeviceLocator, BankLabel, Capacity, SMBIOSMemoryType, ConfiguredClockSpeed, Speed, Manufacturer, PartNumber FROM Win32_PhysicalMemory")
            .Select(m =>
            {
                var speed = L(m, "ConfiguredClockSpeed") is > 0 and var c ? c : L(m, "Speed");
                return new MemoryModuleDto(S(m, "DeviceLocator") ?? S(m, "BankLabel") ?? "?", L(m, "Capacity"), MemoryType(L(m, "SMBIOSMemoryType")),
                    speed > 0 ? (int)speed : null, S(m, "Manufacturer"), S(m, "PartNumber"));
            })
            .Where(m => m.CapacityBytes > 0).Take(64).ToList();

    internal static string? MemoryType(long t) => t switch
    {
        20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4",
        34 => "DDR5", 35 => "LPDDR5", _ => null,
    };

    public static IReadOnlyList<MonitorDto> Monitors()
    {
        var connections = Query("SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams", @"root\wmi")
            .ToDictionary(o => o.Text("InstanceName") ?? "", o => L(o, "VideoOutputTechnology"));
        var list = new List<MonitorDto>();
        foreach (var m in Query("SELECT InstanceName, UserFriendlyName, ManufacturerName, SerialNumberID FROM WmiMonitorID WHERE Active = TRUE", @"root\wmi"))
        {
            var instance = m.Text("InstanceName") ?? "";
            var e = ReadEdid(instance);
            var conn = connections.TryGetValue(instance, out var t) ? Connection(t) : null;
            list.Add(new MonitorDto(e?.Name ?? Chars(m["UserFriendlyName"]) ?? "Monitor", e?.Width, e?.Height, e?.RefreshHz,
                e?.Manufacturer ?? Chars(m["ManufacturerName"]), conn, e?.Serial ?? Chars(m["SerialNumberID"]), e?.DiagonalInch));
        }
        // Ohne WMI-Monitore (z. B. VM): wenigstens die aktuelle Auflösung der Grafikkarte.
        if (list.Count == 0)
            foreach (var v in Query("SELECT Name, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController"))
                if (L(v, "CurrentHorizontalResolution") > 0)
                    list.Add(new MonitorDto("Anzeige", (int)L(v, "CurrentHorizontalResolution"), (int)L(v, "CurrentVerticalResolution"),
                        L(v, "CurrentRefreshRate") is > 0 and var r ? (int)r : null, null, null, null, null));
        return list;
    }

    /// <summary>EDID aus HKLM\SYSTEM\CurrentControlSet\Enum\DISPLAY\…\Device Parameters.</summary>
    private static HardwareCollector.Edid? ReadEdid(string instance)
    {
        var path = instance.EndsWith("_0", StringComparison.Ordinal) ? instance[..^2] : instance;
        if (path.Length > 200 || path.Contains("..")) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + path + @"\Device Parameters");
            return key?.GetValue("EDID") is byte[] edid ? HardwareCollector.ParseEdid(edid) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Chars(object? value)
        => value is ushort[] a ? HardwareCollector.Clean(new string(a.TakeWhile(c => c != 0).Select(c => (char)c).ToArray())) : null;

    private static string? Connection(long t) => t switch
    {
        0 => "VGA", 1 => "S-Video", 2 => "Composite", 3 => "Component", 4 => "DVI", 5 => "HDMI", 6 => "intern (LVDS)", 8 => "D-Jpn",
        9 => "SDI", 10 => "DisplayPort", 11 => "intern (DisplayPort)", 12 => "UDI", 13 => "intern (UDI)", 14 => "SDTV", 15 => "Miracast",
        16 => "Indirekt", 0x80000000 => "intern", _ => null,
    };

    public static IReadOnlyList<GpuDto> Gpus()
        => Query("SELECT Name, DriverVersion, AdapterRAM FROM Win32_VideoController")
            .Select(v => new GpuDto(S(v, "Name") ?? "?", S(v, "DriverVersion"), L(v, "AdapterRAM") is > 0 and var r ? r : null)).Take(8).ToList();

    /// <summary>Schnittstellen-Metrik (IPv4) je Schnittstellenindex.</summary>
    public static Dictionary<string, int> InterfaceMetrics()
        => Query("SELECT InterfaceIndex, InterfaceMetric FROM MSFT_NetIPInterface WHERE AddressFamily = 2", @"root\StandardCimv2")
            .GroupBy(o => L(o, "InterfaceIndex").ToString(CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => (int)L(g.First(), "InterfaceMetric"));
}
