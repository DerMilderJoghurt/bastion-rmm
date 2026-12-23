using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>Windows-Update-Einstellung und ausstehender Neustart.</summary>
public static class DeviceHealth
{
    /// <summary>Automatische Updates laut Dienst und Richtlinie (siehe AgentHealthDto.WindowsUpdate).</summary>
    public static string? WindowsUpdateMode()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return WindowsUpdateModeCore();
    }

    [SupportedOSPlatform("windows")]
    private static string WindowsUpdateModeCore()
    {
        using (var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\wuauserv"))
            if (service?.GetValue("Start") is int start && start == 4) return "disabled";
        using var au = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU");
        if (au is null) return "default";
        if (au.GetValue("NoAutoUpdate") is int no && no == 1) return "blocked";
        return au.GetValue("AUOptions") switch
        {
            2 => "notify",
            3 => "download",
            4 => "scheduled",
            5 => "local",
            _ => "default",
        };
    }

    /// <summary>Gründe für einen ausstehenden Neustart; leer, wenn keiner ansteht.</summary>
    public static IReadOnlyList<string> RebootReasons()
    {
        var reasons = new List<string>();
        if (OperatingSystem.IsWindows()) WindowsReasons(reasons);
        else if (OperatingSystem.IsLinux() && File.Exists("/var/run/reboot-required")) reasons.Add("Systemupdate");
        return reasons;
    }

    [SupportedOSPlatform("windows")]
    private static void WindowsReasons(List<string> reasons)
    {
        static bool KeyExists(string path) { using var k = Registry.LocalMachine.OpenSubKey(path); return k is not null; }
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) reasons.Add("Windows-Update");
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) reasons.Add("Windows-Komponenten");
        using (var sm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
            if (sm?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 }) reasons.Add("Dateiersetzungen");
        using (var cn = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName"))
        {
            using var active = cn?.OpenSubKey("ActiveComputerName");
            using var pending = cn?.OpenSubKey("ComputerName");
            if (active?.GetValue("ComputerName") is string a && pending?.GetValue("ComputerName") is string p
                && !string.Equals(a, p, StringComparison.OrdinalIgnoreCase)) reasons.Add("Umbenennung");
        }
    }

    /// <summary>Hyper-V-Rolle installiert (Dienst „vmms“ existiert); null außerhalb von Windows.</summary>
    public static bool? HyperV()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vmms");
        return k is not null;
    }

    /// <summary>
    /// Terminalserver: Rolle „Remotedesktop-Sitzungshost“ installiert. Ohne die Rolle setzt Windows VER_SUITE_SINGLEUSERTS,
    /// dann ist Remotedesktop nur für die Verwaltung da. Null außerhalb von Windows.
    /// </summary>
    public static bool? TerminalServer()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var v = new OsVersionInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<OsVersionInfo>(), ServicePack = "" };
        return RtlGetVersion(ref v) == 0 ? IsSessionHost(v.SuiteMask, v.ProductType) : null;
    }

    internal static bool IsSessionHost(ushort suite, byte productType)
    {
        const int Workstation = 1, Terminal = 0x10, SingleUser = 0x100;
        return productType != Workstation && (suite & Terminal) != 0 && (suite & SingleUser) == 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct OsVersionInfo
    {
        public int Size, Major, Minor, Build, Platform;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        public ushort ServicePackMajor, ServicePackMinor, SuiteMask;
        public byte ProductType, Reserved;
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")] private static extern int RtlGetVersion(ref OsVersionInfo info);

    /// <summary>Docker läuft: Socket vorhanden (nur Linux).</summary>
    public static bool? Docker() => OperatingSystem.IsLinux() ? File.Exists("/var/run/docker.sock") || File.Exists("/run/docker.sock") : null;

    /// <summary>Proxmox VE Host: pvesh und /etc/pve vorhanden (nur Linux).</summary>
    public static bool? Proxmox() => OperatingSystem.IsLinux() ? File.Exists("/usr/bin/pvesh") && Directory.Exists("/etc/pve") : null;

    /// <summary>Version von Proxmox VE aus „pve-manager/8.4.1/… (running kernel: …)“, null auf anderen Geräten (ab 0.67.0).</summary>
    public static string? ProxmoxVersion()
    {
        if (Proxmox() != true) return null;
        var (code, output) = Actions.UnixPackages.RunAsync("/usr/bin/pveversion", [], TimeSpan.FromSeconds(15), stdoutOnly: true).GetAwaiter().GetResult();
        return code == 0 ? ParseProxmoxVersion(output) : null;
    }

    internal static string? ParseProxmoxVersion(string output)
        => output.Split('/') is ["pve-manager", var version, ..] && Version.TryParse(version.Split('-')[0], out _) ? version : null;

    /// <summary>Windows Server (ProductType ServerNT oder LanmanNT); null außerhalb von Windows.</summary>
    public static bool? IsServer()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
        return k?.GetValue("ProductType") is string t && !string.Equals(t, "WinNT", StringComparison.OrdinalIgnoreCase);
    }
}
