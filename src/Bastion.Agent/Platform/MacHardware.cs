using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>Hardware, Zeitzone und Startzeit auf dem Mac (ab 0.60.0). Das Auslesen der Ausgaben ist überall testbar.</summary>
internal static partial class MacHardware
{
    [SupportedOSPlatform("macos")]
    public static HardwareDto Collect(IReadOnlyList<NicDto>? adapters)
    {
        var profile = HardwareCollector.Run("/usr/sbin/system_profiler", "-json", "SPHardwareDataType", "SPDisplaysDataType", "SPMemoryDataType");
        int Number(string name) => int.TryParse(HardwareCollector.Run("/usr/sbin/sysctl", "-n", name)?.Trim(), out var n) ? n : 0;
        var firmware = new FirmwareDto(HardwareCollector.Run("/usr/sbin/sysctl", "-n", "machdep.cpu.brand_string")?.Trim(), Number("hw.logicalcpu"), Number("hw.physicalcpu"),
            Math.Max(1, Number("hw.packages")), System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToUpperInvariant(), "Apple", FirmwareVersion(profile), null, null, null, null);
        var ports = HardwareCollector.Run("/usr/sbin/networksetup", "-listallhardwareports");
        if (profile is null || ports is null || firmware.Cpu is null) Gaps.Note();
        return new HardwareDto(firmware, adapters is null || ports is null ? null : Complete(adapters, ports,
                HardwareCollector.Run("/sbin/route", "-n", "get", "default"), HardwareCollector.Run("/usr/sbin/scutil", "--dns")),
            profile is null ? null : Memory(profile), profile is null ? null : Monitors(profile), profile is null ? null : Gpus(profile));
    }

    /// <summary>Interne Schnittstellen von macOS (AirDrop, Hotspot, Anschlüsse des Chips), die niemand als Netzwerkkarte erwartet.</summary>
    public static bool IsInternal(string name) => InternalName().IsMatch(name);
    [GeneratedRegex(@"^(awdl|llw|anpi|ap|gif|stf|bridge|XHC)\d")] private static partial Regex InternalName();

    /// <summary>
    /// Ergänzt, was .NET auf dem Mac nicht oder falsch meldet: WLAN gilt dort als Ethernet, Gateway und DNS-Server können fehlen.
    /// </summary>
    internal static IReadOnlyList<NicDto> Complete(IReadOnlyList<NicDto> list, string? ports, string? route, string? dns)
    {
        var names = Ports(ports);
        var gateway = Value(route, "gateway");
        var device = Value(route, "interface");
        var servers = Resolvers().Matches(dns ?? "").Select(m => m.Groups[1].Value).Distinct().Take(6).ToList();
        return list.Select(n =>
        {
            if (names.TryGetValue(n.Name, out var port)) n = n with { Description = port, Type = port.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || port.Contains("AirPort", StringComparison.OrdinalIgnoreCase) ? "wireless" : n.Type };
            if (device is null) return n;
            if (n.Name != device) return n with { Primary = false };
            // Über ein VPN steht hier statt einer Adresse zum Beispiel „link#22“.
            if (n.Gateways.Count == 0 && System.Net.IPAddress.TryParse(gateway, out _)) n = n with { Gateways = [gateway!] };
            return n with { Primary = true, Dns = n.Dns.Count == 0 ? servers : n.Dns };
        }).OrderByDescending(n => n.Primary).ToList();
    }

