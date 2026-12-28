using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Netzwerkgeräte anlegen, ändern und entfernen. Es gelten die Geräterechte des Kunden.</summary>
public sealed class NetworkDeviceService(BastionDbContext db, NetworkDeviceSecrets secrets, NetworkDeviceMonitor monitor, SshReader ssh, MikroTik.RosClient routers, Vmware.VmwareService vmware, AgentConnectionTracker tracker, Checks.CheckService checks, AuditLog audit, TimeProvider time)
{
    /// <summary>Gerät mit Agent, das abfragen darf, samt Hinweis, wenn es das gerade nicht kann.</summary>
    public sealed record MonitorOption(Guid Id, string Name, string Site, bool Online, string? Note);
    public sealed record SiteOption(Guid Id, string Name);
    public sealed record CustomerOption(Guid Id, string Name, IReadOnlyList<SiteOption> Sites, IReadOnlyList<MonitorOption> Monitors);

    public static IQueryable<NetworkDeviceEntity> Filter(IQueryable<NetworkDeviceEntity> query, EffectiveAccess access, string permission = Permissions.DevicesViewNetdevices)
    {
        if (access.CustomerIds(permission) is not { } allowed) return query;
        var ids = allowed.ToList();
        return query.Where(d => ids.Contains(d.CustomerId));
    }

