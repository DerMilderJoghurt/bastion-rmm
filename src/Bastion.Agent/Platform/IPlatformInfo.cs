using Bastion.Shared.Contracts;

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

    /// <summary>Hersteller, Modell, Seriennummer, angemeldeter Benutzer usw. Fehlende Werte bleiben leer.</summary>
    SystemDetailsDto GetDetails();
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

    /// <summary>Startzeit aus der Laufzeit des Systems (gilt auf allen Plattformen).</summary>
    internal static DateTimeOffset BootTime() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    internal static string TimeZoneLabel()
    {
        var tz = TimeZoneInfo.Local;
        var offset = tz.GetUtcOffset(DateTime.UtcNow);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return $"{tz.Id} (UTC{sign}{abs.Hours:00}:{abs.Minutes:00})";
    }

    internal static string? Clean(string? value)
    {
        value = value?.Trim().Trim('\0').Trim();
        if (string.IsNullOrEmpty(value)) return null;
        // Typische Platzhalter aus BIOS/DMI ignorieren.
        string[] junk = ["To Be Filled By O.E.M.", "Default string", "System Serial Number", "System Product Name", "None", "0", "Not Specified"];
        return junk.Any(j => string.Equals(j, value, StringComparison.OrdinalIgnoreCase)) ? null : value;
    }
}
