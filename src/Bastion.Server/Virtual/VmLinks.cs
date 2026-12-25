using System.Collections.Concurrent;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Virtual;

/// <summary>Gelesene Angaben je Host und Gerät. Neu gelesen wird erst, wenn ein neuer Stand vorliegt.</summary>
public sealed class VmLinkCache
{
    internal ConcurrentDictionary<(Guid Host, string Kind), (DateTimeOffset At, string Name, List<HostGuest> Guests)> Hosts { get; } = new();
    internal ConcurrentDictionary<Guid, (DateTimeOffset? At, string? MachineId, List<string> Macs)> Devices { get; } = new();
}

/// <summary>VMs und Geräte eines Kunden.</summary>
/// <param name="ByDevice">Geräte mit eindeutiger oder von Hand gewählter VM.</param>
public sealed record CustomerGuests(IReadOnlyList<GuestGroup> Groups, IReadOnlyDictionary<Guid, GuestGroup> ByDevice, IReadOnlyDictionary<Guid, string> Names, IReadOnlyDictionary<Guid, GuestChoice> Choices)
{
    public static readonly CustomerGuests None = new([], new Dictionary<Guid, GuestGroup>(), new Dictionary<Guid, string>(), new Dictionary<Guid, GuestChoice>());

    /// <summary>Geräte zu den Gästen eines Hosts, Schlüssel ist die Kennung aus dessen Liste.</summary>
    public Dictionary<string, (Guid Id, string Name)> DevicesOn(Guid host)
        => ByDevice.SelectMany(d => d.Value.All.Where(g => g.HostId == host).Select(g => (g.Id, Device: d.Key)))
            .DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => (x.Device, Names.GetValueOrDefault(x.Device, "")));
}

/// <summary>Verknüpfung zwischen einem Gerät und seiner VM auf einem Hyper-V- oder Proxmox-Host desselben Kunden (ab 0.76.1).</summary>
public sealed class VmLinks(BastionDbContext db, VmLinkCache cache)
{
    private static readonly string[] Kinds = [AgentActions.HyperVList, AgentActions.HyperVDetails, AgentActions.ProxmoxList, AgentActions.ProxmoxDetails];

    public async Task<CustomerGuests> ForAsync(Guid? customer, CancellationToken ct)
    {
        if (customer is null) return CustomerGuests.None;
        var (guests, shown) = await ReadAsync(db.Agents.Where(a => a.Site!.CustomerId == customer), ct);
        if (guests.Count == 0) return CustomerGuests.None;

        var rows = await db.Agents.AsNoTracking().Where(a => a.Site!.CustomerId == customer).Select(a => new { a.Id, a.Hostname, a.LastInventoryUtc }).ToListAsync(ct);
        var stale = rows.Where(r => !cache.Devices.TryGetValue(r.Id, out var known) || known.At != r.LastInventoryUtc).Select(r => r.Id).ToList();
        foreach (var part in stale.Chunk(200))
            foreach (var a in await db.Agents.AsNoTracking().Where(a => part.Contains(a.Id)).Select(a => new { a.Id, a.LastInventoryUtc, a.HardwareJson, a.NetworkJson }).ToListAsync(ct))
            {
                var hardware = Json<HardwareDto>(a.HardwareJson, JsonSerializerOptions.Web);
                var macs = (hardware?.Adapters?.Select(n => n.Mac) ?? []).Concat(Json<List<NetworkAdapterDto>>(a.NetworkJson, JsonSerializerOptions.Default)?.Select(n => (string?)n.Mac) ?? []);
                cache.Devices[a.Id] = (a.LastInventoryUtc, VmGuests.Machine(hardware?.Firmware?.MachineId), VmGuests.Macs(macs));
            }
        var groups = VmGuests.Group(guests);
        var choices = await db.VmLinks.AsNoTracking().Where(l => db.Agents.Any(a => a.Id == l.AgentId && a.Site!.CustomerId == customer))
            .Select(l => new GuestChoice(l.AgentId, l.HostId, l.Kind, l.GuestId, l.GuestName)).ToListAsync(ct);
        var devices = rows.Where(r => cache.Devices.ContainsKey(r.Id)).Select(r => new GuestDevice(r.Id, r.Hostname, cache.Devices[r.Id].MachineId, cache.Devices[r.Id].Macs)).ToList();
        var matched = VmGuests.Match(groups, devices, choices);
        return new(groups.Select(g => Shown(g, shown)).ToList(), matched.ToDictionary(m => m.Key, m => Shown(m.Value, shown)), rows.ToDictionary(r => r.Id, r => r.Hostname), choices.ToDictionary(c => c.DeviceId));
    }

