using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Eigene Schnittstellen mit ihren Zählern (ab 0.87.0). Der Server fragt sie nur bei Netzwerkgeräten mit Agent ab.</summary>
internal static class NetPortActions
{
    private const int Ethernet = 6, Ppp = 23, Loopback = 24, Wifi = 71, Tunnel = 131, Max = 512;

    public static AgentActionResult List(ProcessActions processes)
    {
        List<SnmpInterfaceDto> list = [];
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            // Die Filtertreiber von Windows zeigen dieselbe Karte mit denselben Zählern noch einmal.
            if (nic.Description.Contains("-0000", StringComparison.Ordinal) && nic.Description.Contains("Filter", StringComparison.OrdinalIgnoreCase)) continue;
            IPInterfaceStatistics counts;
            try { counts = nic.GetIPStatistics(); }
            catch (NetworkInformationException) { continue; }
            var up = nic.OperationalStatus == OperationalStatus.Up;
            var type = nic.NetworkInterfaceType switch { NetworkInterfaceType.Loopback => Loopback, NetworkInterfaceType.Wireless80211 => Wifi, NetworkInterfaceType.Tunnel => Tunnel, NetworkInterfaceType.Ppp => Ppp, _ => Ethernet };
            var mac = nic.GetPhysicalAddress().GetAddressBytes();
            list.Add(new(Number(nic.Name), nic.Name, nic.Description == nic.Name ? null : nic.Description, type, up && type is Ethernet or Wifi && nic.Speed > 0 ? nic.Speed : 0,
                mac.Length == 6 && mac.Any(b => b != 0) ? string.Join(':', mac.Select(b => b.ToString("X2"))) : null, nic.OperationalStatus is not OperationalStatus.NotPresent, up ? "up" : "down",
                (ulong)Math.Max(0, counts.BytesReceived), (ulong)Math.Max(0, counts.BytesSent), true, counts.IncomingPacketsWithErrors, counts.OutgoingPacketsWithErrors, counts.IncomingPacketsDiscarded,
                OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? counts.OutgoingPacketsDiscarded : 0));
        }
        var ports = new AgentPortsDto(DateTimeOffset.UtcNow, Environment.TickCount64 / 1000, [.. list.OrderBy(p => p.Type switch { Ethernet or Wifi => 0, Loopback => 2, _ => 1 }).Take(Max)], Load(processes));
        return new(true, $"{ports.Interfaces!.Count} Schnittstellen", JsonSerializer.Serialize(ports));
    }

    /// <summary>Auslastung und Speicherplatz. Lüfter und Temperatur verrät Windows ohne eigene Treiber nicht.</summary>
    private static DeviceLoadDto Load(ProcessActions processes)
    {
        SystemLoadDto? load = null;
        if (processes.List() is { Ok: true, Output: { } json })
            try { load = JsonSerializer.Deserialize<ProcessSnapshot>(json, JsonSerializerOptions.Web)?.Load; }
            catch (JsonException) { }
        List<VolumeDto> volumes = [];
        foreach (var drive in DriveInfo.GetDrives())
            try { if (drive is { DriveType: DriveType.Fixed, IsReady: true, TotalSize: > 0 }) volumes.Add(new(drive.Name.TrimEnd('\\'), drive.TotalSize, drive.TotalFreeSpace)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(load?.Cpu, load?.MemoryUsed, load?.MemoryTotal, null, volumes);
    }

    /// <summary>FNV-1a über den Namen, so wie im Go-Agent. Damit bleibt die Nummer nach einem Neustart und nach dem Wechsel des Agents gleich.</summary>
    internal static int Number(string name)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(name)) hash = (hash ^ b) * 16777619u;
        return (int)(hash & 0x7fffffff);
    }
}