    internal static Dictionary<string, string> Ports(string? output)
    {
        var result = new Dictionary<string, string>();
        foreach (Match m in PortBlock().Matches(output ?? "")) result[m.Groups[2].Value] = m.Groups[1].Value.Trim();
        return result;
    }
    [GeneratedRegex(@"^Hardware Port: (.+)\r?\nDevice: (\S+)", RegexOptions.Multiline)] private static partial Regex PortBlock();
    // Einträge mit „domain“ gehören zu mDNS oder einzelnen Suchbereichen, die allgemeinen Server stehen in „resolver #1“.
    [GeneratedRegex(@"(?<=^resolver #1\s(?:(?!^\s*$)[\s\S])*?)nameserver\[\d+\] : (\S+)", RegexOptions.Multiline)] private static partial Regex Resolvers();
    private static string? Value(string? output, string key) => output?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + ": ", StringComparison.Ordinal))?[(key.Length + 2)..].Trim();

    // ---- system_profiler -json ----
    private static List<T> Read<T>(string? json, string section, Func<JsonElement, IEnumerable<T>> read)
    {
        if (json is null) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(section, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).SelectMany(e => read(e).ToList()).ToList() : [];
        }
        catch (JsonException) { return []; }
    }
    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? HardwareCollector.Clean(v.GetString()) : null;

    internal static string? FirmwareVersion(string? json) => Read(json, "SPHardwareDataType", e => new[] { Text(e, "boot_rom_version") }).FirstOrDefault();

    internal static IReadOnlyList<GpuDto> Gpus(string? json) => Read(json, "SPDisplaysDataType", e =>
    {
        var name = Text(e, "sppci_model") ?? Text(e, "_name");
        if (name is null) return [];
        var cores = Text(e, "sppci_cores");
        return new[] { new GpuDto(cores is null ? name : $"{name} ({cores} Kerne)", null, Bytes(Text(e, "spdisplays_vram"))) };
    });

    internal static IReadOnlyList<MonitorDto> Monitors(string? json) => Read(json, "SPDisplaysDataType", e =>
        e.TryGetProperty("spdisplays_ndrvs", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object).Select(d =>
        {
            var size = Pixels().Match(Text(d, "_spdisplays_pixels") ?? "");
            var rate = Rate().Match(Text(d, "_spdisplays_resolution") ?? "");
            var intern = Text(d, "spdisplays_connection_type") == "spdisplays_internal";
            return new MonitorDto(intern ? "Integriertes Display" : Text(d, "_name") ?? "Bildschirm", Int(size, 1), Int(size, 2),
                rate.Success ? (int)Math.Round(double.Parse(rate.Groups[1].Value, CultureInfo.InvariantCulture)) : null, null, intern ? "intern" : null, null, null);
        }) : []);
    [GeneratedRegex(@"(\d+)\s*x\s*(\d+)")] private static partial Regex Pixels();
    [GeneratedRegex(@"@\s*(\d+(?:\.\d+)?)\s*Hz")] private static partial Regex Rate();
    private static int? Int(Match m, int group) => m.Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>Bei Apple-Chips ein Eintrag für den ganzen Speicher, bei Intel die Riegel in „_items“.</summary>
    internal static IReadOnlyList<MemoryModuleDto> Memory(string? json) => Read(json, "SPMemoryDataType", e =>
    {
        if (e.TryGetProperty("_items", out var items) && items.ValueKind == JsonValueKind.Array)
            return items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(i => (Item: i, Size: Bytes(Text(i, "dimm_size")))).Where(x => x.Size > 0)
                .Select(x => new MemoryModuleDto(Text(x.Item, "_name") ?? "Speicher", x.Size!.Value, Text(x.Item, "dimm_type"),
                    int.TryParse(Text(x.Item, "dimm_speed")?.Split(' ')[0], out var mhz) ? mhz : null, Text(x.Item, "dimm_manufacturer"), Text(x.Item, "dimm_part_number")));
        return Bytes(Text(e, "SPMemoryDataType")) is { } all ? [new MemoryModuleDto("Gemeinsamer Speicher", all, Text(e, "dimm_type"), null, Text(e, "dimm_manufacturer"), null)] : [];
    });

    internal static long? Bytes(string? text)
    {
        var parts = text?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not { Length: 2 } || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return null;
        return parts[1].ToUpperInvariant() switch { "TB" => n << 40, "GB" => n << 30, "MB" => n << 20, _ => null };
    }

    // ---- Notebook, Zeitzone, Startzeit ----
    /// <summary>Neue Modelle heißen nur noch „Mac17,2“, dort verrät der eingebaute Akku das MacBook.</summary>
    internal static bool? IsLaptop(string? model, string? battery)
        => model?.Contains("Book", StringComparison.OrdinalIgnoreCase) == true || battery?.Contains("InternalBattery", StringComparison.Ordinal) == true ? true
            : model is null && battery is null ? null : false;

    /// <summary>
    /// .NET vergleicht auf dem Mac den Inhalt der Zeitzonendateien und nimmt die erste gleiche, für Berlin etwa „Atlantic/Jan_Mayen“.
    /// Der Name steht im Ziel der Verknüpfung.
    /// </summary>
    internal static string? TimeZoneName(string link = "/etc/localtime")
    {
        try { return ZoneOf(new FileInfo(link).LinkTarget); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string? ZoneOf(string? target)
    {
        const string folder = "/zoneinfo/";
        var at = target?.LastIndexOf(folder, StringComparison.Ordinal) ?? -1;
        return at < 0 || at + folder.Length == target!.Length ? null : target[(at + folder.Length)..];
    }

    private static DateTimeOffset? _boot;
    /// <summary>Die Laufzeit in .NET zählt auf dem Mac den Ruhezustand nicht mit, die Startzeit wanderte dadurch.</summary>
    internal static DateTimeOffset? BootTime() => _boot ??= ParseBoot(HardwareCollector.Run("/usr/sbin/sysctl", "-n", "kern.boottime"));
    internal static DateTimeOffset? ParseBoot(string? output)
        => BootSeconds().Match(output ?? "") is { Success: true } m ? DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
    [GeneratedRegex(@"\bsec = (\d{9,11})\b")] private static partial Regex BootSeconds();
}
