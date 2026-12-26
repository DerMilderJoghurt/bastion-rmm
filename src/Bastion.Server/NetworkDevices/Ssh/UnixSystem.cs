using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using static Bastion.Server.NetworkDevices.SshText;

namespace Bastion.Server.NetworkDevices;

/// <summary>
/// Alles mit einer normalen Shell: Linux samt OpenWrt, Synology, QNAP, UniFi, EdgeOS und VyOS, dazu FreeBSD samt OPNsense, pfSense und TrueNAS. Ein Skript liest alles auf einmal,
/// ohne dass am Gerät etwas installiert sein muss. Lüfter, Temperaturen und Verbünde wertet es so aus wie der Agent für Linux.
/// </summary>
public sealed partial class UnixSystem : SshSystem
{
    public override string Key => "unix";
    public override string Label => "Linux und FreeBSD (OpenWrt, UniFi, NAS, OPNsense …)";
    public override bool Recognizes(string text) => Kernel().IsMatch(text);
    [GeneratedRegex(@"(^|\n)(@@kernel\s+)?(Linux|FreeBSD|Darwin|OpenBSD|NetBSD|DragonFly) ")] private static partial Regex Kernel();

    // Eine Zeile in einfachen Anführungszeichen: Manche Geräte haben csh als Shell, die keine mehrzeiligen Texte mag. Darin darf darum selbst keines vorkommen.
    private const string Head = "LC_ALL=C; export LC_ALL; PATH=$PATH:/sbin:/usr/sbin:/usr/local/sbin:/usr/local/bin; export PATH; exec 2>/dev/null; s() { echo; echo \"@@$1\"; }; r() { v=; [ -r \"$1\" ] && read -r v < \"$1\"; }; "
        + "s kernel; uname -srm; s host; hostname || uname -n; s os; cat /etc/os-release || cat /usr/lib/os-release; s version; cat /etc/version; s pool; { [ -e /dev/zfs ] && zpool list -Hp -o name,size,free,health; }; s df; df -lkP || df -kP; ";
    private const string Linux = "s stat1; head -n 1 /proc/stat; s uptime; cat /proc/uptime; s mem; cat /proc/meminfo; s md; cat /proc/mdstat; s openwrt; cat /etc/openwrt_release; s syno; cat /etc.defaults/VERSION; s qnap; cat /etc/config/uLinux.conf | head -n 40; "
        + "s ubnt; cat /etc/board.info /proc/ubnthal/system.info; s model; { cat /tmp/sysinfo/model || cat /proc/device-tree/model || cat /proc/sys/kernel/syno_hw_version; }; s vendor; cat /sys/class/dmi/id/sys_vendor; s product; cat /sys/class/dmi/id/product_name; s serial; cat /sys/class/dmi/id/product_serial; "
        + "s temp; for f in /sys/class/hwmon/hwmon*/temp*_input /sys/class/hwmon/hwmon*/device/temp*_input /sys/class/thermal/thermal_zone*/temp; do r \"$f\"; echo \"$v\"; done; "
        + "s fan; for f in /sys/class/hwmon/hwmon*/fan*_input; do [ -r \"$f\" ] || continue; b=${f%_input}; r \"$f\"; i=$v; r \"${b}_fault\"; x=$v; r \"${b}_alarm\"; a=$v; r \"${b}_label\"; echo \"${b##*/}|$i|$x|$a|$v\"; done; "
        + "s stat2; sleep 1; head -n 1 /proc/stat; "
        + "s net; for d in /sys/class/net/*; do n=${d##*/}; case $n in veth*) continue;; esac; [ -d \"$d/statistics\" ] || continue; k=; [ -d \"$d/bridge\" ] && k=bridge; [ -d \"$d/bonding\" ] && k=bond; { [ -d \"$d/wireless\" ] || [ -e \"$d/phy80211\" ]; } && k=wifi; l=\"$n|$k\"; "
        + "for f in type flags operstate carrier address speed duplex statistics/rx_bytes statistics/tx_bytes statistics/rx_errors statistics/tx_errors statistics/rx_dropped statistics/tx_dropped ifalias; do r \"$d/$f\"; l=\"$l|$v\"; done; echo \"$l\"; done; ";
    private const string Bsd = "s stat1; sysctl -n kern.cp_time; s date; date +%s; s sysctl; sysctl kern.boottime hw.physmem hw.memsize hw.pagesize hw.model vm.stats.vm.v_free_count vm.stats.vm.v_inactive_count vm.stats.vm.v_laundry_count kstat.zfs.misc.arcstats.size; "
        + "s heat; sysctl dev.cpu hw.acpi.thermal | grep emperature; s opnsense; opnsense-version; s platform; cat /etc/platform; s kenv; kenv -q | grep smbios.system; s stat2; sleep 1; sysctl -n kern.cp_time; s ifconfig; ifconfig -a; s netstat; { netstat -ibnW || netstat -ibn; }; ";

