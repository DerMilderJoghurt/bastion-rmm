using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Firmware über fwupd und Dienste, die nach einem Update noch mit alten Dateien laufen (ab 0.67.0).</summary>
internal static partial class LinuxUpdates
{
    // ---------- Firmware ----------

    /// <summary>Nur auf echten Geräten mit fwupd: In VMs und Containern gibt es keine eigene Firmware.</summary>
    public static async Task<List<ExtraUpdateDto>> FirmwareAsync(List<string> notes)
    {
        if (!File.Exists("/usr/bin/fwupdmgr")) return [];
        var (_, virt) = await UnixPackages.RunAsync("/usr/bin/systemd-detect-virt", [], TimeSpan.FromSeconds(10), stdoutOnly: true);
        if (virt.Trim() != "none") return [];
        var (code, output) = await UnixPackages.RunAsync("/usr/bin/fwupdmgr", ["get-updates", "--json"], TimeSpan.FromMinutes(2), stdoutOnly: true);
        // 2 = nichts zu tun, 3 = kein passendes Gerät.
        if (code is 2 or 3) return [];
        try { return ParseFirmware(output); }
        catch (JsonException) { notes.Add($"fwupd antwortet nicht verständlich (Code {code})."); return []; }
    }

    private sealed record Release(string? Version, string? Summary);
    private sealed record Device(string? Name, string? DeviceId, string? Version, List<Release>? Releases);
    private sealed record Firmware(List<Device>? Devices);

    internal static List<ExtraUpdateDto> ParseFirmware(string json)
        => (JsonSerializer.Deserialize<Firmware>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })?.Devices ?? [])
            .Where(d => d.Releases is { Count: > 0 } && d.Name is not null)
            // fwupd nennt die neueste Fassung zuerst.
            .Select((d, i) => new ExtraUpdateDto($"firmware:{d.DeviceId ?? i.ToString()}", d.Name!, "firmware", d.Version, d.Releases![0].Version, null,
                "Firmware spielt Bastion nicht ein. Am Gerät geht das mit „fwupdmgr update“, meist mit Neustart.", true)).ToList();

    // ---------- Dienste mit altem Stand ----------

    [GeneratedRegex(@"^\S+ \S*x\S* \S+ \S+ [1-9]\d* +(/.+) \(deleted\)$")] private static partial Regex DeletedCode();

    /// <summary>
    /// Ersetzte Datei aus einer Zeile von /proc/PID/maps: ausführbarer Teil einer Datei, die es so nicht mehr gibt. Nur Programme und
    /// Bibliotheken des Systems zählen, keine Zwischenspeicher in /tmp, /dev oder im Datenordner eines Programms.
    /// </summary>
    internal static string? ReplacedFile(string line)
        => DeletedCode().Match(line) is { Success: true } m && SystemPath(m.Groups[1].Value) ? m.Groups[1].Value : null;

    private static bool SystemPath(string path) => path.StartsWith("/usr/", StringComparison.Ordinal) || path.StartsWith("/lib", StringComparison.Ordinal)
        || path.StartsWith("/bin/", StringComparison.Ordinal) || path.StartsWith("/sbin/", StringComparison.Ordinal);

    /// <summary>
    /// Dienst aus /proc/PID/cgroup, null bei Anmeldesitzungen, Containern und Gästen (deren Dateien gehören nicht zu diesem System).
    /// </summary>
    internal static string? UnitOf(string cgroup)
    {
        foreach (var line in cgroup.Split('\n'))
        {
            var path = line.Split(':', 3) is [_, _, var p] ? p.Trim() : "";
            if (Regex.IsMatch(path, @"/(docker|lxc|lxc\.payload|lxc\.monitor|kubepods|libpod|machine\.slice|qemu\.slice)(/|\.|-|$)") || path.Contains("docker-", StringComparison.Ordinal)) return null;
            if (Regex.Match(path, @"/system\.slice/(?:[^/]+\.slice/)*([A-Za-z0-9@_.:\\-]+\.service)") is { Success: true } m) return m.Groups[1].Value;
        }
        return null;
    }

    /// <summary>Dienste, deren Neustart Sitzungen oder das ganze System trifft. Sie brauchen einen Neustart des Geräts.</summary>
    internal static bool NeedsReboot(string unit) => RebootUnits().IsMatch(unit);

    [GeneratedRegex(@"^(dbus(-broker)?|systemd-logind|polkit|gdm3?|lightdm|sddm|display-manager|user@.*|getty@.*|serial-getty@.*|console-getty|container-getty@.*|NetworkManager|systemd-networkd|networking|wpa_supplicant|pve-cluster|corosync|watchdog-mux|pve-ha-(crm|lrm)|libvirtd|virtqemud|auditd)\.service$")]
    private static partial Regex RebootUnits();

    /// <summary>Beim Neustart dieser Dienste stoppen auch die Container bzw. laufenden Programme darin.</summary>
    private static readonly HashSet<string> Containers = ["docker.service", "containerd.service", "podman.service"];

    public static List<ExtraUpdateDto> Services()
    {
        var units = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories("/proc").Where(d => Path.GetFileName(d).All(char.IsAsciiDigit)))
        {
            try
            {
                if (UnitOf(File.ReadAllText(dir + "/cgroup")) is not { } unit) continue;
                foreach (var line in File.ReadLines(dir + "/maps"))
                    if (ReplacedFile(line) is { } file)
                    {
                        if (!units.TryGetValue(unit, out var files)) units[unit] = files = new SortedSet<string>(StringComparer.Ordinal);
                        files.Add(Path.GetFileName(file));
                    }
            }
            // Prozesse enden, während wir lesen.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return units.OrderBy(u => u.Key, StringComparer.Ordinal)
            // Der eigene Dienst startet beim nächsten Agent-Update neu; mitten im Auftrag wäre die Antwort weg.
            .Where(u => u.Key != "bastion-agent.service")
            .Select(u =>
            {
                var files = string.Join(", ", u.Value.Take(3)) + (u.Value.Count > 3 ? $" und {u.Value.Count - 3} weitere" : "");
                var reboot = NeedsReboot(u.Key);
                return new ExtraUpdateDto("service:" + u.Key, u.Key[..^".service".Length], "service", null, null, reboot ? null : "restart",
                    $"Läuft noch mit ersetzten Dateien: {files}." + (reboot ? " Erst ein Neustart des Geräts bringt den neuen Stand."
                        : Containers.Contains(u.Key) ? " Ein Neustart kann laufende Container anhalten." : ""), reboot);
            }).ToList();
    }
}
