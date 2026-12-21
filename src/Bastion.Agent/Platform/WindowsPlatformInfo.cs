using System.Runtime.Versioning;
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
}