    internal const string Script = "/bin/sh -c '" + Head + "case $(uname -s) in Linux) " + Linux + ";; *) " + Bsd + ";; esac; s end'";

    public override IReadOnlyList<SshStep> Steps { get; } = [SshStep.Run(Script.Replace("; ;;", " ;;"), 40, 1024 * 1024)];

    public override SshReading? Read(IReadOnlyList<SshStepResult> results, DateTimeOffset now)
    {
        var all = Sections(results.Count > 0 ? results[0].Output : "");
        string Part(string name) => all.GetValueOrDefault(name, "");
        if (!Kernel().IsMatch("\n" + Part("kernel") + " ")) return null;
        var linux = Part("kernel").StartsWith("Linux", StringComparison.Ordinal);
        var bsd = linux ? [] : Pairs(Part("sysctl"), ':');
        var parts = new List<DevicePartDto>();
        long? used = null, total = null, uptime = null;
        double? temperature;
        IReadOnlyList<SnmpInterfaceDto> ports;
        if (linux)
        {
            var mem = Pairs(Part("mem"), ':');
            long Kb(string key) => Long(Words(mem.GetValueOrDefault(key, "0")).FirstOrDefault()) * 1024;
            if (Kb("MemTotal") is > 0 and var size) (total, used) = (size, Math.Max(0, size - (mem.ContainsKey("MemAvailable") ? Kb("MemAvailable") : Kb("MemFree") + Kb("Buffers") + Kb("Cached"))));
            uptime = (long?)Number(Words(Part("uptime")).FirstOrDefault());
            temperature = Hottest(Lines(Part("temp")).Select(l => Number(l) is { } t ? t > 1000 ? t / 1000 : t : 0));
            parts.AddRange(Fans(Part("fan")));
            parts.AddRange(Arrays(Part("md")));
            ports = LinuxPorts(Part("net"));
        }
        else
        {
            long Value(string key) => Long(bsd.GetValueOrDefault(key));
            total = Math.Max(Value("hw.physmem"), Value("hw.memsize")) is > 0 and var size ? size : null;
            if (total is not null && Value("vm.stats.vm.v_free_count") > 0)
                used = Math.Max(0, total.Value - (Value("vm.stats.vm.v_free_count") + Value("vm.stats.vm.v_inactive_count") + Value("vm.stats.vm.v_laundry_count")) * Value("hw.pagesize") - Value("kstat.zfs.misc.arcstats.size"));
            if (Found(BootTime().Match(bsd.GetValueOrDefault("kern.boottime", ""))) is { } boot && Long(Part("date")) is > 0 and var clock) uptime = Math.Max(0, clock - Long(boot));
            temperature = Hottest(Lines(Part("heat")).Select(l => Number(l.Split(':')[^1].Trim().TrimEnd('C')) ?? 0));
            ports = BsdPorts(Part("ifconfig"), Part("netstat"));
        }
        var volumes = Disks(Part("df")).ToList();
        foreach (var f in Lines(Part("pool")).Select(Words).Where(f => f.Length == 4))
        {
            if (Long(f[1]) > 0) volumes.Add(new(f[0], Long(f[1]), Long(f[2])));
            parts.Add(f[3] switch { "ONLINE" => new("raid", f[0], "in Ordnung", "ok"), "DEGRADED" => new("raid", f[0], "eingeschränkt", "bad"), _ => new("raid", f[0], f[3], "bad") });
        }
        var (model, version, serial) = Identify(all, linux, bsd);
        var host = First(Part("host"));
        return new(new(Key, model, version, serial),
            new(host, Part("kernel"), uptime, null, null, null, now), ports,
            new(Cpu(Part("stat1"), Part("stat2"), linux), used, total, temperature, volumes, parts));
    }

