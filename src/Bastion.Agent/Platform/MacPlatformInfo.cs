using System.Diagnostics;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

[SupportedOSPlatform("macos")]
internal sealed class MacPlatformInfo : IPlatformInfo
{
    public string OsPlatform => "macos";

    public string GetOsDescription()
    {
        var name = Run("sw_vers", "-productName") ?? "macOS";
        var version = Run("sw_vers", "-productVersion");
        return version is null ? name : $"{name} {version}";
    }

    public string GetOsVersion()
        => Run("sw_vers", "-productVersion") ?? Environment.OSVersion.Version.ToString();

    public string GetCpuModel()
        => Run("sysctl", "-n", "machdep.cpu.brand_string") ?? "Unbekannt";

    public long GetTotalMemoryBytes()
        => long.TryParse(Run("sysctl", "-n", "hw.memsize"), out var bytes)
            ? bytes
            : 0;

    public SystemDetailsDto GetDetails()
    {
        var model = Run("sysctl", "-n", "hw.model");
        var serial = Run("ioreg", "-rd1", "-c", "IOPlatformExpertDevice")?
            .Split('\n').FirstOrDefault(l => l.Contains("IOPlatformSerialNumber", StringComparison.Ordinal))?
            .Split('"', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
        var user = Run("stat", "-f%Su", "/dev/console");
        return new SystemDetailsDto(
            Manufacturer: "Apple",
            Model: model,
            SerialNumber: PlatformInfoFactory.Clean(serial),
            Domain: null,
            DeviceType: "Workstation",
            LastUser: user is null or "root" ? null : user,
            BootTimeUtc: PlatformInfoFactory.BootTime(),
            OsBuild: Run("sw_vers", "-buildVersion"),
            OsDisplayVersion: Run("sw_vers", "-productVersion"),
            TimeZone: PlatformInfoFactory.TimeZoneLabel(),
            IsLaptop: MacHardware.IsLaptop(model, Run("pmset", "-g", "batt")));
    }

    private static string? Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Bastion.Agent.Actions.VerboseLog.Start(psi);
            if (p is null) { Gaps.Note(); return null; }
            // Ein hängendes Hilfsprogramm darf das Inventar nicht aufhalten.
            using var limit = new Timer(_ => { try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }, null, 20_000, Timeout.Infinite);
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            if (p.ExitCode == 0 && output.Length > 0) return output;
            Gaps.Note();
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
