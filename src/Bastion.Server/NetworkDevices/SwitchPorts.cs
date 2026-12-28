using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Discovery;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Geräte hinter einem Anschluss eines Switches.</summary>
/// <param name="Index">Nummer der Schnittstelle wie in SNMP.</param>
/// <param name="Count">Wie viele es wirklich sind. Hinter einer Verbindung zu einem anderen Switch hängen viele, dort steht nur ein Teil in der Liste.</param>
public sealed record PortMacs(int Index, IReadOnlyList<string> Macs, int Count);

/// <summary>Liest aus den SNMP-Werten eines Switches, welche MAC-Adresse er an welchem Anschluss gelernt hat (ab 0.83.0).</summary>
public static class SwitchPorts
{
    public const int MaxMacs = 64;
    private const string Bridge = "1.3.6.1.2.1.17.4.3.1.", BridgeQ = "1.3.6.1.2.1.17.7.1.2.2.1.", PortIndex = "1.3.6.1.2.1.17.1.4.1.2.";

    public static IReadOnlyList<PortMacs> Read(IEnumerable<SnmpValueDto> values)
    {
        var (index, port, own) = (new Dictionary<int, int>(), new Dictionary<string, HashSet<int>>(), new HashSet<string>());
        foreach (var v in values)
        {
            if (!v.Oid.StartsWith("1.3.6.1.2.1.17.", StringComparison.Ordinal) || !int.TryParse(v.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) continue;
            if (v.Oid.StartsWith(PortIndex, StringComparison.Ordinal)) { if (int.TryParse(v.Oid.AsSpan(PortIndex.Length), out var bridge)) index[bridge] = number; continue; }
            // Mit VLANs steht vor der MAC-Adresse noch die Nummer der Tabelle.
            var (rest, skip) = v.Oid.StartsWith(Bridge, StringComparison.Ordinal) ? (v.Oid[Bridge.Length..], 1) : v.Oid.StartsWith(BridgeQ, StringComparison.Ordinal) ? (v.Oid[BridgeQ.Length..], 2) : ("", 0);
            var parts = rest.Split('.');
            if (skip == 0 || parts.Length != skip + 6 || MacOf(parts.AsSpan(skip)) is not { } mac) continue;
            if (parts[0] == "2" && number > 0) (port.TryGetValue(mac, out var set) ? set : port[mac] = []).Add(number);
            // 4 heißt: eigene Adresse des Switches.
            if (parts[0] == "3" && number == 4) own.Add(mac);
        }
        return [.. port.Where(p => !own.Contains(p.Key)).SelectMany(p => p.Value.Select(b => (Index: index.GetValueOrDefault(b, b), Mac: p.Key))).Distinct().GroupBy(p => p.Index, p => p.Mac).OrderBy(g => g.Key)
            .Select(g => new PortMacs(g.Key, [.. g.Order(StringComparer.Ordinal).Take(MaxMacs)], g.Count()))];
    }

    private static string? MacOf(ReadOnlySpan<string> parts)
    {
        Span<byte> bytes = stackalloc byte[6];
        for (var i = 0; i < 6; i++) if (!byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out bytes[i])) return null;
        // Das niedrigste Bit steht für Adressen an viele, die gehören keinem Gerät.
        return (bytes[0] & 1) != 0 || bytes.IndexOfAnyExcept((byte)0) < 0 ? null : string.Join(':', bytes.ToArray().Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
    }

    public static string? Json(IEnumerable<SnmpValueDto> values) => Read(values) is { Count: > 0 } list ? JsonSerializer.Serialize(list) : null;
    public static IReadOnlyList<PortMacs> Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<PortMacs>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Was an welchem Anschluss hängt, aus den SNMP-Werten oder aus der Bridge eines MikroTik.</summary>
    /// <param name="only">null = alle Geräte.</param>
    public static async Task<List<(Guid Device, IReadOnlyList<PortMacs> Ports)>> AllAsync(BastionDbContext db, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        var list = (await db.SnmpWalks.AsNoTracking().Where(w => w.MacsJson != null && (only == null || only.Contains(w.DeviceId))).Select(w => new { w.DeviceId, w.MacsJson }).ToListAsync(ct))
            .Select(w => (Device: w.DeviceId, Ports: Parse(w.MacsJson))).Where(w => w.Ports.Count > 0).ToList();
        var known = list.Select(w => w.Device).ToHashSet();
        foreach (var r in await db.MikroTiks.AsNoTracking().Where(m => m.DataJson != null && !known.Contains(m.DeviceId) && (only == null || only.Contains(m.DeviceId))).Select(m => new { m.DeviceId, m.DataJson, Interfaces = m.Device!.DataJson }).ToListAsync(ct))
            if (MikroTik.MikroTikState.Parse(r.DataJson) is { } state && Router(state, NetworkDeviceData.Parse(r.Interfaces)) is { Count: > 0 } ports) list.Add((r.DeviceId, ports));
        return list;
    }

    private static List<PortMacs> Router(MikroTik.MikroTikState state, NetworkDeviceData? data)
    {
        var index = (data?.Interfaces ?? []).DistinctBy(i => i.Name).ToDictionary(i => i.Name, i => i.Index, StringComparer.OrdinalIgnoreCase);
        return [.. MikroTik.RosFacts.Ports(state).Where(p => index.ContainsKey(p.Key)).Select(p => (Index: index[p.Key], Macs: p.Distinct().ToList())).Select(p => new PortMacs(p.Index, [.. p.Macs.Take(MaxMacs)], p.Macs.Count))];
    }

    /// <summary>Für die Karte „Schnittstellen“, null = das Gerät nennt nichts.</summary>
    public static async Task<IReadOnlyDictionary<int, PortUse>?> UsesAsync(BastionDbContext db, KnownDevices known, NetworkDeviceEntity device, CancellationToken ct)
    {
        if ((await AllAsync(db, [device.Id], ct)).FirstOrDefault().Ports is not { Count: > 0 } ports) return null;
        var names = await known.ForAsync(db, device.CustomerId, ct);
        return ports.ToDictionary(p => p.Index, p => new PortUse([.. p.Macs.Select(m => (Mac: m, Known: names.ByMac(m))).OrderBy(m => m.Known is null).Select(m => (m.Known?.Name ?? (MacVendors.Find(m.Mac) is { } vendor ? $"{m.Mac} ({vendor})" : m.Mac), m.Known?.Url)).Distinct()], p.Count));
    }

    /// <summary>An welchem Anschluss welches Switches jede MAC-Adresse hängt. Mehrere Switches sehen dasselbe Gerät, es steckt dort, wo die wenigsten dahinter sind.</summary>
    public static async Task<Dictionary<string, string>> PlacesAsync(BastionDbContext db, IReadOnlyList<NetworkDeviceEntity> devices, CancellationToken ct)
    {
        var ids = devices.Select(d => d.Id).ToList();
        var best = new Dictionary<string, (int Count, string Text)>();
        foreach (var w in await AllAsync(db, ids, ct))
        {
            var device = devices.First(d => d.Id == w.Device);
            var names = (NetworkDeviceData.Parse(device.DataJson)?.Interfaces ?? []).DistinctBy(i => i.Index).ToDictionary(i => i.Index, i => i.Alias is { Length: > 0 } alias && alias != i.Name ? $"{i.Name} ({alias})" : i.Name);
            foreach (var p in w.Ports)
                foreach (var mac in p.Macs)
                    if (!best.TryGetValue(mac, out var known) || p.Count < known.Count) best[mac] = (p.Count, $"{device.Name}, {names.GetValueOrDefault(p.Index) ?? $"Anschluss {p.Index}"}");
        }
        return best.ToDictionary(b => b.Key, b => b.Value.Text);
    }

    /// <summary>Handys würfeln ihre Adresse aus, sie sind daran nicht wiederzuerkennen.</summary>
    public static bool IsRandom(string mac) => mac.Length >= 2 && byte.TryParse(mac.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b) && (b & 2) != 0;
}

/// <summary>Ein Gerät, das Bastion kennt oder ein Netzwerkscan gefunden hat.</summary>
/// <param name="Url">null = steht nur im Netzwerkscan.</param>
public sealed record KnownDevice(string Name, string? Mac, string? Ip, Guid? Site, string? Url, Guid? Id);

/// <summary>Namen zu MAC- und IP-Adressen eines Kunden, für Checks, Schnittstellen und Topologie.</summary>
public sealed class KnownDevices(TimeProvider time)
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset At, List)> _lists = new();

    public sealed class List(IReadOnlyList<KnownDevice> all)
    {
        private readonly Dictionary<string, KnownDevice> _macs = all.Where(d => d.Mac is not null).GroupBy(d => d.Mac!).ToDictionary(g => g.Key, g => g.First());
        private readonly ILookup<string, KnownDevice> _ips = all.Where(d => d.Ip is not null).ToLookup(d => d.Ip!);
        private readonly ILookup<string, KnownDevice> _names = all.Where(d => d.Url is not null).ToLookup(d => d.Name.Split('.')[0], StringComparer.OrdinalIgnoreCase);
        /// <summary>Nur eigene Geräte in Bastion. Gibt es den Namen mehrfach, zählt der eigene Standort.</summary>
        public KnownDevice? ByName(string name, Guid? site) => _names[name.Split('.')[0]].FirstOrDefault(d => d.Site == site) ?? (_names[name.Split('.')[0]].Select(d => d.Id).Distinct().Count() == 1 ? _names[name.Split('.')[0]].First() : null);
        public KnownDevice? ByMac(string mac) => _macs.GetValueOrDefault(mac);
        /// <summary>Dieselbe Adresse gibt es an jedem Standort, deshalb zählt zuerst der eigene.</summary>
        public KnownDevice? ByIp(string ip, Guid? site) => _ips[ip].FirstOrDefault(d => d.Site == site) ?? (_ips[ip].Select(d => d.Site).Distinct().Count() == 1 ? _ips[ip].First() : null);
    }

    public async Task<List> ForAsync(BastionDbContext db, Guid? customer, CancellationToken ct)
    {
        if (customer is not { } id) return new([]);
        var now = time.GetUtcNow();
        if (_lists.TryGetValue(id, out var known) && now - known.At < Keep) return known.Item2;
        List<KnownDevice> list = [];
        var agents = await db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == id && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.Hostname, a.SiteId, a.HardwareJson, a.NetworkJson }).ToListAsync(ct);
        foreach (var a in agents)
        {
            var url = $"/devices/{a.Id}";
            foreach (var n in Read<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web)?.Adapters ?? [])
            {
                if (Topology.TopologyBuilder.IsVirtual(n)) continue;
                list.Add(new(a.Hostname, Mac(n.Mac), n.Up ? n.Addresses.FirstOrDefault(DeviceOverview.IsPrivateV4) : null, a.SiteId, url, a.Id));
            }
            foreach (var n in Read<List<NetworkAdapterDto>>(a.NetworkJson, null) ?? []) if (n.Up) list.Add(new(a.Hostname, Mac(n.Mac), n.IPv4.FirstOrDefault(DeviceOverview.IsPrivateV4), a.SiteId, url, a.Id));
        }
        foreach (var d in await db.NetworkDevices.AsNoTracking().Where(d => d.CustomerId == id).Select(d => new { d.Id, d.Name, d.Mac, d.Ip, d.Host, d.SiteId }).ToListAsync(ct))
            list.Add(new(d.Name, Mac(d.Mac), d.Ip ?? d.Host, d.SiteId, $"/network-devices/{d.Id}", d.Id));
        var sites = agents.ToDictionary(a => a.Id, a => a.SiteId);
        var scanners = sites.Keys.ToList();
        foreach (var row in await db.AgentSnapshots.AsNoTracking().Where(s => s.Kind == AgentActions.NetScan && scanners.Contains(s.AgentId)).Select(s => new { s.AgentId, s.DataJson }).ToListAsync(ct))
            foreach (var h in Read<StoredScan>(row.DataJson, null)?.Scan.Hosts ?? [])
                if (h.Name is { Length: > 0 } name) list.Add(new(name.Split('.')[0], Mac(h.Mac), h.Ip, sites.GetValueOrDefault(row.AgentId), null, null));
        var result = new List(list);
        _lists[id] = (now, result);
        return result;
    }

    private static string? Mac(string? mac) => mac is { Length: 17 } ? mac.ToUpperInvariant().Replace('-', ':') : null;
    private static T? Read<T>(string? json, JsonSerializerOptions? options) where T : class
    {
        try { return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException) { return null; }
    }
}