    internal static Dictionary<string, string> Sections(string text)
    {
        var all = new Dictionary<string, string>();
        string? name = null;
        var lines = new List<string>();
        foreach (var line in Lines(text).Append("@@"))
        {
            if (!line.StartsWith("@@", StringComparison.Ordinal)) { lines.Add(line); continue; }
            if (name is not null) all[name] = string.Join('\n', lines).Trim();
            (name, lines) = (line[2..].Trim(), []);
        }
        return all;
    }

    private static Dictionary<string, string> Pairs(string text, char mark) => Lines(text).Select(l => l.Split(mark, 2)).Where(p => p.Length == 2).GroupBy(p => p[0].Trim()).ToDictionary(g => g.Key, g => g.First()[1].Trim().Trim('"', '\''));

    private static double? Hottest(IEnumerable<double> all) => all.Where(t => t is > 0 and < 130).DefaultIfEmpty().Max() is > 0 and var t ? Math.Round(t, 1) : null;

    /// <summary>Linux: user nice system idle iowait … · FreeBSD: user nice system interrupt idle.</summary>
    private static double? Cpu(string before, string after, bool linux)
    {
        static long[] Ticks(string line) => [.. Words(line).Select(Long)];
        var (a, b) = (Ticks(before), Ticks(after));
        if (linux && a.Length > 5 && b.Length == a.Length) (a, b) = (a[1..Math.Min(a.Length, 9)], b[1..Math.Min(b.Length, 9)]);
        if (a.Length != b.Length || a.Length < 4) return null;
        var total = b.Sum() - a.Sum();
        var idle = linux ? b[3] - a[3] + (a.Length > 4 ? b[4] - a[4] : 0) : b[^1] - a[^1];
        return total > 0 ? Math.Round(Math.Clamp(100.0 * (total - idle) / total, 0, 100), 1) : null;
    }

    private static IEnumerable<VolumeDto> Disks(string df)
    {
        var seen = new HashSet<string>();
        foreach (var m in Lines(df).Select(l => Volume().Match(l)).Where(m => m.Success).OrderBy(m => m.Groups[4].Length))
        {
            var source = m.Groups[1].Value;
            // Abbilder wie bei Snap sind immer voll, dasselbe Laufwerk zählt nur einmal, auch wenn es an mehreren Stellen hängt.
            if (!source.StartsWith("/dev/", StringComparison.Ordinal) || source.StartsWith("/dev/loop", StringComparison.Ordinal) || m.Groups[4].Value == "/rom" || !seen.Add(source)) continue;
            var (size, free) = (Long(m.Groups[2].Value) * 1024, Long(m.Groups[3].Value) * 1024);
            if (size > 0) yield return new(m.Groups[4].Value, size, Math.Clamp(free, 0, size));
        }
    }
    [GeneratedRegex(@"^(\S+)\s+(\d+)\s+\d+\s+(-?\d+)\s+\d+%\s+(/.*)$")] private static partial Regex Volume();
    [GeneratedRegex(@"\bsec = (\d+)")] private static partial Regex BootTime();

