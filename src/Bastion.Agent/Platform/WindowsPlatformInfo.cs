using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

[SupportedOSPlatform("windows")]
internal sealed class WindowsPlatformInfo : IPlatformInfo
{
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public string OsPlatform => "windows";

    public string GetOsDescription()
    {
        using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
        var product = key?.GetValue("ProductName") as string ?? "Windows";
        var displayVersion = key?.GetValue("DisplayVersion") as string;

        // Windows 11 meldet in ProductName weiterhin "Windows 10"; Build-Nummer entscheidet.
        if (Environment.OSVersion.Version.Build >= 22000)
            product = product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);

        return string.IsNullOrEmpty(displayVersion) ? product : $"{product} {displayVersion}";
    }

    public string GetOsVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
        var ubr = key?.GetValue("UBR");
        var v = Environment.OSVersion.Version;
        return ubr is int revision ? $"{v.Major}.{v.Minor}.{v.Build}.{revision}" : v.ToString();
    }

    public string GetCpuModel()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "Unbekannt";
    }

    public long GetTotalMemoryBytes() => PlatformInfoFactory.FallbackTotalMemory();

    /// <summary>
    /// Organisationseinheit des Computerkontos aus dem Gruppenrichtlinien-Stand (ab 0.29.0), z. B.
    /// „OU=Clients,DC=firma,DC=local“. Der Teil „CN=Rechner,“ fällt weg.
    /// </summary>
    private static string? AdOrganizationalUnit()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine");
        return PlatformInfoFactory.OuFromDistinguishedName(key?.GetValue("Distinguished-Name") as string);
    }

    public SystemDetailsDto GetDetails()
    {
        var cs = Wmi("SELECT Manufacturer, Model, UserName, Domain, PartOfDomain, PCSystemType FROM Win32_ComputerSystem");
        var bios = Wmi("SELECT SerialNumber FROM Win32_BIOS");
        var os = Wmi("SELECT ProductType FROM Win32_OperatingSystem");

        using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
        var build = key?.GetValue("CurrentBuild") as string;
        var ubr = key?.GetValue("UBR");
        var displayVersion = key?.GetValue("DisplayVersion") as string;

        var productType = Convert.ToInt32(os?["ProductType"] ?? 1);
        var pcType = Convert.ToInt32(cs?["PCSystemType"] ?? 0);
        var deviceType = productType != 1 ? "Server" : "Workstation";

        var partOfDomain = cs?["PartOfDomain"] is true;
        var domain = PlatformInfoFactory.Clean(cs?["Domain"] as string);

        return new SystemDetailsDto(
            Manufacturer: PlatformInfoFactory.Clean(cs?["Manufacturer"] as string),
            Model: PlatformInfoFactory.Clean(cs?["Model"] as string),
            SerialNumber: PlatformInfoFactory.Clean(bios?["SerialNumber"] as string),
            Domain: domain is null ? null : partOfDomain ? domain : $"{domain} (Arbeitsgruppe)",
            DeviceType: deviceType,
            LastUser: PlatformInfoFactory.Clean(cs?["UserName"] as string),
            BootTimeUtc: PlatformInfoFactory.BootTime(),
            OsBuild: build is null ? null : ubr is int r ? $"{build}.{r}" : build,
            OsDisplayVersion: displayVersion,
            TimeZone: PlatformInfoFactory.TimeZoneLabel(),
            // PCSystemType 2 = Mobile (Notebook, Tablet).
            IsLaptop: pcType == 2,
            AdOu: partOfDomain ? AdOrganizationalUnit() : null);
    }

    private static ManagementBaseObject? Wmi(string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            return results.Cast<ManagementBaseObject>().FirstOrDefault();
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
