using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Geo;

/// <param name="Gateway">Router im eigenen Netz, für „unterwegs“.</param>
public sealed record MapDevice(Guid Id, string Name, string Os, bool Online, DeviceIcon Look, string Href, bool Net, string? Search, string? State)
{
    internal string? Ip { get; init; }
    internal string? Gateway { get; init; }
    internal bool Laptop { get; init; }
}

/// <summary>Ein Punkt auf der Karte.</summary>
/// <param name="Kind">site, customer (Netzwerkgeräte ohne Standort), device (eigener Ort), away (Notebook unterwegs) oder loose (nicht zugeordnet).</param>
/// <param name="Target">Wofür „Ort festlegen“ gilt: site oder device. null = hier lässt sich keiner festlegen.</param>
public sealed record MapPlace(string Key, string Kind, string Name, string? Customer, Guid? CustomerId, Guid? SiteId, double? Lat, double? Lon, string Place, string? Country, string? How, string? Target, Guid? TargetId, bool CanSet, bool CanSetDevices, GeoGuess? Auto, IReadOnlyList<MapDevice> Devices);
/// <summary>Was ohne den von Hand gesetzten Ort gelten würde. Der Dialog zeigt es als Kreis.</summary>
public sealed record GeoGuess(double Lat, double Lon, string Place, string How);

