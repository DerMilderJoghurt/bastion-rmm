using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Discovery;

/// <summary>Letzter Scan eines Geräts, wie er in der Datenbank steht.</summary>
/// <param name="Known">Alles, was je gefunden wurde (MAC, sonst IP), und wann zum ersten Mal.</param>
/// <param name="New">Davon in diesem Scan zum ersten Mal dabei. Beim allerersten Scan leer, sonst wäre alles neu.</param>
public sealed record StoredScan(NetScanDto Scan, Dictionary<string, DateTimeOffset> Known, IReadOnlyList<string> New);

/// <summary>Zeile der Seite „Netzwerkscan“.</summary>
public sealed record ScanRow(string Ip, string? Mac, string? Name, string? Vendor, bool RandomMac, string? Kind, IReadOnlyList<int> Ports,
    bool Self, bool Gateway, bool New, Guid? AgentId, string? AgentName, string DeviceKind = "", Guid? NetworkId = null, string? NetworkName = null);

/// <summary>Netzwerkscans am Gerät (ab 0.65.0): speichern, was der Agent gefunden hat, und um Hersteller, Art und bekannte Geräte ergänzen.</summary>
public static partial class NetworkScans
{
    private const int MaxHosts = 2 * ScanRanges.MaxAddresses, MaxKnown = 5000, MaxPorts = 128;

    /// <summary>Art, unter der eigene IP-Bereiche und zusätzliche Ports eines Geräts gespeichert sind.</summary>
    private const string RangesKind = "net.scan.ranges";

    /// <summary>Eigene IP-Bereiche und Ports, die Bastion sich je Gerät merkt.</summary>
    /// <param name="Text">Leer = nur das Netz des Geräts.</param>
    /// <param name="Local">Das Netz des Geräts zusätzlich durchsuchen.</param>
    /// <param name="Ports">Ports zusätzlich zu denen aus den Einstellungen.</param>
    public sealed record Choice(string Text = "", bool Local = true, string Ports = "");

