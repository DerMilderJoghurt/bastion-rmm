using System.Runtime.Versioning;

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

    private static Dictionary<string, string> ReadOsRelease()
        => OsReleaseParser.Parse(SafeReadLines("/etc/os-release"));

    private static IEnumerable<string> SafeReadLines(string path)
    {
        try { return File.ReadAllLines(path); }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
