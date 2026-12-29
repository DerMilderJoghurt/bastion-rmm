using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Remote;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.NetworkDevices;

/// <summary>Was Listen, Rechtsklickmenü und Geräteseite brauchen, um ein Netzwerkgerät zu zeigen und zu öffnen (js/device-menu.js).</summary>
/// <param name="Monitor">Gerät mit Agent, über das der Weg dorthin führt.</param>
/// <param name="Web">Weboberfläche, wie das überwachende Gerät sie erreicht („URL im Agentennetz“).</param>
/// <param name="Acts">Erlaubt nach Recht. Was eine Regel sperrt, steht zusätzlich mit Grund dabei: „web=Gesperrt (…)“.</param>
/// <param name="VpnWeb">Dieselbe Seite über das VPN: mit IP-Adresse, wenn bekannt, denn Namen gehen dort nicht immer.</param>
public sealed record NetworkDeviceLink(string Href, string Kind, string Icon, Guid? Monitor, string? MonitorName, bool MonitorOnline, string Web, string VpnWeb, string Address, IReadOnlyList<string> Acts)
{
    /// <param name="device">Mit geladenem Monitor und dessen Standort. Gehört der inzwischen einem anderen Kunden, führt kein Weg mehr über ihn.</param>
    public static NetworkDeviceLink For(NetworkDeviceEntity device, EffectiveAccess access, AgentConnectionTracker tracker, NetworkLocks locks)
    {
        var kind = NetworkDeviceKinds.Find(device.Kind);
        var via = device.Monitor is { } m && m.Site?.CustomerId == device.CustomerId ? m : null;
        var acts = new List<string>();
        if (via is not null && access.Has(Permissions.RemoteTunnel, device.CustomerId)) acts.Add("web");
        if (via is not null && access.Has(Permissions.VpnNetworkTunnel, device.CustomerId)) acts.Add("vpnnet");
        if (access.Has(Permissions.DevicesMaintenanceSwitch, device.CustomerId)) acts.Add("maintenance");
        if ((access.Has(Permissions.DevicesEditNetdetails, device.CustomerId) || access.Has(Permissions.DevicesEditNetlogin, device.CustomerId))) acts.Add("edit");
        if (access.Has(Permissions.DevicesEditSite, device.CustomerId)) acts.Add("move");
        if (access.Has(Permissions.DevicesRemoveNetdevice, device.CustomerId)) acts.Add("remove");
        if (access.HasGlobal(Permissions.WorkflowsView)) acts.Add("workflows");
        acts.AddRange(locks.Acts);
        return new(HrefOf(device.Id), kind.Label, kind.Icon, via?.Id, via?.Hostname, via is not null && tracker.IsConnected(via.Id),
            NetworkDeviceInput.WebUrl(device), NetworkDeviceInput.WebUrl(device, device.Ip), device.Ip ?? device.Host, acts);
    }

    /// <summary>Netzwerkgeräte mit allem, was <see cref="For"/> und die Listen brauchen.</summary>
    public static IQueryable<NetworkDeviceEntity> WithDetails(IQueryable<NetworkDeviceEntity> query)
        => query.Include(d => d.Customer).Include(d => d.Site).Include(d => d.Monitor!.Site);

    public static string HrefOf(Guid id) => $"/network-devices/{id}";
}
