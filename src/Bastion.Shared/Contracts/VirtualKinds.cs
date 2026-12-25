namespace Bastion.Shared.Contracts;

/// <summary>Arten virtueller Geräte (ab 0.80.0). Der Agent meldet sie unter Linux selbst, sonst erkennt der Server VMs am Hersteller und Modell.</summary>
public static class VirtualKinds
{
    /// <summary>Eigene Hardware.</summary>
    public const string None = "none";
    public const string Lxc = "lxc", Docker = "docker", Podman = "podman", OpenVz = "openvz", Nspawn = "nspawn", Container = "container";
    public const string Kvm = "kvm", HyperV = "hyperv", VMware = "vmware", VirtualBox = "virtualbox", Xen = "xen", Parallels = "parallels", Bhyve = "bhyve", Wsl = "wsl", Other = "vm";

    public static bool IsContainer(string? kind) => kind is Lxc or Docker or Podman or OpenVz or Nspawn or Container;
    public static bool IsKnown(string? kind) => IsContainer(kind) || kind is None or Kvm or HyperV or VMware or VirtualBox or Xen or Parallels or Bhyve or Wsl or Other;

    private static readonly (string Marker, string Kind)[] Markers =
    [
        ("virtualbox", VirtualBox), ("innotek", VirtualBox), ("vmware", VMware), ("parallels", Parallels), ("bhyve", Bhyve), ("xen", Xen), ("hvm domu", Xen),
        ("qemu", Kvm), ("kvm", Kvm), ("bochs", Kvm), ("openstack", Kvm), ("cloud hypervisor", Kvm), ("microsoft corporation virtual machine", HyperV), ("virtual machine", Other),
    ];

    /// <summary>VM am Hersteller oder Modell erkennen, Hyper-V meldet zum Beispiel „Virtual Machine“. null = sieht nach echter Hardware aus.</summary>
    public static string? OfHardware(string? manufacturer, string? model)
    {
        var text = $"{manufacturer?.Trim()} {model?.Trim()}".ToLowerInvariant();
        return Markers.FirstOrDefault(m => text.Contains(m.Marker, StringComparison.Ordinal)).Kind;
    }
}
