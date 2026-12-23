using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Mögliches Ziel einer Portfreigabe.</summary>
/// <param name="Name">Name laut Bastion, sonst laut Router.</param>
/// <param name="Agent">Gerät mit Agent, dem die Adresse gehört.</param>
/// <param name="Monitor">Das überwachende Gerät selbst.</param>
public sealed record ForwardTarget(string Ip, string? Name, Guid? Agent, string? AgentVersion, bool Online, bool Monitor);

/// <summary>Aufeinanderfolgende Portfreigaben zum selben Ziel. Router führen jeden Port einzeln, gezeigt und entfernt werden sie zusammen.</summary>
public sealed record ForwardRange(Tr064ForwardDto First, int Count)
{
    public int LastExternal => First.ExternalPort + Count - 1;
    public string External => PortForwards.Ports(First.ExternalPort, Count);
    public string Internal => PortForwards.Ports(First.InternalPort, Count);
}

/// <summary>Ziele und Bereiche von Portfreigaben (ab 0.66.0).</summary>
public static class PortForwards
{
    /// <param name="Macs">Ohne Trennzeichen, groß geschrieben.</param>
    internal sealed record Owner(Guid Id, string Name, string? Version, Guid? Site, bool Online, IReadOnlyList<(string Ip, string Mac)> Addresses);

    public static string Ports(int first, int count) => count > 1 ? $"{first}-{first + count - 1}" : first.ToString();

    /// <summary>„443“ oder „5000-5010“.</summary>
    public static (int First, int Count)? Parse(string? text)
    {
        var parts = (text ?? "").Replace('–', '-').Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length is not (1 or 2) || Port(parts[0]) is not { } first || Port(parts[^1]) is not { } last || last < first) return null;
        return (first, last - first + 1);
    }

    private static int? Port(string text) => text.Length is > 0 and <= 5 && text.All(char.IsAsciiDigit) && int.Parse(text) is >= 1 and <= 65535 and var p ? p : null;

    /// <returns>Adresse eines einzelnen Geräts in üblicher Schreibweise oder null.</returns>
    public static string? Address(string? text)
        => text?.Count(c => c == '.') == 3 && IPAddress.TryParse(text.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            && ip.GetAddressBytes()[0] is not (0 or 127 or >= 224) ? ip.ToString() : null;

    public static IReadOnlyList<ForwardRange> Group(IEnumerable<Tr064ForwardDto> forwards)
    {
        var list = new List<ForwardRange>();
        foreach (var f in forwards.OrderBy(f => f.ExternalPort).ThenBy(f => f.Protocol, StringComparer.Ordinal))
        {
            // TCP und UDP wechseln sich in der Reihenfolge ab, darum nicht nur den letzten Eintrag ansehen.
            var i = list.FindLastIndex(r => r.Count < Tr064Actions.MaxRange && r.First with { ExternalPort = f.ExternalPort, InternalPort = f.InternalPort } == f
                && r.LastExternal + 1 == f.ExternalPort && r.First.InternalPort + r.Count == f.InternalPort);
            if (i < 0) list.Add(new(f, 1));
            else list[i] = list[i] with { Count = list[i].Count + 1 };
        }
        return list;
    }

    /// <param name="device">Mit geladenem Monitor.</param>
    public static async Task<IReadOnlyList<ForwardTarget>> TargetsAsync(BastionDbContext db, AgentConnectionTracker tracker, NetworkDeviceEntity device, Tr064Dto? router, string? extra, CancellationToken ct)
        => Targets(await OwnersAsync(db, tracker, device, ct), device.MonitorId, router, extra);

    private static async Task<List<Owner>> OwnersAsync(BastionDbContext db, AgentConnectionTracker tracker, NetworkDeviceEntity device, CancellationToken ct)
        => (await db.Agents.AsNoTracking().Where(a => a.Site != null && a.Site.CustomerId == device.CustomerId)
            .Select(a => new { a.Id, a.Hostname, a.AgentVersion, a.SiteId, a.NetworkJson }).ToListAsync(ct))
            .Select(a => new Owner(a.Id, a.Hostname, a.AgentVersion, a.SiteId, tracker.IsConnected(a.Id), Addresses(a.NetworkJson))).ToList();

    private static IReadOnlyList<(string, string)> Addresses(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try { return (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? []).Where(n => n.Up).SelectMany(n => n.IPv4.Select(ip => (ip, Plain(n.Mac)))).ToList(); }
        catch (JsonException) { return []; }
    }

    private static string Plain(string? mac) => string.Concat((mac ?? "").Where(char.IsAsciiHexDigit)).ToUpperInvariant();

    /// <param name="extra">Eingetippte Adresse, die der Router vielleicht nicht kennt.</param>
    internal static IReadOnlyList<ForwardTarget> Targets(IReadOnlyList<Owner> owners, Guid? monitor, Tr064Dto? router, string? extra)
    {
        var site = owners.FirstOrDefault(o => o.Id == monitor)?.Site;
        var hosts = (router?.Hosts ?? []).Where(h => Address(h.Ip) is not null).OrderByDescending(h => h.Active).DistinctBy(h => h.Ip).Select(h => (Ip: h.Ip!, h.Name, h.Mac)).ToList();
        if (Address(extra) is { } typed && hosts.All(h => h.Ip != typed)) hosts.Add((typed, null, null));
        return hosts.Select(h =>
        {
            // Dieselben Adressen gibt es an anderen Standorten oft noch einmal. Darum zählt die MAC-Adresse, und ohne sie nur der eigene Standort.
            var mac = Plain(h.Mac);
            var owner = owners.Where(o => o.Addresses.Any(a => a.Ip == h.Ip && (mac.Length > 0 ? a.Mac == mac : o.Id == monitor || o.Site == site && site is not null)))
                .OrderByDescending(o => o.Id == monitor).ThenByDescending(o => o.Online).FirstOrDefault();
            return new ForwardTarget(h.Ip, owner?.Name ?? h.Name, owner?.Id, owner?.Version, owner?.Online == true, owner is not null && owner.Id == monitor);
        }).OrderByDescending(t => t.Monitor).ThenBy(t => t.Name ?? t.Ip, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
