using System.Globalization;
using System.Text;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>
/// Namen, die Bastion im VPN selbst vergibt: server01.kunde.bastion.internal (ab 0.65.0). Damit sind Geräte auch dort über ihren Namen
/// erreichbar, wo es beim Kunden keinen DNS-Server mit den Namen gibt.
/// </summary>
/// <param name="Zone">kunde.bastion.internal</param>
/// <param name="Hosts">Name ohne Zone → IPv4-Adressen</param>
/// <param name="Own">Voller Name des Geräts, zu dem das VPN geht.</param>
public sealed record ConnectNames(string Zone, IReadOnlyDictionary<string, IReadOnlyList<string>> Hosts, string? Own)
{
    public const string Root = "bastion.internal", WithoutCustomer = "geraete";
    public const int MaxHosts = 1000;

    internal sealed record Host(Guid Id, string Name, string? NetworkJson);

    public static async Task<ConnectNames?> LoadAsync(BastionDbContext db, Guid agentId, bool network, CancellationToken ct, IReadOnlyList<NetPrefix>? extra = null)
    {
        var device = await db.Agents.AsNoTracking().Where(a => a.Id == agentId)
            .Select(a => new { a.SiteId, a.LastRemoteIp, CustomerId = a.Site == null ? null : (Guid?)a.Site.CustomerId }).FirstOrDefaultAsync(ct);
        if (device is null) return null;
        // Geräte an anderen Standorten sind durch dieses VPN nicht zu erreichen, ihre Adressen könnten hier sogar jemand anderem gehören.
        var hosts = db.Agents.AsNoTracking().Where(a => a.Id == agentId);
        if (network)
            hosts = db.Agents.AsNoTracking().Where(a => a.Id == agentId || (a.Site == null ? null : (Guid?)a.Site.CustomerId) == device.CustomerId
                && (device.SiteId != null && a.SiteId == device.SiteId || device.LastRemoteIp != null && a.LastRemoteIp == device.LastRemoteIp));
        var found = await hosts.OrderByDescending(a => a.Id == agentId).ThenByDescending(a => a.LastSeenUtc).Take(MaxHosts)
            .Select(a => new Host(a.Id, a.SystemHostname ?? a.Hostname, a.NetworkJson)).ToListAsync(ct);
        // Was in einem weiteren Netz steht, ist über dieses VPN genauso zu erreichen, auch an einem anderen Standort des Kunden.
        if (network && extra is { Count: > 0 } && device.CustomerId is { } customer)
        {
            var known = found.Select(h => h.Id).ToHashSet();
            var others = await db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == customer).OrderByDescending(a => a.LastSeenUtc).Take(MaxHosts)
                .Select(a => new Host(a.Id, a.SystemHostname ?? a.Hostname, a.NetworkJson)).ToListAsync(ct);
            found.AddRange(others.Where(h => !known.Contains(h.Id) && Addresses(h.NetworkJson).Any(ip => System.Net.IPAddress.TryParse(ip, out var a) && extra.Any(n => n.ContainsHost(a)))).Take(MaxHosts - found.Count));
        }
        var customers = device.CustomerId is null ? [] : await db.Customers.AsNoTracking().OrderBy(c => c.CreatedUtc).ThenBy(c => c.Id).Select(c => new { c.Id, c.Name }).ToListAsync(ct);
        return Build(CustomerLabel(customers.Select(c => (c.Id, c.Name)), device.CustomerId), found, agentId);
    }

    /// <summary>Heißen zwei Kunden gleich, bekommt der später angelegte eine Nummer: Beide VPNs können gleichzeitig offen sein.</summary>
    internal static string CustomerLabel(IEnumerable<(Guid Id, string Name)> customers, Guid? id)
    {
        var used = new HashSet<string> { WithoutCustomer };
        foreach (var c in customers)
        {
            var label = Unique(used, Label(c.Name) ?? "kunde");
            if (c.Id == id) return label;
        }
        return WithoutCustomer;
    }

    /// <summary>Das erste Gerät mit einem Namen behält ihn, weitere bekommen eine Nummer.</summary>
    internal static ConnectNames Build(string customer, IEnumerable<Host> found, Guid own)
    {
        var used = new HashSet<string>();
        var hosts = new Dictionary<string, IReadOnlyList<string>>();
        string? ownName = null;
        foreach (var h in found)
        {
            var addresses = Addresses(h.NetworkJson);
            if (addresses.Count == 0 || Label(h.Name.Split('.')[0]) is not { } label) continue;
            hosts[label = Unique(used, label)] = addresses;
            if (h.Id == own) ownName = $"{label}.{customer}.{Root}";
        }
        return new($"{customer}.{Root}", hosts, ownName);
    }

    private static string Unique(HashSet<string> used, string label)
    {
        var name = label;
        for (var i = 2; !used.Add(name); i++) name = $"{label}-{i}";
        return name;
    }

    private static List<string> Addresses(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<NetworkAdapterDto>>(json) ?? []).Where(n => n.Up).SelectMany(n => n.IPv4)
                .Where(ip => !ip.StartsWith("169.254.", StringComparison.Ordinal) && !ip.StartsWith("127.", StringComparison.Ordinal)).Distinct().OrderByDescending(Agents.DeviceOverview.IsPrivateV4).Take(8).ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>„Müller &amp; Söhne GmbH“ → mueller-soehne-gmbh; null, wenn nichts übrig bleibt.</summary>
    internal static string? Label(string text)
    {
        var plain = text.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in plain)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var label = sb.Length > 50 ? sb.ToString(0, 50) : sb.ToString();
        label = label.Trim('-');
        return label.Length == 0 ? null : label;
    }
}
