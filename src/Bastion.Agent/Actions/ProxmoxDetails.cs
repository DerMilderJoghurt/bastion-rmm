using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Einzelheiten zu einer VM oder einem LXC-Container (ab 0.68.0): Konfiguration, Zustand und, wenn der QEMU-Gast-Agent antwortet, Angaben
/// aus dem Gast. Aus der Konfiguration gehen nur die benannten Felder an den Server, also weder Beschreibung noch Cloud-init-Zugangsdaten.
/// </summary>
public static partial class ProxmoxActions
{
    [GeneratedRegex(@"^(ide|sata|scsi|virtio|efidisk|tpmstate|unused|rootfs|mp)\d*$")]
    private static partial Regex DiskKey();
    [GeneratedRegex(@"^net\d+$")]
    private static partial Regex NetKey();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_.\-]{0,99}$")]
    private static partial Regex StoragePattern();

    public static async Task<AgentActionResult> DetailAsync(IReadOnlyDictionary<string, string> args)
    {
        if (Validate(args, out var id, out var node) is { } err) return new AgentActionResult(false, err);
        if (!File.Exists(Pvesh)) return new AgentActionResult(false, "Dieses Gerät ist kein Proxmox-VE-Host.");
        var path = $"/nodes/{node}/{id}";
        var configCall = RunAsync("get", path + "/config", "--output-format", "json");
        var statusCall = RunAsync("get", path + "/status/current", "--output-format", "json");
        var (config, status) = (await configCall, await statusCall);
        if (config.Code != 0 || status.Code != 0)
            return new AgentActionResult(false, new[] { config.Error, status.Error }.FirstOrDefault(e => e.Length > 0) ?? "pvesh meldet einen Fehler.");

        var detail = ParseDetail(id, config.Output, status.Output);
        var vm = id.StartsWith("qemu/", StringComparison.Ordinal);
        // Was der Gast selbst sagt und was die Speicher belegen, ist eine Zugabe: Fehlt es, steht der Rest trotzdem da.
        var running = detail.Status == "running";
        Task<string?> Guest(string call) => running && (!vm || detail.GuestAgent == "on") ? TryAsync($"{path}/{call}") : Task.FromResult<string?>(null);
        var os = vm ? Guest("agent/get-osinfo") : Task.FromResult<string?>(null);
        var host = vm ? Guest("agent/get-host-name") : Task.FromResult<string?>(null);
        var net = Guest(vm ? "agent/network-get-interfaces" : "interfaces");
        var storages = detail.Disks.Select(d => d.Path.Split(':')[0]).Where(s => StoragePattern().IsMatch(s)).Distinct().Take(4)
            .Select(s => TryAsync($"/nodes/{node}/storage/{s}/content", "--vmid", id[(id.IndexOf('/') + 1)..])).ToList();
        await Task.WhenAll([os, host, net, .. storages]);
        detail = AddGuest(detail, vm, await os, await host, await net);
        foreach (var s in storages) detail = AddUsage(detail, await s);
        return new AgentActionResult(true, detail.HostName ?? id, JsonSerializer.Serialize(detail, JsonSerializerOptions.Web));
    }

    private static async Task<string?> TryAsync(string path, params string[] more)
    {
        var (code, output, _) = await RunAsync(TimeSpan.FromSeconds(15), ["get", path, .. more, "--output-format", "json"]);
        return code == 0 ? output : null;
    }

    internal static PveDetailDto ParseDetail(string id, string configJson, string statusJson)
    {
        using var c = JsonDocument.Parse(configJson);
        using var s = JsonDocument.Parse(statusJson);
        var (config, status) = (c.RootElement, s.RootElement);
        var vm = id.StartsWith("qemu/", StringComparison.Ordinal);
        var sockets = Number(config, "sockets") ?? 1;
        var cores = Number(config, "cores");
        // memory: seit PVE 8.1 auch „current=4096“. Angabe in MiB.
        var memory = Text(config, "memory") is { } m ? long.TryParse(m.Contains('=') ? Part(m, "current") : m, out var mib) ? mib : (long?)null : vm ? 512 : null;
        var agent = Text(config, "agent");
        var agentOn = agent is not null && (agent.Split(',')[0] is "1" || Part(agent, "enabled") == "1");
        var disks = new List<VmDiskDto>();
        var nets = new List<VmNetworkDto>();
        foreach (var p in config.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() is not { Length: > 0 } text) continue;
            if (NetKey().IsMatch(p.Name)) nets.Add(Network(p.Name, text, vm));
            else if (DiskKey().IsMatch(p.Name) && Disk(p.Name, text) is { } disk) disks.Add(disk);
        }
        // Ein Container belegt sein Wurzelverzeichnis, das nennt der Zustand direkt.
        if (!vm && Number(status, "disk") is > 0 and { } used) disks = disks.Select(d => d.Controller == "rootfs" ? d with { Used = used } : d).ToList();
        return new PveDetailDto(
            Text(status, "qmpstatus") is "paused" ? "paused" : Text(status, "status") ?? "unknown",
            OsName(Text(config, "ostype"), vm), vm ? null : Text(config, "hostname"),
            Number(status, "uptime") ?? 0, Text(config, "onboot") == "1",
            vm ? agentOn ? "on" : "off" : null,
            vm ? Text(config, "machine") ?? "i440fx" : null, vm ? Text(config, "bios") == "ovmf" ? "UEFI" : "SeaBIOS" : null,
            vm ? null : Text(config, "unprivileged") == "1",
            (int)(vm ? Number(config, "vcpus") ?? sockets * (cores ?? 1) : cores ?? Number(status, "cpus") ?? 0),
            vm ? $"{sockets} Sockel, {cores ?? 1} {(cores is null or 1 ? "Kern" : "Kerne")}" : null, vm ? Text(config, "cpu")?.Split(',')[0] : null,
            Math.Round((Real(status, "cpu") ?? 0) * 100, 1),
            Number(status, "mem") ?? 0, memory * 1024 * 1024 ?? Number(status, "maxmem") ?? 0,
            vm ? Number(config, "balloon") is { } b ? b * 1024 * 1024 : null : null,
            vm ? null : Number(config, "swap") is { } swap ? swap * 1024 * 1024 : null,
            nets, disks, vm && Text(config, "smbios1") is { } smbios ? Part(smbios, "uuid") : null);
    }

    /// <summary>„virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20“ bzw. „name=eth0,bridge=vmbr0,hwaddr=…,ip=dhcp“</summary>
    private static VmNetworkDto Network(string key, string text, bool vm)
    {
        var first = text.Split(',')[0].Split('=', 2);
        var addresses = vm ? [] : new[] { Part(text, "ip"), Part(text, "ip6") }.Where(a => a is { Length: > 0 } and not ("dhcp" or "auto" or "manual")).Select(a => a!).ToList();
        return new VmNetworkDto(vm ? $"{key} ({first[0]})" : Part(text, "name") ?? key, Part(text, "bridge"), addresses,
            (vm ? first.ElementAtOrDefault(1) : Part(text, "hwaddr"))?.ToUpperInvariant(), int.TryParse(Part(text, "tag"), out var vlan) ? vlan : null);
    }

    private static VmDiskDto? Disk(string key, string text)
    {
        var path = text.Split(',')[0];
        if (path.StartsWith("file=", StringComparison.Ordinal) || path.StartsWith("volume=", StringComparison.Ordinal)) path = path[(path.IndexOf('=') + 1)..];
        if (path == "none") return null;
        var type = Part(text, "media") == "cdrom" ? "CD/DVD" : key.StartsWith("efidisk", StringComparison.Ordinal) ? "EFI" : key.StartsWith("tpmstate", StringComparison.Ordinal) ? "TPM"
            : key.StartsWith("unused", StringComparison.Ordinal) ? "nicht eingebunden" : null;
        return new VmDiskDto(path, Part(text, "mp") is { } mount ? $"{key} → {mount}" : key, type, Part(text, "format"), Size(Part(text, "size")), 0);
    }

    internal static long Size(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var factor = char.ToUpperInvariant(text[^1]) switch { 'K' => 1L << 10, 'M' => 1L << 20, 'G' => 1L << 30, 'T' => 1L << 40, _ => 1L };
        return double.TryParse(factor == 1 ? text : text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? (long)(n * factor) : 0;
    }

    private static string? OsName(string? type, bool vm) => type switch
    {
        null => null,
        "l26" => "Linux", "l24" => "Linux 2.4", "win11" => "Windows 11 / Server 2022 oder neuer", "win10" => "Windows 10 / Server 2016 oder 2019",
        "win8" => "Windows 8 / Server 2012", "win7" => "Windows 7 / Server 2008 R2", "solaris" => "Solaris", "other" => "Anderes", "unmanaged" => "Anderes",
        _ when vm => type,
        _ => char.ToUpperInvariant(type[0]) + type[1..],
    };

    /// <summary>Ergänzt, was der Gast meldet. Antwortet sein Agent nicht, steht das dabei.</summary>
    internal static PveDetailDto AddGuest(PveDetailDto d, bool vm, string? os, string? host, string? net)
    {
        if (vm && d is { Status: "running", GuestAgent: "on" })
        {
            if (os is null && host is null && net is null) return d with { GuestAgent = "silent" };
            if (Result(os) is { ValueKind: JsonValueKind.Object } o && Text(o, "pretty-name") is { } name) d = d with { Os = name };
            if (Result(host) is { ValueKind: JsonValueKind.Object } h && Text(h, "host-name") is { } hostName) d = d with { HostName = hostName };
        }
        if (Result(net) is not { ValueKind: JsonValueKind.Array } list) return d;
        var byMac = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object))
        {
            if ((Text(i, "hardware-address") ?? Text(i, "hwaddr")) is not { } mac) continue;
            var found = i.TryGetProperty("ip-addresses", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().Select(x => Text(x, "ip-address")) : [Text(i, "inet"), Text(i, "inet6")];
            if (!byMac.TryGetValue(mac, out var all)) byMac[mac] = all = [];
            all.AddRange(found.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!.Split('/')[0]));
        }
        return d with { Network = d.Network.Select(n => n.Mac is not null && byMac.TryGetValue(n.Mac, out var ips) && ips.Count > 0 ? n with { Addresses = ips.Distinct().Take(12).ToList() } : n).ToList() };
    }

    /// <summary>Belegter Platz und Format aus der Liste des Speichers. Nicht jeder Speicher kennt den belegten Platz.</summary>
    internal static PveDetailDto AddUsage(PveDetailDto d, string? json)
    {
        if (Result(json) is not { ValueKind: JsonValueKind.Array } list) return d;
        var volumes = list.EnumerateArray().Where(v => Text(v, "volid") is not null).DistinctBy(v => Text(v, "volid")).ToDictionary(v => Text(v, "volid")!);
        return d with
        {
            Disks = d.Disks.Select(x => !volumes.TryGetValue(x.Path, out var v) ? x
                : x with { Format = x.Format ?? Text(v, "format"), Size = x.Size > 0 ? x.Size : Number(v, "size") ?? 0, Used = x.Used > 0 ? x.Used : Number(v, "used") ?? 0 }).ToList(),
        };
    }

    // pvesh liefert Zahlen je nach Fassung auch als Text. Antworten des Gast-Agents stecken in „result“.
    private static JsonElement? Result(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var r) ? r : root).Clone();
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), JsonValueKind.True => "1", JsonValueKind.False => "0", _ => null } : null;
    private static double? Real(JsonElement e, string key) => double.TryParse(Text(e, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    private static long? Number(JsonElement e, string key) => Real(e, key) is { } n ? (long)n : null;
    private static string? Part(string text, string key) => text.Split(',').Select(p => p.Split('=', 2)).FirstOrDefault(p => p.Length == 2 && p[0] == key)?[1];
}