    /// <summary>Kunden, bei denen der Benutzer Geräte ändern darf, mit Standorten und möglichen überwachenden Geräten.</summary>
    public async Task<IReadOnlyList<CustomerOption>> OptionsAsync(EffectiveAccess access, CancellationToken ct, string right = Permissions.DevicesEditNetcreate)
    {
        var customers = await UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, right).OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, Sites = c.Sites.OrderByDescending(s => s.IsHeadquarters).ThenBy(s => s.Name).Select(s => new SiteOption(s.Id, s.Name)).ToList() }).ToListAsync(ct);
        var ids = customers.Select(c => c.Id).ToList();
        var agents = (await db.Agents.AsNoTracking().Where(a => a.Site != null && ids.Contains(a.Site.CustomerId) && a.RemovalRequestedUtc == null)
            .Select(a => new { a.Id, a.Hostname, a.AgentVersion, Site = a.Site!.Name, a.Site.CustomerId }).ToListAsync(ct)).ToLookup(a => a.CustomerId);
        return customers.Select(c => new CustomerOption(c.Id, c.Name, c.Sites, agents[c.Id]
            .Select(a => (Agent: a, Online: tracker.IsConnected(a.Id), Old: !AgentFeatures.Supports(a.AgentVersion, AgentFeatures.NetDeviceMinVersion)))
            .OrderBy(a => a.Old).ThenByDescending(a => a.Online).ThenBy(a => a.Agent.Hostname, StringComparer.OrdinalIgnoreCase)
            .Select(a => new MonitorOption(a.Agent.Id, a.Agent.Hostname, a.Agent.Site, a.Online, a.Old ? "Agent zu alt" : a.Online ? null : "offline")).ToList())).ToList();
    }

    /// <summary>Ein neues Gerät braucht ein anderes Recht als ein vorhandenes (ab 0.107.0).</summary>
    private static bool MayPlace(NetworkDeviceEntity device, Guid customer, EffectiveAccess access) => device.Id == Guid.Empty ? access.Has(Permissions.DevicesEditNetcreate, customer)
        : access.Has(Permissions.DevicesEditNetdetails, customer) || device.CustomerId == customer && access.Has(Permissions.DevicesEditNetlogin, customer);

    /// <summary>Was zu „Angaben ändern“ gehört. Alles andere führt zum Gerät selbst und braucht das Recht auf Adresse und Zugangsdaten.</summary>
    private static readonly HashSet<string> Details = [nameof(NetworkDeviceEntity.Name), nameof(NetworkDeviceEntity.Kind), nameof(NetworkDeviceEntity.CustomerId), nameof(NetworkDeviceEntity.SiteId), nameof(NetworkDeviceEntity.WebPort),
        nameof(NetworkDeviceEntity.WebScheme), nameof(NetworkDeviceEntity.AutoRefresh), nameof(NetworkDeviceEntity.RefreshMinutes), nameof(NetworkDeviceEntity.SnmpWalkMax), nameof(NetworkDeviceEntity.SnmpWalkVendor)];

    /// <summary>Fehlt für das, was sich geändert hat, ein Recht? Verglichen wird mit dem gespeicherten Stand.</summary>
    private string? Refused(NetworkDeviceEntity device, bool secret, EffectiveAccess access)
    {
        db.ChangeTracker.DetectChanges();
        var changed = db.Entry(device).Properties.Where(p => p.IsModified).ToList();
        var before = (Guid)db.Entry(device).Property(nameof(NetworkDeviceEntity.CustomerId)).OriginalValue!;
        var needed = changed.Select(p => Details.Contains(p.Metadata.Name) ? Permissions.DevicesEditNetdetails : Permissions.DevicesEditNetlogin).Concat(secret ? [Permissions.DevicesEditNetlogin] : []).Distinct();
        return needed.FirstOrDefault(r => !access.Has(r, before) || !access.Has(r, device.CustomerId)) is { } missing ? $"Dafür fehlt dir das Recht „{Permissions.LabelOf(missing)}“." : null;
    }

    /// <summary>Prüft Kunde, Standort und überwachendes Gerät gegen die Rechte und trägt die Eingaben in <paramref name="device"/> ein.</summary>
    private async Task<(string? Error, DeviceSecrets Secrets)> FillAsync(NetworkDeviceEntity device, NetworkDeviceInput input, EffectiveAccess access, CancellationToken ct)
    {
        if (input.Customer is not { } customer || !MayPlace(device, customer, access)) return ("Bitte einen Kunden wählen, bei dem du Geräte ändern darfst.", new());
        if (input.Site is { } site && !await db.Sites.AnyAsync(s => s.Id == site && s.CustomerId == customer, ct)) return ("Der Standort gehört nicht zu diesem Kunden.", new());
        if ((device.CustomerId != customer || device.SiteId != input.Site) && await Customers.PlaceDeletion.BlockedAsync(db, customer, input.Site, ct) is { } blocked) return (blocked, new());
        if (input.Monitor is not { } agent || !await db.Agents.AnyAsync(a => a.Id == agent && a.Site != null && a.Site.CustomerId == customer, ct))
            return ("Bitte ein Überwachungsgerät dieses Kunden wählen.", new());
        if (input.Apply(device, secrets.Read(device), out var plain) is { } error) return (error, plain);
        (device.CustomerId, device.SiteId, device.MonitorId) = (customer, input.Site, agent);
        return (null, plain);
    }

    /// <summary>Prüft die Eingaben für ein neues Gerät, ohne etwas zu speichern.</summary>
    public async Task<string?> CheckAsync(NetworkDeviceInput input, EffectiveAccess access, CancellationToken ct) => (await FillAsync(new(), input, access, ct)).Error;

    /// <param name="device">Neu oder zum Ändern geladen.</param>
    /// <returns>Fehlertext oder null.</returns>
    public async Task<string?> SaveAsync(NetworkDeviceEntity device, NetworkDeviceInput input, EffectiveAccess access, CancellationToken ct)
    {
        var isNew = device.Id == Guid.Empty;
        var before = device.MonitorId;
        var stored = isNew ? null : secrets.Read(device);
        var (error, plain) = await FillAsync(device, input, access, ct);
        if (error is null && stored is not null) error = Refused(device, plain != stored, access);
        if (error is not null)
        {
            if (!isNew) await db.Entry(device).ReloadAsync(CancellationToken.None);
            return error;
        }
        if (isNew)
        {
            (device.Id, device.CreatedUtc) = (Guid.NewGuid(), time.GetUtcNow());
            db.NetworkDevices.Add(device);
        }
        secrets.Write(device, plain);
        await db.SaveChangesAsync(ct);
        await checks.SyncPingAsync(db, db.NetworkDevices.Where(d => d.Id == device.Id), audit.Actor, ct);
        await checks.RefreshAsync(db, db.Agents.Where(a => a.Id == device.MonitorId || a.Id == before), ct);
        await audit.WriteAsync(isNew ? "netdevice.add" : "netdevice.update", device, $"{NetworkDeviceKinds.Find(device.Kind).Label}, {device.Host}", ct);
        return null;
    }

    /// <summary>„Verbindung testen“ mit den Eingaben aus dem Dialog. Gespeichert wird nichts.</summary>
    public async Task<(NetDeviceResult? Result, SshOutcome? Ssh, SshOutcome? Api, SshOutcome? Vmware, string? Error)> TestAsync(NetworkDeviceEntity device, NetworkDeviceInput input, EffectiveAccess access, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) input.Name = input.Host;
        var (error, plain) = await FillAsync(device, input, access, ct);
        if (error is not null) return (null, null, null, null, error);
        if (!device.Ping && !device.Snmp && !device.Tr064 && !device.Ssh && !device.Rest && !device.Vmware) return (null, null, null, null, "Schalte zuerst einen Weg ein, das Gerät abzufragen.");
        var agent = device.MonitorId!.Value;
        var over = NetworkDeviceSecrets.Ssh(device, plain) is { } login ? ssh.TestAsync(agent, device.Host, login, device.SshSystem, ct) : null;
        var rest = NetworkDeviceSecrets.Rest(device, plain) is { } api ? routers.TestAsync(agent, device.Host, api, ct) : null;
        var vsphere = NetworkDeviceSecrets.Vmware(device, plain) is { } center ? vmware.TestAsync(agent, device.Host, center, ct) : null;
        var (result, failed) = await monitor.TestAsync(agent, NetworkDeviceSecrets.Target(device, plain, full: true), ct);
        var read = over is null ? null : await over;
        var called = rest is null ? null : await rest;
        var seen = vsphere is null ? null : await vsphere;
        await audit.WriteAsync("netdevice.test", device.Id == Guid.Empty ? new AuditTarget("network", device.Name) { CustomerId = device.CustomerId, SiteId = device.SiteId } : device, device.Host, ct, failed);
        return (result, read, called, seen, failed);
    }

    /// <summary>Geräte zu einem anderen Kunden oder Standort verschieben. Beim neuen Kunden fragt niemand mehr mit den alten Zugangsdaten ab.</summary>
    public static void Move(NetworkDeviceEntity device, Guid customer, Guid? site)
    {
        if (device.CustomerId != customer) (device.MonitorId, device.Secrets, device.Online) = (null, null, null);
        (device.CustomerId, device.SiteId) = (customer, site);
    }

    /// <summary>Zieht ein Standort zu einem anderen Kunden um, gehen seine Netzwerkgeräte mit. Speichern muss der Aufrufer.</summary>
    public static async Task MoveSiteAsync(BastionDbContext db, Guid site, Guid customer, CancellationToken ct)
    {
        foreach (var d in await db.NetworkDevices.Include(d => d.Monitor).Where(d => d.SiteId == site && d.CustomerId != customer).ToListAsync(ct))
            // Zieht das überwachende Gerät mit um, bleibt alles, wie es ist.
            if (d.Monitor?.SiteId == site) d.CustomerId = customer; else Move(d, customer, site);
    }

    public async Task RemoveAsync(IReadOnlyCollection<NetworkDeviceEntity> devices, CancellationToken ct)
    {
        var ids = devices.Select(d => d.Id).ToList();
        await CustomFields.CustomFieldService.RemoveTargetsAsync(db, ids, ct);
        await db.NetworkDevices.Where(d => ids.Contains(d.Id)).ExecuteDeleteAsync(ct);
        var monitors = devices.Select(d => d.MonitorId).Distinct().ToList();
        await RefreshMonitorsAsync(monitors, ct);
        foreach (var d in devices) await audit.WriteAsync("netdevice.remove", d, $"{NetworkDeviceKinds.Find(d.Kind).Label}, {d.Host}", ct);
    }

    /// <summary>Die überwachenden Geräte bekommen ihre Checks neu, etwa weil ein Netzwerkgerät weg ist.</summary>
    public Task RefreshMonitorsAsync(IReadOnlyCollection<Guid?> monitors, CancellationToken ct) => checks.RefreshAsync(db, db.Agents.Where(a => monitors.Contains(a.Id)), ct);
}