    // ---- Lüfter und Verbünde ----
    /// <summary>Nur Lüfter, die der Treiber selbst als gestört kennzeichnet. Drehzahl 0 heißt oft nur, dass nichts angeschlossen ist.</summary>
    private static IEnumerable<DevicePartDto> Fans(string text)
    {
        foreach (var f in Lines(text).Select(l => l.Split('|')).Where(f => f.Length == 5))
        {
            var speed = Long(f[1]);
            var bad = f[2] == "1" || speed == 0 && f[3] == "1";
            if (speed == 0 && !bad) continue;
            yield return new("fan", First(f[4]) ?? "Lüfter " + f[0].Replace("fan", "", StringComparison.Ordinal), bad ? "gestört" : $"{speed} U/min", bad ? "bad" : "ok");
        }
    }

    [GeneratedRegex(@"^(md\S+)\s*:\s*(active|inactive)\b")] private static partial Regex Array();
    [GeneratedRegex(@"^\s*(\d+) blocks")] private static partial Regex Blocks();
    [GeneratedRegex(@"\[(\d+)/(\d+)\]\s*\[[U_]+\]")] private static partial Regex Members();
    [GeneratedRegex(@"(?:recovery|resync|reshape)\s*=\s*([\d.]+%)")] private static partial Regex Repair();

    /// <summary>/proc/mdstat, so wie es auch QNAP und Synology führen.</summary>
    internal static List<DevicePartDto> Arrays(string text)
    {
        var list = new List<DevicePartDto>();
        foreach (var line in Lines(text))
        {
            if (Array().Match(line) is { Success: true } a) { list.Add(a.Groups[2].Value == "active" ? new("raid", a.Groups[1].Value, "in Ordnung", "ok") : new("raid", a.Groups[1].Value, "nicht aktiv", "bad")); continue; }
            if (list.Count == 0) continue;
            if (Members().Match(line) is { Success: true } m && (Long(m.Groups[1].Value), Long(m.Groups[2].Value)) is var (wanted, there) && there < wanted)
            {
                // QNAP und Synology legen kleine Verbünde für das System mit freien Plätzen für künftige Platten an.
                if (wanted > 4 && Found(Blocks().Match(line)) is { } blocks && Long(blocks) < 20 << 20) continue;
                list[^1] = list[^1] with { State = $"{there} von {wanted} Festplatten", Level = "bad" };
            }
            if (list[^1].Level != "ok" && Found(Repair().Match(line)) is { } percent) list[^1] = list[^1] with { State = $"{list[^1].State}, wird wiederhergestellt ({percent})" };
        }
        return list;
    }

    // ---- Schnittstellen ----
    private static List<SnmpInterfaceDto> LinuxPorts(string text)
    {
        var list = new List<SnmpInterfaceDto>();
        foreach (var f in Lines(text).Select(l => l.Split('|', 16)).Where(f => f.Length == 16 && f[0].Length > 0))
        {
            var enabled = f[3].StartsWith("0x", StringComparison.Ordinal) && (Convert.ToInt64("0" + f[3][^1..], 16) & 1) != 0;
            // Tunnel und Loopback melden „unknown“, da zählt, ob sie eingeschaltet sind.
            var status = f[4] switch { "up" => "up", "dormant" => "dormant", "unknown" or "" when enabled && f[5] != "0" => "up", _ => "down" };
            var type = f[1] switch { "bridge" => Bridge, "bond" => Bond, "wifi" => Wifi, _ => f[2] switch { "772" => Loopback, "512" => Ppp, "65534" or "768" or "769" or "776" or "778" or "823" => Tunnel, _ => KindOf(f[0]) is var k && k == Loopback ? Ethernet : k } };
            list.Add(Port(f[0], f[15], type, type is Loopback or Tunnel ? 0 : Math.Max(0, Long(f[7])) * 1_000_000, f[6], enabled, status, Count(f[9]), Count(f[10]), Long(f[11]), Long(f[12]), Long(f[13]), Long(f[14]), f[8] switch { "full" => true, "half" => false, _ => null }));
        }
        return Sorted(list);
    }

