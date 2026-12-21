namespace Bastion.Agent.Platform;

/// <summary>
/// Betriebssystemspezifische Abfragen. Jede Plattform hat eine eigene Implementierung,
/// damit plattformspezifischer Code an einer Stelle bleibt.
/// </summary>
public interface IPlatformInfo
{
    /// <summary>Kurzname: windows, linux oder macos.</summary>
    string OsPlatform { get; }

    /// <summary>Lesbarer Name, z. B. "Windows 11 Pro 24H2" oder "Ubuntu 24.04.1 LTS".</summary>
    string GetOsDescription();

    string GetOsVersion();

    string GetCpuModel();

    long GetTotalMemoryBytes();
}

public static class PlatformInfoFactory
{
    public static IPlatformInfo Create()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsPlatformInfo();
        if (OperatingSystem.IsMacOS())
            return new MacPlatformInfo();
        if (OperatingSystem.IsLinux())
            return new LinuxPlatformInfo();
        throw new PlatformNotSupportedException("Bastion Agent unterstützt nur Windows, Linux und macOS.");
    }

    /// <summary>Plattformunabhängiger Rückfallwert für den physischen Arbeitsspeicher.</summary>
    internal static long FallbackTotalMemory() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
}
