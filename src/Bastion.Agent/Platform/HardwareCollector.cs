using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>Daten für den Hardware-Reiter (ab 0.21.0). Jeder Teil ist für sich abgesichert.</summary>
public static class HardwareCollector
{
    /// <summary>Alles oder nur einzelne Teile (ab 0.84.0), was nicht gefragt ist, bleibt null.</summary>
    /// <param name="machine">Firmware, Mainboard, Prozessor und Grafikkarten.</param>
    public static HardwareDto? Collect(bool machine = true, bool network = true, bool memory = true, bool monitors = true)
    {
        var adapters = network ? Safe(Adapters) : null;
        if (OperatingSystem.IsWindows())
            return new HardwareDto(machine ? Safe(WindowsHardware.Firmware) : null, adapters, memory ? Safe(WindowsHardware.Memory) : null, monitors ? Safe(WindowsHardware.Monitors) : null, machine ? Safe(WindowsHardware.Gpus) : null);
        // Speicherriegel, Bildschirme und Grafikkarten sieht ein Container auch, sie gehören aber dem Host.
        if (OperatingSystem.IsLinux() && LinuxVirtualization.IsContainer)
            return new HardwareDto(machine ? Safe(LinuxHardware.Firmware) : null, adapters, memory ? [] : null, monitors ? [] : null, machine ? [] : null);
        if (OperatingSystem.IsLinux())
            return new HardwareDto(machine ? Safe(LinuxHardware.Firmware) : null, adapters, memory ? Safe(LinuxHardware.Memory) : null, monitors ? Safe(LinuxHardware.Monitors) : null, machine ? Safe(LinuxHardware.Gpus) : null);
        // Auf dem Mac kommt alles aus einer Abfrage.
        if (OperatingSystem.IsMacOS() && MacHardware.Collect(adapters) is var all)
            return new HardwareDto(machine ? all.Firmware : null, network ? all.Adapters : null, memory ? all.Memory : null, monitors ? all.Monitors : null, machine ? all.Gpus : null);
        return null;
    }

