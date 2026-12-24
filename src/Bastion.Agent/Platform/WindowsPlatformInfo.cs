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
        var product = key?.Text("ProductName") ?? "Windows";
        var displayVersion = key?.Text("DisplayVersion");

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
        return key?.Text("ProcessorNameString")?.Trim() ?? "Unbekannt";
    }

    public long GetTotalMemoryBytes() => PlatformInfoFactory.FallbackTotalMemory();

    /// <summary>
    /// Organisationseinheit des Computerkontos aus dem Gruppenrichtlinien-Stand (ab 0.29.0), z. B.
    /// „OU=Clients,DC=firma,DC=local“. Der Teil „CN=Rechner,“ fällt weg.
    /// </summary>
    private static string? AdOrganizationalUnit()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine");
        return PlatformInfoFactory.OuFromDistinguishedName(key?.Text("Distinguished-Name"));
    }

    public SystemDetailsDto GetDetails()
    {
        var cs = Wmi("SELECT Manufacturer, Model, UserName, Domain, PartOfDomain, PCSystemType FROM Win32_ComputerSystem");
        var bios = Wmi("SELECT SerialNumber FROM Win32_BIOS");
        var os = Wmi("SELECT ProductType FROM Win32_OperatingSystem");

        using var key = Registry.LocalMachine.OpenSubKey(CurrentVersionKey);
        var build = key?.Text("CurrentBuild");
        var ubr = key?.GetValue("UBR");
        var displayVersion = key?.Text("DisplayVersion");

        // Antwortet WMI nicht, etwa kurz nach dem Start oder beim Herunterfahren, steht einiges auch in der Registrierung. Der Rest bleibt leer, dann
        // behält der Server, was er schon weiß, und der Agent fragt später noch einmal.
        using var board = cs is null ? Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS") : null;
        bool? server = os?["ProductType"] is { } type ? Convert.ToInt32(type) != 1 : DeviceHealth.IsServer();

        var partOfDomain = cs?["PartOfDomain"] is true;
        var domain = PlatformInfoFactory.Clean(cs?.Text("Domain"));

        return new SystemDetailsDto(
            Manufacturer: PlatformInfoFactory.Clean(cs is null ? board?.Text("SystemManufacturer") : cs.Text("Manufacturer")),
            Model: PlatformInfoFactory.Clean(cs is null ? board?.Text("SystemProductName") : cs.Text("Model")),
            // So, wie sie im BIOS steht, auch wenn dort nur ein Platzhalter des Herstellers steht (ab Agent 0.76.0). Zum Wiedererkennen siebt der Server die aus.
            SerialNumber: CleanText.Of(bios?.Text("SerialNumber"))?.Trim() is { Length: > 0 } serial ? serial : null,
            Domain: domain is null ? null : partOfDomain ? domain : $"{domain} (Arbeitsgruppe)",
            DeviceType: server is { } s ? s ? "Server" : "Workstation" : null,
            LastUser: PlatformInfoFactory.Clean(cs?.Text("UserName")),
            BootTimeUtc: PlatformInfoFactory.BootTime(),
            OsBuild: build is null ? null : ubr is int r ? $"{build}.{r}" : build,
            OsDisplayVersion: displayVersion,
            TimeZone: PlatformInfoFactory.TimeZoneLabel(),
            // PCSystemType 2 = Mobile (Notebook, Tablet).
            IsLaptop: cs is null ? null : Convert.ToInt32(cs["PCSystemType"] ?? 0) == 2,
            AdOu: partOfDomain ? AdOrganizationalUnit() : null);
    }

    private static ManagementBaseObject? Wmi(string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            if (results.Cast<ManagementBaseObject>().FirstOrDefault() is { } first) return first;
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
        }
        Gaps.Note();
        return null;
    }
}
