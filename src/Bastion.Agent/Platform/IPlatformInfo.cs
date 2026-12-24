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

    /// <summary>SMBIOS-Gehäusetypen von Notebooks: Portable, Laptop, Notebook, Sub Notebook, Tablet, Convertible, Detachable.</summary>
    private static readonly HashSet<int> LaptopChassis = [8, 9, 10, 14, 30, 31, 32];

    /// <summary>Aus /sys/class/dmi/id/chassis_type (ab 0.29.0). Null, wenn unbekannt.</summary>
    public static bool? IsLaptopChassis(string? chassisType)
        => int.TryParse(chassisType, out var t) ? LaptopChassis.Contains(t) : null;

    /// <summary>Domäne aus dem Rechnernamen, sonst aus der Namensauflösung (ab 0.49.0).</summary>
    internal static string? LinuxDomain(string hostname, IEnumerable<string> resolvConf)
    {
        var dot = hostname.IndexOf('.');
        if (dot > 0 && dot < hostname.Length - 1) return hostname[(dot + 1)..];
        string? found = null;
        foreach (var line in resolvConf)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            // Gibt es mehrere Angaben, gilt die letzte. „search .“ heißt: keine.
            if (parts.Length >= 2 && parts[0] is "domain" or "search") found = parts[1].Trim('.');
        }
        return string.IsNullOrEmpty(found) ? null : found;
    }

    /// <summary>„CN=PC01,OU=Clients,DC=firma,DC=local“ → „OU=Clients,DC=firma,DC=local“.</summary>
    public static string? OuFromDistinguishedName(string? dn)
    {
        if (string.IsNullOrWhiteSpace(dn)) return null;
        dn = dn.Trim();
        if (!dn.StartsWith("CN=", StringComparison.OrdinalIgnoreCase)) return dn;
        // Kommas im Namen sind als „\,“ maskiert.
        for (var i = 3; i < dn.Length; i++)
        {
            if (dn[i] == '\\') { i++; continue; }
            if (dn[i] == ',') return dn[(i + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Plattformunabhängiger Rückfallwert für den physischen Arbeitsspeicher.</summary>
    internal static long FallbackTotalMemory() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>Startzeit aus der Laufzeit des Systems (gilt auf allen Plattformen).</summary>
    internal static DateTimeOffset BootTime() => OperatingSystem.IsMacOS() && MacHardware.BootTime() is { } boot ? boot : DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    internal static string TimeZoneLabel()
    {
        var tz = TimeZoneInfo.Local;
        var offset = tz.GetUtcOffset(DateTime.UtcNow);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var abs = offset.Duration();
        return $"{(OperatingSystem.IsMacOS() ? MacHardware.TimeZoneName() : null) ?? tz.Id} (UTC{sign}{abs.Hours:00}:{abs.Minutes:00})";
    }

    /// <summary>Typische Platzhalter aus BIOS und DMI, je nach Hersteller verschieden groß geschrieben.</summary>
    private static readonly HashSet<string> Junk = new(StringComparer.OrdinalIgnoreCase)
        { "To Be Filled By O.E.M.", "To Be Filled By OEM", "Default string", "System Serial Number", "System Product Name", "None", "0", "Not Specified", "Unknown" };

    internal static string? Clean(string? value)
    {
        value = CleanText.Of(value)?.Trim();
        return string.IsNullOrEmpty(value) || Junk.Contains(value) ? null : value;
    }
}
