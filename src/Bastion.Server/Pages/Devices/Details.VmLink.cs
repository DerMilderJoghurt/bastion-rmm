using System.Text.Json;
using Bastion.Server.Users;
using Bastion.Server.Virtual;
using Microsoft.AspNetCore.Mvc;

namespace Bastion.Server.Pages.Devices;

/// <summary>Verknüpfung zwischen dem Gerät und seiner VM auf dem Hyper-V- oder Proxmox-Host (ab 0.76.1).</summary>
public sealed partial class DetailsModel
{
    private CustomerGuests guests = CustomerGuests.None;

    /// <summary>VM dieses Geräts, wenn der Benutzer den Reiter des Hosts sehen darf.</summary>
    public HostGuest? VmGuest { get; private set; }
    /// <summary>Alle VMs und Container des Kunden für die Auswahl von Hand.</summary>
    public IReadOnlyList<GuestGroup> VmChoices { get; private set; } = [];
    /// <summary>Gewählter Wert im Fenster: auto, none oder die VM.</summary>
    public string VmChoice { get; private set; } = "auto";
    /// <summary>Von Hand gewählte VM, die kein Host mehr meldet.</summary>
    public string? VmLost { get; private set; }
    public bool ShowsVm => VmGuest is not null || VmChoices.Count > 0 && CanEdit && (VmLost is not null || VmChoice == "none" || Bastion.Server.Assignments.AssignmentEvaluator.LooksVirtual(Device.Manufacturer, Device.Model));

    public static string VmHref(HostGuest g) => $"/devices/{g.HostId}?tab={g.Kind}&guest={Uri.EscapeDataString(g.Id)}";
    public static string VmValue(HostGuest g) => $"{g.HostId}|{g.Kind}|{g.Id}";

    /// <summary>Geräte zu den VMs dieses Hosts für die Reiter Hyper-V und Proxmox.</summary>
    public string VmDevicesJson => JsonSerializer.Serialize(guests.DevicesOn(Device.Id).ToDictionary(g => g.Key, g => new { id = g.Value.Id, name = g.Value.Name }), JsonSerializerOptions.Web);

    private bool MaySee(string kind) => kind == VmGuests.HyperV ? CanHyperV : CanProxmox;

    private async Task LoadVmAsync(Guid? customer, CancellationToken ct)
    {
        if (!CanHyperV && !CanProxmox) return;
        guests = await HttpContext.RequestServices.GetRequiredService<VmLinks>().ForAsync(customer, ct);
        VmChoices = guests.Groups.Where(g => MaySee(g.Best.Kind) && !g.OnHost(Device.Id)).ToList();
        VmGuest = guests.ByDevice.GetValueOrDefault(Device.Id)?.Best is { } best && MaySee(best.Kind) ? best : null;
        if (guests.Choices.GetValueOrDefault(Device.Id) is not { } choice) return;
        VmChoice = choice.Kind.Length == 0 ? "none" : VmGuest is { } g ? VmValue(g) : "auto";
        if (choice.Kind.Length > 0 && VmGuest is null) VmLost = choice.GuestName;
    }

    public async Task<IActionResult> OnPostVmLinkAsync(Guid id, string? vm, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.DevicesEdit, track: false, ct);
        if (agent is null) return denied!;
        await LoadAsync(agent, ct);
        var links = HttpContext.RequestServices.GetRequiredService<VmLinks>();
        if (vm is "auto" or "none")
        {
            await links.ChooseAsync(id, vm == "auto" ? null : new(id, null, "", "", ""), ct);
            await audit.WriteAsync("device.vm", agent, vm == "auto" ? "automatisch" : "keine Verknüpfung", ct);
            return Done(id, new(true, vm == "auto" ? "Bastion erkennt die VM wieder selbst." : "Verknüpfung entfernt."));
        }
        if (VmChoices.FirstOrDefault(g => VmValue(g.Best) == vm)?.Best is not { } chosen) return Done(id, new(false, "Diese VM meldet kein Host mehr."));
        await links.ChooseAsync(id, new(id, chosen.HostId, chosen.Kind, chosen.Id, chosen.Name), ct);
        await audit.WriteAsync("device.vm", agent, $"{chosen.Name} auf {chosen.Host}", ct);
        return Done(id, new(true, $"Mit der VM „{chosen.Name}“ auf „{chosen.Host}“ verknüpft."));
    }
}
