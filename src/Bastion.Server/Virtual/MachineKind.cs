using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Virtual;

/// <summary>Physisches Gerät, VM oder Container (ab 0.80.0).</summary>
/// <param name="Kind">Aus <see cref="VirtualKinds"/>, null = keine Angaben.</param>
public readonly record struct MachineKind(string? Kind)
{
    public const string PhysicalName = "Physisches Gerät", VirtualName = "Virtuelle Maschine", ContainerName = "Container";

    /// <param name="reported">Was der Agent selbst festgestellt hat, ab 0.84.0 unter Linux. Fehlt es, entscheiden Hersteller und Modell.</param>
    public static MachineKind Of(string? reported, string? manufacturer, string? model)
        => new(VirtualKinds.IsKnown(reported) ? reported : VirtualKinds.OfHardware(manufacturer, model)
            ?? (string.IsNullOrWhiteSpace(manufacturer) && string.IsNullOrWhiteSpace(model) ? null : VirtualKinds.None));
    public static MachineKind Of(AgentEntity a) => Of(a.Virtualization, a.Manufacturer, a.Model);

    public bool IsContainer => VirtualKinds.IsContainer(Kind);
    /// <summary>VM oder Container, also ohne eigene Hardware.</summary>
    public bool IsVirtual => Kind is not (null or VirtualKinds.None);

    /// <summary>Oberbegriff, für Filter.</summary>
    public string? Group => Kind switch { null => null, VirtualKinds.None => PhysicalName, _ => IsContainer ? ContainerName : VirtualName };

    /// <summary>Alle Arten zum Auswählen (ab 0.111.0).</summary>
    public static IEnumerable<KeyValuePair<string, string>> Choices => new[] { VirtualKinds.None, VirtualKinds.Kvm, VirtualKinds.HyperV, VirtualKinds.VMware, VirtualKinds.VirtualBox, VirtualKinds.Xen, VirtualKinds.Parallels, VirtualKinds.Bhyve, VirtualKinds.Wsl,
        VirtualKinds.Lxc, VirtualKinds.Docker, VirtualKinds.Podman, VirtualKinds.OpenVz, VirtualKinds.Nspawn }.Select(k => new KeyValuePair<string, string>(k, new MachineKind(k) is var m && k == VirtualKinds.None ? PhysicalName : m.Platform!));

    private string? Platform => Kind switch
    {
        VirtualKinds.Lxc => "LXC", VirtualKinds.Docker => "Docker", VirtualKinds.Podman => "Podman", VirtualKinds.OpenVz => "OpenVZ", VirtualKinds.Nspawn => "systemd-nspawn",
        VirtualKinds.Kvm => "QEMU/KVM", VirtualKinds.HyperV => "Hyper-V", VirtualKinds.VMware => "VMware", VirtualKinds.VirtualBox => "VirtualBox", VirtualKinds.Xen => "Xen",
        VirtualKinds.Parallels => "Parallels", VirtualKinds.Bhyve => "bhyve", VirtualKinds.Wsl => "WSL", _ => null,
    };

    /// <summary>„Virtuelle Maschine (QEMU/KVM)“, „Container (LXC)“.</summary>
    public string? Text => Platform is { } p ? $"{Group} ({p})" : Group;

    /// <summary>
    /// Mit dem Host dazu. Ob Proxmox dahintersteht, weiß nur der Host: Von innen sieht jede VM unter QEMU/KVM und jeder LXC-Container gleich aus.
    /// Meldet der Host einen Container, ist es auch dann einer, wenn der Agent darin noch zu alt ist, um es selbst zu merken.
    /// </summary>
    public string? On(HostGuest? guest)
        => guest?.Kind != VmGuests.Proxmox ? Text : guest.IsContainer ? $"{ContainerName} (LXC, Proxmox VE)" : $"{VirtualName} (QEMU/KVM, Proxmox VE)";
}