    /// <summary>Alle Gäste, deren Host der Benutzer mit dem Recht für Hyper-V bzw. Proxmox sehen darf, je Kunde. Für die Suche.</summary>
    public async Task<List<(string? Customer, List<HostGuest> Guests)>> GuestsAsync(EffectiveAccess access, CancellationToken ct)
    {
        var result = new List<(string?, List<HostGuest>)>();
        var devices = UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView);
        foreach (var (kind, permission) in new[] { (VmGuests.HyperV, Permissions.HyperVView), (VmGuests.Proxmox, Permissions.ProxmoxView) })
        {
            if (!access.HasAny(permission)) continue;
            var hosts = UserAccess.FilterDevices(devices, access, permission);
            var (guests, names) = await ReadAsync(hosts, ct, kind);
            if (guests.Count == 0) continue;
            var ids = names.Keys.ToList();
            var customers = await hosts.Where(a => ids.Contains(a.Id)).Select(a => new { a.Id, Customer = a.Site == null ? null : a.Site.Customer!.Name }).ToDictionaryAsync(a => a.Id, a => a.Customer, ct);
            result.AddRange(guests.GroupBy(g => customers.GetValueOrDefault(g.HostId)).Select(c => (c.Key, c.ToList())));
        }
        return result;
    }

    /// <summary>Gäste dieser Hosts und wie die Hosts in Bastion heißen. Verglichen wird mit ihrem echten Namen, der kann ein anderer sein.</summary>
    private async Task<(List<HostGuest> Guests, Dictionary<Guid, string> Names)> ReadAsync(IQueryable<AgentEntity> hosts, CancellationToken ct, string? only = null)
    {
        var states = await db.AgentSnapshots.AsNoTracking().Where(s => Kinds.Contains(s.Kind))
            .Join(hosts, s => s.AgentId, a => a.Id, (s, a) => new { s.AgentId, s.Kind, s.AtUtc, a.Hostname, System = a.SystemHostname ?? a.Hostname }).ToListAsync(ct);
        var guests = new List<HostGuest>();
        foreach (var (kind, list, details) in new[] { (VmGuests.HyperV, AgentActions.HyperVList, AgentActions.HyperVDetails), (VmGuests.Proxmox, AgentActions.ProxmoxList, AgentActions.ProxmoxDetails) }.Where(k => only is null || k.Item1 == only))
            foreach (var host in states.Where(s => s.Kind == list || s.Kind == details).GroupBy(s => s.AgentId))
            {
                var (at, name) = (host.Max(s => s.AtUtc), host.First().System);
                if (!cache.Hosts.TryGetValue((host.Key, kind), out var known) || known.At != at || known.Name != name)
                {
                    var data = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == host.Key && (s.Kind == list || s.Kind == details)).ToDictionaryAsync(s => s.Kind, s => s.DataJson, ct);
                    cache.Hosts[(host.Key, kind)] = known = (at, name, VmGuests.Read(host.Key, name, at, kind, data.GetValueOrDefault(list), data.GetValueOrDefault(details)));
                }
                guests.AddRange(known.Guests);
            }
        return (guests, states.DistinctBy(s => s.AgentId).ToDictionary(s => s.AgentId, s => s.Hostname));
    }

    private static GuestGroup Shown(GuestGroup g, Dictionary<Guid, string> names) => g with { Best = g.Best with { Host = names.GetValueOrDefault(g.Best.HostId, g.Best.Host) } };

    /// <summary>Speichert die Auswahl von Hand. Null = wieder selbst erkennen, leere Art = keine Verknüpfung. Eine VM gehört höchstens einem Gerät.</summary>
    public async Task ChooseAsync(Guid device, GuestChoice? choice, CancellationToken ct)
    {
        await db.VmLinks.Where(l => l.AgentId == device).ExecuteDeleteAsync(ct);
        if (choice is null) return;
        var (host, kind, guest) = (choice.HostId, choice.Kind, choice.GuestId);
        if (kind.Length > 0) await db.VmLinks.Where(l => l.Kind == kind && l.HostId == host && l.GuestId == guest).ExecuteDeleteAsync(ct);
        db.VmLinks.Add(new() { AgentId = device, HostId = choice.HostId, Kind = choice.Kind, GuestId = choice.GuestId, GuestName = choice.GuestName });
        await db.SaveChangesAsync(ct);
    }

    private static T? Json<T>(string? json, JsonSerializerOptions options) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, options); }
        catch (JsonException) { return null; }
    }
}
