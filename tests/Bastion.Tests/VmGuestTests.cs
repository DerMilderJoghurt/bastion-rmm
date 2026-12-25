using System.Text.Json;
using Bastion.Server.Virtual;
using Bastion.Shared;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Verknüpfung zwischen einem Gerät und seiner VM auf dem Host (0.76.1).</summary>
public class VmGuestTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 25, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Host = Guid.NewGuid(), Other = Guid.NewGuid();
    private static HostGuest Vm(string id, string name, Guid? host = null, string hostName = "PVE-01", string? node = "pve-01", string? machine = null, string kind = VmGuests.Proxmox, bool running = true, params string[] macs)
        => new(host ?? Host, hostName, At, kind, id, name, node, running, machine, macs);
    private static GuestDevice Device(string name, string? machine = null, params string[] macs) => new(Guid.NewGuid(), name, machine, macs);

    [Theory]
    [InlineData("02:00:5e:10:00:01", "02005E100001")]
    [InlineData("02-00-5E-10-00-01", "02005E100001")]
    [InlineData("02005E100001", "02005E100001")]
    [InlineData("00:00:00:00:00:00", null)]
    [InlineData("FF:FF:FF:FF:FF:FF", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Mac_addresses_are_compared_in_one_form(string? text, string? expected) => Assert.Equal(expected, VmGuests.Mac(text));

    [Fact]
    public void Mac_links_and_the_machine_id_decides_between_several()
    {
        var id = Guid.NewGuid().ToString();
        var groups = VmGuests.Group([Vm("qemu/100", "A", macs: ["02005E100001"]), Vm("qemu/101", "B", machine: id, macs: ["02005E100002"]), Vm("qemu/102", "C", macs: ["02005E100002"])]);
        var (a, b, none) = (Device("A", null, "02005E100001"), Device("B", id, "02005E100002"), Device("X", null, "02005E100009"));
        var match = VmGuests.Match(groups, [a, b, none], []);
        Assert.Equal("qemu/100", match[a.Id].Best.Id);
        Assert.Equal("qemu/101", match[b.Id].Best.Id);
        Assert.False(match.ContainsKey(none.Id));
        // Zwei Gäste mit derselben Adresse und keine Kennung: lieber keine Verknüpfung als eine falsche.
        Assert.Empty(VmGuests.Match(groups, [Device("B", null, "02005E100002")], []));
        // Ohne passende Adresse reicht die Kennung.
        var only = Device("B", id);
        Assert.Equal("qemu/101", VmGuests.Match(groups, [only], [])[only.Id].Best.Id);
    }

    [Fact]
    public void One_vm_belongs_to_one_device_and_the_choice_comes_first()
    {
        var groups = VmGuests.Group([Vm("qemu/100", "A", macs: ["02005E100001"]), Vm("qemu/101", "B")]);
        var (old, fresh) = (Device("A-alt", null, "02005E100001"), Device("A", null, "02005E100001"));
        Assert.Empty(VmGuests.Match(groups, [old, fresh], []));
        var match = VmGuests.Match(groups, [old, fresh], [new(old.Id, Host, VmGuests.Proxmox, "qemu/101", "B")]);
        Assert.Equal("qemu/101", match[old.Id].Best.Id);
        Assert.Equal("qemu/100", match[fresh.Id].Best.Id);
        // „Keine Verknüpfung“ ist auch eine Auswahl.
        var off = VmGuests.Match(groups, [fresh], [new(fresh.Id, null, "", "", "")]);
        Assert.Empty(off);
    }

    [Fact]
    public void A_host_is_never_its_own_guest()
    {
        var groups = VmGuests.Group([Vm("qemu/100", "A", macs: ["02005E100001"])]);
        Assert.Empty(VmGuests.Match(groups, [new GuestDevice(Host, "PVE-01", null, ["02005E100001"])], []));
    }

    [Fact]
    public void The_same_guest_on_two_hosts_opens_where_it_runs()
    {
        // Cluster: Beide Hosts nennen den Gast, er liegt auf pve-02. Replikat bei Hyper-V: Eine der beiden Maschinen läuft.
        var cluster = VmGuests.Group([Vm("qemu/100", "A", node: "pve-02"), Vm("qemu/100", "A", Other, "PVE-02.example", "pve-02")]);
        var id = Guid.NewGuid().ToString();
        var replica = VmGuests.Group([Vm(id, "R", node: null, kind: VmGuests.HyperV, running: false, machine: id), Vm(id, "R", Other, "HV-02", null, id, VmGuests.HyperV)]);
        if (cluster.Count == 1) Assert.Equal(Other, cluster[0].Best.HostId);
        Assert.Equal(Other, Assert.Single(replica).Best.HostId);
        Assert.True(replica[0].OnHost(Host));
    }

    [Fact]
    public void Guests_are_read_from_the_stored_state()
    {
        var id = Guid.NewGuid().ToString();
        var vm = new VmDto(id, "DC-01", "running", 2, 0, 0, 0, 0);
        var detail = new VmDetailDto(vm, null, null, 2, null, null, null, 2, 0, false, 0, 0, [new("LAN", "Extern", [], "02:00:5E:10:00:07", null)], [], []);
        var guest = Assert.Single(VmGuests.Read(Host, "HV-01", At, VmGuests.HyperV, JsonSerializer.Serialize(new[] { vm }), JsonSerializer.Serialize(new Dictionary<string, VmDetailDto> { [id] = detail })));
        Assert.Equal((id, "DC-01", true, id), (guest.Id, guest.Name, guest.Running, guest.MachineId));
        Assert.Equal(["02005E100007"], guest.Macs);
        Assert.Empty(VmGuests.Read(Host, "HV-01", At, VmGuests.HyperV, null, null));
        Assert.Empty(VmGuests.Read(Host, "HV-01", At, VmGuests.Proxmox, "kaputt", "kaputt"));
    }
}