/// <summary>Welche Geräte wo stehen (ab 0.70.4), nur aus dem, was der Benutzer sehen darf.</summary>
public static class DeviceMap
{
    public static async Task<IReadOnlyList<MapPlace>> LoadAsync(BastionDbContext db, EffectiveAccess access, GeoData geo, AgentConnectionTracker tracker, OfflineSettings offline, CancellationToken ct)
    {
        var agents = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesViewMap).Where(a => a.RemovalRequestedUtc == null).WithoutInventory().ToListAsync(ct);
        var network = await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access).ToListAsync(ct);
        var siteIds = agents.Where(a => a.SiteId != null).Select(a => a.SiteId!.Value).ToHashSet();
        var customerIds = network.Select(d => d.CustomerId).ToHashSet();
        var sites = await db.Sites.AsNoTracking().Include(s => s.Customer).Where(s => siteIds.Contains(s.Id) || customerIds.Contains(s.CustomerId)).ToListAsync(ct);
        var only = await db.Sites.GroupBy(s => s.CustomerId).Where(g => g.Count() == 1).Select(g => g.Key).ToListAsync(ct);
        var customers = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var pins = (await db.GeoPins.AsNoTracking().ToListAsync(ct)).ToDictionary(p => (p.Scope, p.TargetId));
        var now = DateTimeOffset.UtcNow;
        var rules = geo.Rules;
        if (rules.Roaming)
        {
            // Den Router braucht nur die Erkennung unterwegs, er steht im Inventar.
            var hardware = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesViewMap).Where(a => a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.HardwareJson }).ToDictionaryAsync(a => a.Id, a => a.HardwareJson, ct);
            foreach (var a in agents) a.HardwareJson = hardware.GetValueOrDefault(a.Id);
        }

        MapDevice OfAgent(AgentEntity a)
        {
            var online = tracker.IsConnected(a.Id);
            var kind = NetworkDeviceKinds.ForAgent(a);
            return new(a.Id, a.Hostname, a.OsDescription, online, kind.View, $"/devices/{a.Id}", false, a.SystemHostname, DeviceState.For(a, online, false, now, offline.Current).Label)
            { Ip = DeviceOverview.PublicIpOf(a), Gateway = rules.Roaming ? DeviceOverview.GatewayOf(a) : null, Laptop = a.IsNotebook };
        }
        MapDevice OfNetwork(NetworkDeviceEntity d)
        {
            var kind = NetworkDeviceKinds.Find(d.Kind);
            var online = d.Online == true && d.MonitorId is { } m && tracker.IsConnected(m);
            return new(d.Id, d.Name, kind.Label, online, kind.View, NetworkDeviceLink.HrefOf(d.Id), true, d.Ip ?? d.Host, online ? "Online" : d.Online == false ? "Offline" : "Unbekannt");
        }
        var siteOf = agents.ToDictionary(a => a.Id, a => a.SiteId);
        Guid? SiteFor(NetworkDeviceEntity d)
        {
            if (d.SiteId is { } own) return own;
            var theirs = sites.Where(s => s.CustomerId == d.CustomerId).ToList();
            return d.MonitorId is { } m && siteOf.GetValueOrDefault(m) is { } near && theirs.Any(s => s.Id == near) ? near : (theirs.Find(s => s.IsHeadquarters) ?? theirs.FirstOrDefault())?.Id;
        }

        var devices = agents.Select(a => (Site: a.SiteId, Customer: (Guid?)null, Device: OfAgent(a))).Concat(network.Select(d => (Site: SiteFor(d), Customer: (Guid?)d.CustomerId, Device: OfNetwork(d)))).ToList();
        var places = new List<MapPlace>();
        GeoPoint? Pinned(string scope, Guid id) => pins.TryGetValue((scope, id), out var p) ? new(p.Lat, p.Lon, p.Place, p.Country, "manual") : null;
        static GeoGuess? Guess(GeoPoint? p) => p is null ? null : new(p.Lat, p.Lon, p.Place, p.How);
        MapPlace One(string kind, MapDevice d, GeoPoint at, GeoPoint? auto, string? customer, Guid? customerId, Guid? site)
            => new($"{kind}:{d.Id}", kind, d.Name, customer, customerId, site, at.Lat, at.Lon, at.Place, at.Country, at.How, "device", d.Id, access.Has(Permissions.DevicesEditSite, customerId), false, Guess(auto), [d]);

        foreach (var site in sites)
        {
            var here = devices.Where(d => d.Site == site.Id).Select(d => d.Device).ToList();
            if (here.Count == 0) continue;
            var customer = site.Customer!;
            // Der Anschluss, über den die meisten hinausgehen. Notebooks zählen nur, wenn sonst nichts da ist.
            var fixedOnes = here.Where(d => d.Ip is not null && !d.Laptop).ToList();
            var ip = (fixedOnes.Count > 0 ? fixedOnes : here.Where(d => d.Ip is not null).ToList()).GroupBy(d => d.Ip!).OrderByDescending(g => g.Count(d => d.Online)).ThenByDescending(g => g.Count()).FirstOrDefault()?.Key;
            var auto = (rules.Address ? geo.OfAddress(site.Address, site.Country.Length > 0 ? site.Country : customer.Country) ?? (site.IsHeadquarters || only.Contains(customer.Id) ? geo.OfAddress(AddressOf(customer), customer.Country) : null) : null)
                ?? (rules.Ip ? geo.OfIp(ip) : null);
            var at = Pinned("site", site.Id) ?? auto;

            foreach (var d in here.ToList())
            {
                var own = Pinned("device", d.Id);
                // Nur ein Gerät, das gerade verbunden ist: Eine alte Adresse sagt nichts, viele Anschlüsse bekommen jede Nacht eine neue.
                var away = own is null && rules.Roaming && rules.Ip && d is { Laptop: true, Online: true, Ip: not null } && fixedOnes.Count > 0 && here.All(o => o.Laptop || o.Ip != d.Ip)
                    && (d.Gateway is null || fixedOnes.All(o => o.Gateway != d.Gateway)) ? geo.OfIp(d.Ip) : null;
                if ((own ?? away) is not { } elsewhere) continue;
                here.Remove(d);
                places.Add(One(own is null ? "away" : "device", d, elsewhere, own is null ? null : at, customer.Name, customer.Id, site.Id));
            }
            if (here.Count > 0)
                places.Add(new($"site:{site.Id}", "site", site.Name, customer.Name, customer.Id, site.Id, at?.Lat, at?.Lon, at?.Place ?? "", at?.Country, at?.How, "site", site.Id, access.Has(Permissions.CustomersEditSites, customer.Id), access.Has(Permissions.DevicesEditSite, customer.Id), Guess(auto), Sort(here)));
        }
        // Netzwerkgeräte von Kunden ganz ohne Standort.
        foreach (var group in devices.Where(d => d.Site is null && d.Customer is not null).GroupBy(d => d.Customer!.Value))
        {
            var customer = customers[group.Key];
            var here = new List<MapDevice>();
            foreach (var (_, _, d) in group) if (Pinned("device", d.Id) is { } own) places.Add(One("device", d, own, null, customer.Name, customer.Id, null)); else here.Add(d);
            var at = rules.Address ? geo.OfAddress(AddressOf(customer), customer.Country) : null;
            if (here.Count > 0) places.Add(new($"customer:{customer.Id}", "customer", customer.Name, customer.Name, customer.Id, null, at?.Lat, at?.Lon, at?.Place ?? "", at?.Country, at?.How, null, null, false, access.Has(Permissions.DevicesEditSite, customer.Id), null, Sort(here)));
        }
        // Noch keinem Kunden zugeordnet: jedes für sich nach seiner Adresse, am selben Ort zusammen.
        var loose = new List<(MapDevice Device, GeoPoint? At)>();
        foreach (var (_, _, d) in devices.Where(d => d.Site is null && d.Customer is null))
            if (Pinned("device", d.Id) is { } own) places.Add(One("device", d, own, rules.Ip ? geo.OfIp(d.Ip) : null, null, null, null)); else loose.Add((d, rules.Ip ? geo.OfIp(d.Ip) : null));
        foreach (var group in loose.GroupBy(x => x.At is { } p ? $"{p.Lat:0.00}/{p.Lon:0.00}" : ""))
        {
            var at = group.First().At;
            var here = Sort([.. group.Select(x => x.Device)]);
            var single = here.Count == 1 ? here[0].Id : (Guid?)null;
            places.Add(new($"loose:{group.Key}", "loose", "Nicht zugeordnet", null, null, null, at?.Lat, at?.Lon, at?.Place ?? "", at?.Country, at?.How, single is null ? null : "device", single, single is not null && access.HasGlobal(Permissions.DevicesEditSite), single is null && access.HasGlobal(Permissions.DevicesEditSite), Guess(at), here));
        }
        return [.. places.OrderBy(p => p.Customer is null).ThenBy(p => p.Customer, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static string AddressOf(CustomerEntity c) => string.Join(", ", new[] { $"{c.Zip} {c.City}".Trim(), c.Country }.Where(x => x.Length > 0));
    private static List<MapDevice> Sort(List<MapDevice> list) => [.. list.OrderBy(d => d.Net).ThenBy(d => d.Look.Label != "Server").ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
}