    /// <summary>Null heißt: hat nicht geantwortet. Eine leere Liste nur dann, wenn wirklich nichts da ist.</summary>
    private static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return Gaps.Watch(f) is var (value, gap) && gap && value is System.Collections.ICollection { Count: 0 } ? null : value; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Gaps.Note(); return null; }
    }

    // ---- Netzwerk (plattformübergreifend über .NET) ----
    public static IReadOnlyList<NicDto> Adapters()
    {
        var metrics = OperatingSystem.IsWindows() ? WindowsHardware.InterfaceMetrics()
            : OperatingSystem.IsLinux() ? LinuxHardware.RouteMetrics() : [];
        var list = new List<NicDto>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            if (OperatingSystem.IsMacOS() && MacHardware.IsInternal(n.Name)) continue;
            if (OperatingSystem.IsLinux() && (n.Name.StartsWith("veth", StringComparison.Ordinal) || n.Name == "lo")) continue;
            IPInterfaceProperties ip;
            try { ip = n.GetIPProperties(); } catch (NetworkInformationException) { continue; }
            var unicast = ip.UnicastAddresses.Where(a => a.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .OrderBy(a => a.Address.AddressFamily == AddressFamily.InterNetwork ? 1 : 0).Take(8).ToList();
            var addresses = unicast.Select(a => a.Address.ToString()).ToList();
            var prefixes = unicast.Select(a => { try { return a.PrefixLength; } catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException) { return 0; } }).ToList();
            var gateways = ip.GatewayAddresses.Select(g => g.Address).Where(g => !g.Equals(System.Net.IPAddress.Any) && !g.Equals(System.Net.IPAddress.IPv6Any))
                .Select(g => g.ToString()).Distinct().Take(4).ToList();
            List<string> dns;
            try { dns = ip.DnsAddresses.Select(d => d.ToString()).Distinct().Take(6).ToList(); } catch (PlatformNotSupportedException) { dns = []; }
            bool? dhcp = null;
            int index = -1;
            try
            {
                var v4 = ip.GetIPv4Properties();
                index = v4.Index;
                if (OperatingSystem.IsWindows()) dhcp = v4.IsDhcpEnabled;
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { }
            if (OperatingSystem.IsLinux()) dhcp = LinuxHardware.Dhcp(n.Name);
            int? metric = metrics.TryGetValue(OperatingSystem.IsWindows() ? index.ToString(CultureInfo.InvariantCulture) : n.Name, out var m) ? m : null;
            long speed = 0;
            // Linux meldet „unbekannt“ als 4294967295 Mbit/s.
            try { speed = n.Speed is > 0 and < 1_000_000_000_000 ? n.Speed : 0; } catch (PlatformNotSupportedException) { }
            var type = n.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => "wireless",
                NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp => "tunnel",
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "ethernet",
                _ => "other",
            };
            var desc = n.Description;
            list.Add(new NicDto(n.Name, string.IsNullOrWhiteSpace(desc) || desc == n.Name ? null : desc, type,
                n.OperationalStatus == OperationalStatus.Up, NetworkCollector.FormatMac(n.GetPhysicalAddress()),
                addresses, gateways, gateways.Count > 0 || addresses.Count > 0 ? dns : [], speed, dhcp, metric, false, prefixes));
        }
        // Primär: verbunden, mit Gateway, kleinste Metrik.
        var primary = list.Where(n => n.Up && n.Gateways.Count > 0).OrderBy(n => n.Metric ?? int.MaxValue).FirstOrDefault();
        return list.Select(n => n == primary ? n with { Primary = true } : n)
            .OrderByDescending(n => n.Primary).ThenByDescending(n => n.Up).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(32).ToList();
    }

    // ---- EDID (Windows aus der Registrierung, Linux aus /sys) ----
    public sealed record Edid(string? Name, string? Manufacturer, string? Serial, int? Width, int? Height, int? RefreshHz, double? DiagonalInch);

    public static Edid? ParseEdid(byte[] e)
    {
        if (e.Length < 128 || e[0] != 0 || e[1] != 0xFF || e[7] != 0) return null;
        var id = (e[8] << 8) | e[9];
        var mfg = new string([(char)('A' - 1 + ((id >> 10) & 31)), (char)('A' - 1 + ((id >> 5) & 31)), (char)('A' - 1 + (id & 31))]);
        if (!mfg.All(char.IsAsciiLetterUpper)) mfg = null!;
        string? name = null, serial = null;
        int? w = null, h = null, hz = null;
        for (var o = 54; o <= 108; o += 18)
        {
            if (e[o] == 0 && e[o + 1] == 0)
            {
                var text = System.Text.Encoding.ASCII.GetString(e, o + 5, 13).Split('\n')[0].Trim();
                if (e[o + 3] == 0xFC && text.Length > 0) name = text;
                else if (e[o + 3] == 0xFF && text.Length > 0) serial = text;
            }
            else if (w is null)
            {
                var clock = ((e[o + 1] << 8) | e[o]) * 10_000L;
                var ha = e[o + 2] | ((e[o + 4] >> 4) << 8); var hb = e[o + 3] | ((e[o + 4] & 0xF) << 8);
                var va = e[o + 5] | ((e[o + 7] >> 4) << 8); var vb = e[o + 6] | ((e[o + 7] & 0xF) << 8);
                if (ha > 0 && va > 0) { w = ha; h = va; }
                var total = (long)(ha + hb) * (va + vb);
                if (total > 0) hz = (int)Math.Round((double)clock / total);
            }
        }
        double? diag = e[21] > 0 && e[22] > 0 ? Math.Round(Math.Sqrt(e[21] * e[21] + e[22] * e[22]) / 2.54, 1) : null;
        if (serial is null)
        {
            var sn = BitConverter.ToUInt32(e, 12);
            if (sn != 0 && sn != 0x01010101) serial = sn.ToString(CultureInfo.InvariantCulture);
        }
        return new Edid(name, mfg, serial, w, h, hz, diag);
    }

    internal static List<MemoryModuleDto> ParseDmidecode(string output)
    {
        var list = new List<MemoryModuleDto>();
        foreach (var block in output.Split("\n\n"))
        {
            if (!block.Contains("Memory Device")) continue;
            var f = new Dictionary<string, string>();
            foreach (var line in block.Split('\n'))
            {
                var i = line.IndexOf(':');
                if (i > 0) f.TryAdd(line[..i].Trim(), line[(i + 1)..].Trim());
            }
            var size = f.GetValueOrDefault("Size") ?? "";
            var parts = size.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !long.TryParse(parts[0], out var n)) continue;
            var bytes = parts[1] switch { "TB" => n << 40, "GB" => n << 30, "MB" => n << 20, "kB" or "KB" => n << 10, _ => 0 };
            if (bytes == 0) continue;
            var speedText = f.GetValueOrDefault("Configured Memory Speed") ?? f.GetValueOrDefault("Configured Clock Speed") ?? f.GetValueOrDefault("Speed");
            int? speed = speedText is not null && int.TryParse(speedText.Split(' ')[0], out var s) ? s : null;
            list.Add(new MemoryModuleDto(HardwareCollector.Clean(f.GetValueOrDefault("Locator")) ?? $"Slot {list.Count + 1}", bytes,
                HardwareCollector.Clean(f.GetValueOrDefault("Type")), speed, HardwareCollector.Clean(f.GetValueOrDefault("Manufacturer")),
                HardwareCollector.Clean(f.GetValueOrDefault("Part Number"))));
        }
        return list;
    }

    internal static string? Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Bastion.Agent.Actions.VerboseLog.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    internal static string? Clean(string? s) => PlatformInfoFactory.Clean(s);
}

