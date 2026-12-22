using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

[SupportedOSPlatform("linux")]
internal sealed class LinuxPlatformInfo : IPlatformInfo
{
    public string OsPlatform => "linux";

    public string GetOsDescription()
        => ReadOsRelease().GetValueOrDefault("PRETTY_NAME") ?? "Linux";

    public string GetOsVersion()
        => Environment.OSVersion.Version.ToString(); // Kernel-Version

    public string GetCpuModel()
    {
        foreach (var line in SafeReadLines("/proc/cpuinfo"))
        {
            // x86: "model name", ARM: oft nur "Model" oder "Hardware"
            if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Model", StringComparison.Ordinal) ||
                line.StartsWith("Hardware", StringComparison.Ordinal))
            {
                var idx = line.IndexOf(':');
                if (idx > 0)
                    return line[(idx + 1)..].Trim();
            }
        }
        return "Unbekannt";
    }

    public long GetTotalMemoryBytes()
    {
        foreach (var line in SafeReadLines("/proc/meminfo"))
        {
            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal))
                continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[1], out var kib))
                return kib * 1024;
        }
        return PlatformInfoFactory.FallbackTotalMemory();
    }

    public SystemDetailsDto GetDetails()
    {
        string? Dmi(string name) => PlatformInfoFactory.Clean(SafeReadLines("/sys/class/dmi/id/" + name).FirstOrDefault());

        // Gehäusetyp nach SMBIOS: 8, 9, 10, 14, 31, 32 = tragbar (zählt als Workstation); 17, 23, 28, 29 = Server.
        var chassis = int.TryParse(Dmi("chassis_type"), out var c) ? c : 0;
        var hasDesktop = Directory.Exists("/usr/share/xsessions") || Directory.Exists("/usr/share/wayland-sessions");
        var deviceType = chassis is 8 or 9 or 10 or 14 or 31 or 32 ? "Workstation"
            : chassis is 17 or 23 or 28 or 29 || !hasDesktop ? "Server"
            : "Workstation";

        var os = ReadOsRelease();
        return new SystemDetailsDto(
            Manufacturer: Dmi("sys_vendor"),
            Model: Dmi("product_name"),
            SerialNumber: Dmi("product_serial"),
            Domain: null,
            DeviceType: deviceType,
            LastUser: FirstLoggedInUser(),
            BootTimeUtc: PlatformInfoFactory.BootTime(),
            OsBuild: os.GetValueOrDefault("VERSION_ID"),
            OsDisplayVersion: os.GetValueOrDefault("VERSION_CODENAME"),
            TimeZone: PlatformInfoFactory.TimeZoneLabel());
    }

    private static string? FirstLoggedInUser()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("who") { RedirectStandardOutput = true, UseShellExecute = false });
            if (p is null) return null;
            var first = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            p.WaitForExit(3000);
            return first?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> ReadOsRelease()
        => OsReleaseParser.Parse(SafeReadLines("/etc/os-release"));

    private static IEnumerable<string> SafeReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