    private static int KindOf(string name) => name switch
    {
        _ when Starts(name, "wg", "tun", "tap", "ovpn", "ipsec", "zt", "utun", "gif", "gre") => Tunnel,
        _ when Starts(name, "wl", "ath", "phy", "ra") && name != "rai" => Wifi,
        _ when Starts(name, "br", "docker", "virbr") => Bridge,
        _ when Starts(name, "lagg", "bond") => Bond,
        _ when Starts(name, "ppp") => Ppp,
        _ when Starts(name, "vlan") || name.Contains('.') => Vlan,
        _ when Starts(name, "lo") => Loopback,
        _ => Ethernet,
    };
    private static bool Starts(string name, params string[] with) => with.Any(w => name.StartsWith(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>Erst was einen Namen hat, dann echte Anschlüsse, zuletzt Loopback.</summary>
    private static List<SnmpInterfaceDto> Sorted(IEnumerable<SnmpInterfaceDto> list) => [.. list.OrderBy(p => p.Alias is not null ? 0 : p.Type is Ethernet or Wifi ? 1 : p.Type == Loopback ? 3 : 2)];

    [GeneratedRegex(@"^([^\s:]+): flags=[0-9a-f]+<([^>]*)>")] private static partial Regex Block();
    [GeneratedRegex(@"^(enc|pflog|pfsync|usbus|stf|gif|XHC|anpi|ap|awdl|llw)\d")] private static partial Regex Inner();
    [GeneratedRegex(@"^\s+status: (.+)$", RegexOptions.Multiline)] private static partial Regex Carrier();
    [GeneratedRegex(@"^\s+ether ([0-9a-f:]{17})", RegexOptions.Multiline)] private static partial Regex Ether();
    [GeneratedRegex(@"^\s+description: (.+)$", RegexOptions.Multiline)] private static partial Regex Description();
    [GeneratedRegex(@"\b(\d+(?:\.\d+)?)(G?)base", RegexOptions.IgnoreCase)] private static partial Regex Media();

    private static List<SnmpInterfaceDto> BsdPorts(string ifconfig, string netstat)
    {
        var counts = BsdCounts(netstat);
        var list = new List<SnmpInterfaceDto>();
        foreach (var block in BlockStart().Split(ifconfig))
        {
            if (Block().Match(block) is not { Success: true } m || Inner().IsMatch(m.Groups[1].Value)) continue;
            var name = m.Groups[1].Value;
            var flags = m.Groups[2].Value.Split(',');
            var enabled = flags.Contains("UP");
            var status = enabled && flags.Contains("RUNNING") && Found(Carrier().Match(block)) is null or "active" or "associated" or "running" ? "up" : "down";
            var speed = Media().Match(block) is { Success: true } s ? (long)((Number(s.Groups[1].Value) ?? 0) * (s.Groups[2].Length > 0 ? 1e9 : 1e6)) : 0;
            var c = counts.GetValueOrDefault(name);
            list.Add(Port(name, Found(Description().Match(block)), KindOf(name), speed, Found(Ether().Match(block)), enabled, status, c?[3], c?[6], (long)(c?[1] ?? 0), (long)(c?[5] ?? 0), (long)(c?[2] ?? 0), 0,
                block.Contains("full-duplex", StringComparison.Ordinal) ? true : block.Contains("half-duplex", StringComparison.Ordinal) ? false : null));
        }
        return Sorted(list);
    }
    [GeneratedRegex(@"^(?=\S)", RegexOptions.Multiline)] private static partial Regex BlockStart();

    /// <summary>Name Mtu Network Address Ipkts Ierrs [Idrop] Ibytes Opkts Oerrs Obytes Coll. Die Adresse fehlt manchmal, deshalb zählen die Spalten von rechts.</summary>
    private static Dictionary<string, ulong?[]> BsdCounts(string text)
    {
        var found = new Dictionary<string, ulong?[]>();
        var lines = Lines(text);
        var drops = lines.FirstOrDefault(l => l.StartsWith("Name", StringComparison.Ordinal))?.Contains("Idrop", StringComparison.Ordinal) == true;
        foreach (var f in lines.Select(Words).Where(f => f.Length >= 10 && f[2].StartsWith("<Link", StringComparison.Ordinal)))
        {
            var n = f[^(drops ? 8 : 7)..].Select(Count).ToList();
            if (!drops) n.Insert(2, 0);
            found.TryAdd(f[0].TrimEnd('*'), [.. n]);
        }
        return found;
    }

    // ---- Modell und Version ----
    private static (string? Model, string? Version, string? Serial) Identify(Dictionary<string, string> all, bool linux, Dictionary<string, string> bsd)
    {
        string Part(string name) => all.GetValueOrDefault(name, "");
        var os = Pairs(Part("os"), '=');
        var name = First(os.GetValueOrDefault("PRETTY_NAME"), os.GetValueOrDefault("NAME"));
        var dmi = linux ? new Dictionary<string, string>() : Pairs(Part("kenv"), '=');
        string? Real(string? text) => First(text) is { } t && !Placeholder().IsMatch(t) ? t : null;
        var vendor = Real(linux ? Part("vendor") : dmi.GetValueOrDefault("smbios.system.maker"));
        var product = Real(linux ? Part("product") : dmi.GetValueOrDefault("smbios.system.product"));
        var model = product is null ? vendor : vendor is null || product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : $"{vendor} {product}";
        var serial = Real(linux ? Part("serial") : dmi.GetValueOrDefault("smbios.system.serial"));
        if (!linux)
        {
            var version = Part("opnsense") is { Length: > 0 } o ? Lines(o)[0] : Part("platform").Contains("pfSense", StringComparison.OrdinalIgnoreCase) ? $"pfSense {Lines(Part("version"))[0]}" : First(name) ?? string.Join(' ', Words(Part("kernel")).Take(2));
            return (model ?? First(bsd.GetValueOrDefault("hw.model")), version, serial);
        }
        if (Pairs(Part("syno"), '=') is { Count: > 0 } syno && syno.GetValueOrDefault("productversion") is { } dsm)
            return (Real(Part("model")) is { } box ? $"Synology {box.Split('-')[0].Trim()}" : "Synology", $"DSM {dsm}" + (syno.GetValueOrDefault("buildnumber") is { } build ? $"-{build}" : "") + (syno.GetValueOrDefault("smallfixnumber") is { } fix and not "0" ? $" Update {fix}" : ""), serial);
        if (Pairs(Part("qnap"), '=') is var qnap && qnap.ContainsKey("Internal Model"))
            return ($"QNAP {First(qnap.GetValueOrDefault("Model"), qnap["Internal Model"])}", $"QTS {qnap.GetValueOrDefault("Version")}" + (qnap.GetValueOrDefault("Build Number") is { } number ? $".{number}" : ""), serial);
        if (Pairs(Part("ubnt"), '=') is { Count: > 0 } board && First(board.GetValueOrDefault("board.name"), board.GetValueOrDefault("board.shortname"), board.GetValueOrDefault("shortname")) is { } unifi)
            return ($"Ubiquiti {unifi}", First(Lines(Part("version"))[0], name), Mac(First(board.GetValueOrDefault("board.hwaddr"), board.GetValueOrDefault("serialno"))) ?? serial);
        if (Pairs(Part("openwrt"), '=').GetValueOrDefault("DISTRIB_DESCRIPTION") is { } wrt) return (Real(Part("model")) ?? model, wrt, serial);
        return (Real(Part("model")) ?? model, First(name, string.Join(' ', Words(Part("kernel")).Take(2))), serial);
    }
    [GeneratedRegex(@"^(to be filled by o\.e\.m\.|default string|system manufacturer|system product name|system serial number|not specified|not applicable|none|o\.e\.m\.|0+|unknown)$", RegexOptions.IgnoreCase)] private static partial Regex Placeholder();
}