[SupportedOSPlatform("linux")]
internal static class LinuxHardware
{
    private static string? Read(string path) { try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } }
    private static string? Dmi(string name) => LinuxVirtualization.IsContainer ? null : HardwareCollector.Clean(Read("/sys/class/dmi/id/" + name));

    public static FirmwareDto Firmware()
    {
        string? model = null;
        var logical = 0;
        var sockets = new HashSet<string>();
        var cores = new Dictionary<string, int>();
        string physId = "0";
        foreach (var line in (Read("/proc/cpuinfo") ?? "").Split('\n'))
        {
            var i = line.IndexOf(':');
            if (i < 0) continue;
            var key = line[..i].Trim(); var val = line[(i + 1)..].Trim();
            switch (key)
            {
                case "processor": logical++; break;
                case "model name" when model is null: model = val; break;
                case "physical id": physId = val; sockets.Add(val); break;
                case "cpu cores" when int.TryParse(val, out var c): cores[physId] = c; break;
            }
        }
        var physical = cores.Count > 0 ? cores.Values.Sum() : logical;
        var date = Dmi("bios_date");
        if (date is not null && DateTime.TryParseExact(date, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new FirmwareDto(model, logical, physical, Math.Max(1, sockets.Count), System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToUpperInvariant(),
            Dmi("bios_vendor"), Dmi("bios_version"), date, Dmi("board_vendor"), Dmi("board_name"), Dmi("board_serial"),
            int.TryParse(Dmi("chassis_type"), out var chassis) ? chassis : null, Dmi("product_uuid"));
    }

    /// <summary>Speicherriegel aus dmidecode (nur als root, nur wenn installiert).</summary>
    public static IReadOnlyList<MemoryModuleDto> Memory()
    {
        var output = HardwareCollector.Run("dmidecode", "-t", "17");
        if (output is null && (File.Exists("/usr/sbin/dmidecode") || File.Exists("/sbin/dmidecode"))) Gaps.Note();
        return output is null ? [] : HardwareCollector.ParseDmidecode(output);
    }

    public static IReadOnlyList<MonitorDto> Monitors()
    {
        var list = new List<MonitorDto>();
        if (!Directory.Exists("/sys/class/drm")) return list;
        foreach (var dir in Directory.GetDirectories("/sys/class/drm").Order())
        {
            var name = Path.GetFileName(dir);
            if (!name.Contains('-') || Read(Path.Combine(dir, "status")) != "connected") continue;
            byte[] edid;
            try { edid = File.ReadAllBytes(Path.Combine(dir, "edid")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var e = HardwareCollector.ParseEdid(edid);
            var connector = name[(name.IndexOf('-') + 1)..];
            var conn = connector.StartsWith("HDMI") ? "HDMI" : connector.StartsWith("DP") ? "DisplayPort" : connector.StartsWith("eDP") ? "intern (eDP)"
                : connector.StartsWith("VGA") ? "VGA" : connector.StartsWith("DVI") ? "DVI" : connector.StartsWith("LVDS") ? "intern" : connector;
            int? w = e?.Width, h = e?.Height;
            var mode = Read(Path.Combine(dir, "modes"))?.Split('\n')[0].Split('x');
            if (mode is { Length: 2 } && int.TryParse(mode[0], out var mw) && int.TryParse(new string(mode[1].TakeWhile(char.IsDigit).ToArray()), out var mh)) { w = mw; h = mh; }
            list.Add(new MonitorDto(e?.Name ?? connector, w, h, e?.RefreshHz, e?.Manufacturer, conn, e?.Serial, e?.DiagonalInch));
        }
        return list;
    }

    public static IReadOnlyList<GpuDto> Gpus()
    {
        var output = HardwareCollector.Run("lspci", "-mm");
        if (output is null) return [];
        var list = new List<GpuDto>();
        foreach (var line in output.Split('\n'))
        {
            var q = System.Text.RegularExpressions.Regex.Matches(line, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
            if (q.Count < 3 || !(q[0].Contains("VGA") || q[0].Contains("3D") || q[0].Contains("Display"))) continue;
            list.Add(new GpuDto($"{q[1]} {q[2]}".Trim(), null, null));
        }
        return list;
    }

    /// <summary>Metrik der Standardroute je Schnittstelle aus /proc/net/route.</summary>
    public static Dictionary<string, int> RouteMetrics()
    {
        var result = new Dictionary<string, int>();
        foreach (var line in (Read("/proc/net/route") ?? "").Split('\n').Skip(1))
        {
            var f = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length > 6 && f[1] == "00000000" && int.TryParse(f[6], out var m) && (!result.TryGetValue(f[0], out var old) || m < old)) result[f[0]] = m;
        }
        return result;
    }

    /// <summary>DHCP: Lease von systemd-networkd, NetworkManager oder dhclient vorhanden.</summary>
    public static bool? Dhcp(string iface)
    {
        try
        {
            if (Directory.Exists("/run/systemd/netif/leases") && Directory.GetFiles("/run/systemd/netif/leases").Length > 0)
            {
                var idx = Read($"/sys/class/net/{iface}/ifindex");
                if (idx is not null && File.Exists($"/run/systemd/netif/leases/{idx}")) return true;
            }
            if (Directory.Exists("/var/lib/NetworkManager") && Directory.GetFiles("/var/lib/NetworkManager", $"*{iface}*.lease").Length > 0) return true;
            if (Directory.Exists("/var/lib/dhcp") && Directory.GetFiles("/var/lib/dhcp", $"*{iface}*").Length > 0) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }
}
