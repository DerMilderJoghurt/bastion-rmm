using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Virtual;
using Bastion.Shared.Contracts;
using Xunit;

namespace Bastion.Tests;

/// <summary>VM, Container oder eigene Hardware (ab 0.80.0).</summary>
public class VirtualKindTests
{
    private static string? Detect(params (string Path, string Text)[] files)
    {
        var all = files.ToDictionary(f => f.Path, f => f.Text);
        return LinuxVirtualization.Detect(all.GetValueOrDefault, all.ContainsKey);
    }
    private const string Vendor = "/sys/class/dmi/id/sys_vendor", Model = "/sys/class/dmi/id/product_name", Cpu = "/proc/cpuinfo";

    [Fact]
    public void Container_zaehlt_vor_der_Hardware_des_Hosts()
    {
        Assert.Equal(VirtualKinds.Lxc, Detect(("/run/systemd/container", "lxc\n"), (Vendor, "Dell Inc."), (Model, "PowerEdge R650")));
        Assert.Equal(VirtualKinds.Lxc, Detect(("/proc/1/environ", "PATH=/bin\0container=lxc\0TERM=linux"), (Vendor, "QEMU")));
        Assert.Equal(VirtualKinds.Docker, Detect(("/.dockerenv", ""), (Vendor, "Dell Inc.")));
        Assert.Equal(VirtualKinds.Container, Detect(("/run/systemd/container", "etwas-neues")));
    }

    [Theory]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", VirtualKinds.Kvm)]
    [InlineData("Microsoft Corporation", "Virtual Machine", VirtualKinds.HyperV)]
    [InlineData("VMware, Inc.", "VMware20,1", VirtualKinds.VMware)]
    [InlineData("innotek GmbH", "VirtualBox", VirtualKinds.VirtualBox)]
    [InlineData("Microsoft Corporation", "Surface Laptop 7", null)]
    public void Plattform_aus_Hersteller_und_Modell(string vendor, string model, string? kind)
    {
        Assert.Equal(kind, VirtualKinds.OfHardware(vendor, model));
        Assert.Equal(kind ?? VirtualKinds.None, Detect((Vendor, vendor), (Model, model), (Cpu, "flags : fpu vme\n")));
    }

    [Fact]
    public void Der_Prozessor_verraet_unbekannte_Plattformen()
    {
        Assert.Equal(VirtualKinds.Other, Detect((Vendor, "Beispiel Cloud"), (Cpu, "model name : X\nflags\t\t: fpu hypervisor vme\n")));
        Assert.Equal(VirtualKinds.None, Detect((Vendor, "Beispiel"), (Cpu, "flags : fpu hypervisor\n"), ("/proc/xen/capabilities", "control_d\n")));
        Assert.Null(Detect());
    }

    [Fact]
    public void Beschriftung()
    {
        Assert.Equal("Physisches Gerät", MachineKind.Of(null, "Dell Inc.", "OptiPlex").Text);
        Assert.Null(MachineKind.Of(null, null, " ").Text);
        Assert.Equal("Virtuelle Maschine (Hyper-V)", MachineKind.Of("unsinn", "Microsoft Corporation", "Virtual Machine").Text);
        var lxc = MachineKind.Of(VirtualKinds.Lxc, "Dell Inc.", "PowerEdge");
        Assert.Equal(("Container (LXC)", "Container", true, true), (lxc.Text, lxc.Group, lxc.IsVirtual, lxc.IsContainer));
        Assert.Equal("Virtuelle Maschine", new MachineKind(VirtualKinds.Other).Text);
    }

    [Fact]
    public void Proxmox_steht_nur_da_wenn_der_Host_es_belegt()
    {
        static HostGuest Guest(string kind, string id) => new(Guid.NewGuid(), "HOST", default, kind, id, "gast", null, true, null, []);
        var vm = MachineKind.Of(null, "QEMU", "Standard PC");
        Assert.Equal("Virtuelle Maschine (QEMU/KVM)", vm.On(null));
        Assert.Equal("Virtuelle Maschine (QEMU/KVM, Proxmox VE)", vm.On(Guest(VmGuests.Proxmox, "qemu/101")));
        // Älterer Agent im Container meldet noch die Hardware des Hosts.
        Assert.Equal("Container (LXC, Proxmox VE)", MachineKind.Of(null, "Dell Inc.", "PowerEdge").On(Guest(VmGuests.Proxmox, "lxc/120")));
        Assert.Equal("Virtuelle Maschine (Hyper-V)", MachineKind.Of(null, "Microsoft Corporation", "Virtual Machine").On(Guest(VmGuests.HyperV, "x")));
    }

    [Fact]
    public void Im_Container_verschwindet_was_dem_Host_gehoert()
    {
        var was = new SystemDetailsDto("Dell Inc.", "PowerEdge", "ABC", null, "Server", null, null, null, null, null);
        var now = new SystemDetailsDto(null, null, null, null, "Server", null, null, null, null, null, Virtualization: VirtualKinds.Lxc);
        Assert.Equal((null, null, null, VirtualKinds.Lxc), InventoryGaps.Fill(now, was) is var d ? (d.Manufacturer, d.Model, d.SerialNumber, d.Virtualization) : default);
        Assert.Equal("Dell Inc.", InventoryGaps.Fill(now with { Virtualization = null }, was).Manufacturer);
    }
}