    public static async Task<Choice> LoadChoiceAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == RangesKind).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        try { return json is null ? new() : JsonSerializer.Deserialize<Choice>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static Task SaveChoiceAsync(BastionDbContext db, Guid agentId, Choice choice, CancellationToken ct)
        => SnapshotStore.SaveAsync(db, agentId, RangesKind, JsonSerializer.Serialize(choice), DateTimeOffset.UtcNow, ct);

    [GeneratedRegex("^([0-9A-F]{2}:){5}[0-9A-F]{2}$")] private static partial Regex Mac();

    public static async Task<StoredScan?> LoadAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
    {
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == AgentActions.NetScan).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        try { return json is null ? null : JsonSerializer.Deserialize<StoredScan>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Kommt vom Agent, sobald er fertig ist, und noch einmal, wenn die offene Seite nachfragt. Gespeichert wird jeder Scan einmal.</summary>
    public static async Task<StoredScan?> SaveAsync(BastionDbContext db, Guid agentId, NetScanDto scan, CancellationToken ct)
    {
        var previous = await LoadAsync(db, agentId, ct);
        if (scan.FinishedUtc is null || scan.Error is not null || previous?.Scan.Id == scan.Id) return previous;
        var stored = Merge(previous, Clean(scan), DateTimeOffset.UtcNow);
        await SnapshotStore.SaveAsync(db, agentId, AgentActions.NetScan, JsonSerializer.Serialize(stored), DateTimeOffset.UtcNow, ct);
        return stored;
    }

    internal static string Key(NetScanHostDto host) => host.Mac ?? host.Ip;

    internal static StoredScan Merge(StoredScan? previous, NetScanDto scan, DateTimeOffset now)
    {
        var known = new Dictionary<string, DateTimeOffset>(previous?.Known ?? []);
        var added = scan.Hosts.Select(Key).Distinct().Where(k => known.TryAdd(k, now)).ToList();
        if (known.Count > MaxKnown)
        {
            var present = scan.Hosts.Select(Key).ToHashSet();
            known = known.OrderByDescending(k => present.Contains(k.Key)).ThenByDescending(k => k.Value).Take(MaxKnown).ToDictionary();
        }
        return new(scan, known, previous is null ? [] : added);
    }

    /// <summary>Namen vergeben die gefundenen Geräte selbst. Hier zählt nur, dass nichts Unmögliches gespeichert wird.</summary>
    internal static NetScanDto Clean(NetScanDto scan)
    {
        static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
        return scan with
        {
            Id = Clip(scan.Id, 64), Percent = 100, Networks = scan.Networks.Take(32).Select(n => Clip(n, 32)).ToList(),
            Hosts = scan.Hosts.Where(h => IPAddress.TryParse(h.Ip, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork).DistinctBy(h => h.Ip).Take(MaxHosts)
                .Select(h => h with
                {
                    Mac = h.Mac is not null && Mac().IsMatch(h.Mac) ? h.Mac : null, Name = string.IsNullOrWhiteSpace(h.Name) ? null : Clip(h.Name.Trim(), 253),
                    Ports = h.Ports.Where(p => p is > 0 and <= 65535).Distinct().Order().Take(MaxPorts).ToList(),
                }).ToList(),
        };
    }

    /// <summary>Welche gefundenen Geräte schon einen Agent haben, zeigt ihre MAC-Adresse. Gesucht wird nur beim selben Kunden.</summary>
    public static async Task<IReadOnlyList<ScanRow>> RowsAsync(BastionDbContext db, AgentEntity device, StoredScan stored, CancellationToken ct)
    {
        var customer = device.Site?.CustomerId;
        var agents = await db.Agents.AsNoTracking().Where(a => (a.Site == null ? null : (Guid?)a.Site.CustomerId) == customer)
            .OrderBy(a => a.LastSeenUtc).Select(a => new { a.Id, a.Hostname, a.NetworkJson }).ToListAsync(ct);
        var byMac = new Dictionary<string, (Guid Id, string Name)>();
        foreach (var a in agents)
            foreach (var mac in MacsOf(a.NetworkJson)) byMac[mac] = (a.Id, a.Hostname);
        // Schon als Netzwerkgerät angelegt: gleiche MAC-Adresse oder gleiche IP.
        var network = customer is null ? [] : await db.NetworkDevices.AsNoTracking().Where(d => d.CustomerId == customer).Select(d => new { d.Id, d.Name, d.Host, d.Ip, d.Mac }).ToListAsync(ct);
        return Rows(stored, byMac, (device.Id, device.Hostname)).Select(r =>
        {
            var own = network.FirstOrDefault(d => d.Mac is not null && d.Mac == r.Mac) ?? network.FirstOrDefault(d => (d.Ip ?? d.Host) == r.Ip && (d.Mac is null || r.Mac is null));
            return r with { DeviceKind = NetworkDevices.NetworkDeviceKinds.FromScan(r.Kind), NetworkId = own?.Id, NetworkName = own?.Name };
        }).ToList();
    }

    internal static IReadOnlyList<ScanRow> Rows(StoredScan stored, IReadOnlyDictionary<string, (Guid Id, string Name)> byMac, (Guid Id, string Name) self)
    {
        var added = stored.New.ToHashSet();
        return stored.Scan.Hosts.OrderBy(h => NetPrefix.ToNumber(IPAddress.Parse(h.Ip))).Select(h =>
        {
            (Guid Id, string Name)? agent = h.Self ? self : h.Mac is not null && byMac.TryGetValue(h.Mac, out var found) ? found : null;
            var vendor = MacVendors.Find(h.Mac);
            return new ScanRow(h.Ip, h.Mac, h.Name, vendor, h.Mac is not null && MacVendors.IsRandom(h.Mac), Kind(h, vendor), h.Ports, h.Self, h.Gateway,
                added.Contains(Key(h)), agent?.Id, agent?.Name);
        }).ToList();
    }

    private static IEnumerable<string> MacsOf(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? []).Select(n => n.Mac).Where(m => m is not null && !MacVendors.IsRandom(m)); }
        catch (JsonException) { return []; }
    }

    /// <summary>Vermutung aus Ports und Hersteller. Lieber nichts als etwas Falsches.</summary>
    internal static string? Kind(NetScanHostDto h, string? vendor)
    {
        bool Open(params int[] ports) => ports.All(h.Ports.Contains);
        bool By(params string[] names) => vendor is not null && names.Any(n => vendor.Contains(n, StringComparison.OrdinalIgnoreCase));
        if (h.Gateway) return "Router";
        if (Open(8006)) return "Proxmox";
        if (Open(9100) || Open(515) || Open(631) && !Open(445)) return "Drucker";
        if (By("Synology", "QNAP") || Open(5000, 5001) && !By("Apple")) return "NAS";
        if (Open(554)) return "Kamera";
        if (Open(53, 389, 445)) return "Domänencontroller";
        if (Open(135, 445) || Open(3389) || Open(5985)) return "Windows";
        if (By("Apple")) return "Apple-Gerät";
        if (Open(22)) return "Linux oder Netzwerkgerät";
        return null;
    }
}
