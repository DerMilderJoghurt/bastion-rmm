using Bastion.Server.Agents;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Änderungsverlauf: Vergleich zweier Inventare.</summary>
public sealed class DeviceChangesTests
{
    private static SoftwareDto App(string name, string? version, string? user = null) => new(name, name, version, null, null, "registry", user is null ? "machine" : "user", user, null, null, true);
    private static readonly SoftwareDto Rest = App("Bleibt", "1");

    [Fact]
    public void Software()
    {
        var changes = DeviceChanges.CompareSoftware(
            [Rest, App("Editor 8.1 (64-bit)", "8.1"), App("Alt", "3"), App("Laufzeit (x64)", "1.0"), App("Laufzeit (x86)", "1.0")],
            [Rest, App("Editor 8.2 (64-bit)", "8.2"), App("Neu", null), App("Laufzeit (x64)", "2.0"), App("Laufzeit (x86)", "1.5")]);
        Assert.Equal(
        [
            new(DeviceChanges.Software, "remove", "Alt", "3"),
            new(DeviceChanges.Software, "change", "Editor 8.2 (64-bit)", "8.1", "8.2"),
            new(DeviceChanges.Software, "change", "Laufzeit (x64)", "1.0", "2.0"),
            new(DeviceChanges.Software, "change", "Laufzeit (x86)", "1.0", "1.5"),
            new(DeviceChanges.Software, "add", "Neu"),
        ], changes);
    }

    [Fact]
    public void Ausfaelle_beim_Sammeln_sind_keine_Aenderung()
    {
        Assert.Empty(DeviceChanges.CompareSoftware([], [Rest]));
        Assert.Empty(DeviceChanges.CompareSoftware([Rest], []));
        // Registrierung eines Benutzers einmal nicht lesbar: seine Programme fehlen alle zugleich.
        SoftwareDto[] both = [Rest, App("A", "1", "anna"), App("B", "1", "anna")];
        Assert.Empty(DeviceChanges.CompareSoftware(both, [Rest]));
        Assert.Empty(DeviceChanges.CompareSoftware([Rest], both));
        Assert.Equal("B (anna)", Assert.Single(DeviceChanges.CompareSoftware(both, both[..2])).Name);
        // Reihenfolge und Kennung ändern nichts.
        Assert.Empty(DeviceChanges.CompareSoftware(both, [.. both.Reverse().Select(s => s with { Id = "x", SizeBytes = 5 })]));
    }

    [Fact]
    public void Benutzer()
    {
        static LocalUserDto User(string name, bool admin = false, bool enabled = true) => new(name, null, enabled, admin, false, null, null, null);
        LocalUsersDto before = new("local", null, [User("anna"), User("ben")]), after = new("local", null, [User("Anna", admin: true), User("cem", enabled: false)]);
        Assert.Equal(
        [
            new(DeviceChanges.Users, "change", "Anna", "Benutzer", "Administrator"),
            new(DeviceChanges.Users, "add", "cem", null, "Benutzer, deaktiviert"),
            new(DeviceChanges.Users, "remove", "ben", "Benutzer"),
        ], DeviceChanges.CompareUsers(before, after));
        Assert.Empty(DeviceChanges.CompareUsers(before, after with { Mode = "ad" }));
    }

    [Fact]
    public void Hardware()
    {
        var before = new HardwareDto(new("CPU A", 8, 4, 1, null, null, "1.0", null, "Muster", "B1", null), null, [new("DIMM1", 8L << 30, "DDR4", 3200, null, null)], null, [new("Karte", "1.0", null)]);
        var after = before with
        {
            Firmware = before.Firmware! with { BiosVersion = "1.1" },
            Memory = [.. before.Memory!, new("DIMM2", 8L << 30, "DDR4", 3200, null, null)],
            Gpus = [new("Karte", "2.0", null), new("Microsoft Remote Display Adapter", "1", null)],
        };
        Assert.Equal(["BIOS|1.0|1.1", "Arbeitsspeicher DIMM2||8 GB DDR4", "Treiber für Karte|1.0|2.0"], DeviceChanges.CompareHardware(before, after).Select(c => $"{c.Name}|{c.Before}|{c.After}"));
        // Teile, die einmal nicht zu ermitteln waren, gelten nicht als ausgebaut.
        Assert.Empty(DeviceChanges.CompareHardware(before, new(null, null, null, null, null)));

        static DriveDto Drive(string name, long size, string? kind = null) => new(name, null, null, size, 0, false, Kind: kind);
        var drives = DeviceChanges.CompareDrives([Drive("C:", 1000), Drive("D:", 1000)], [Drive("C:", 1010), Drive("D:", 2000), Drive("E:", 5000), Drive("F:", 9, "usb")]);
        Assert.Equal([("add", "Laufwerk E:"), ("change", "Laufwerk D:")], drives.Select(d => (d.Kind, d.Name)));
    }

    [Fact]
    public void Betriebssystem()
    {
        var before = new SystemFacts("windows", "Windows 11 Pro", "10.0.26100", "24H2", "26100.1", "PC-1", null, 8);
        Assert.Equal(new(DeviceChanges.Os, "change", "Betriebssystem", "Windows 11 Pro 24H2 (Build 26100.1)", "Windows 11 Pro 25H2 (Build 26200.5)"),
            Assert.Single(DeviceChanges.CompareSystem(before, before with { Display = "25H2", Build = "26200.5", Domain = "firma.example" })));
        Assert.Equal(["Gerätename", "Prozessorkerne"], DeviceChanges.CompareSystem(before, before with { Hostname = "PC-2", Cores = 4 }).Select(c => c.Name));
        // Das erste Inventar eines neuen Geräts.
        Assert.Empty(DeviceChanges.CompareSystem(new("windows", "", "", null, null, "PC-1", null, 0), before));
    }

    [Fact]
    public void Adressen()
    {
        static NetworkAdapterDto Card(string name, string mac, bool up, params string[] ip) => new(name, mac, ip, up);
        var known = new Dictionary<string, string>();
        Assert.Empty(DeviceChanges.CompareAddresses(known, [Card("LAN", "m1", true, "192.0.2.10"), Card("vEthernet (Default Switch)", "m2", true, "192.0.2.99")], "198.51.100.1"));
        // Getrennt oder ohne DHCP: Die letzte bekannte Adresse bleibt stehen.
        Assert.Empty(DeviceChanges.CompareAddresses(known, [Card("LAN", "m1", false)], null));
        Assert.Empty(DeviceChanges.CompareAddresses(known, [Card("LAN", "m1", true, "169.254.1.1")], "198.51.100.1"));
        Assert.Equal([new(DeviceChanges.Ip, "change", "LAN", "192.0.2.10", "192.0.2.20"), new(DeviceChanges.Ip, "change", "Öffentliche IP", "198.51.100.1", "198.51.100.2")],
            DeviceChanges.CompareAddresses(known, [Card("LAN", "m1", true, "192.0.2.20")], "198.51.100.2"));
        Assert.Equal(["m1", "public"], known.Keys.Order());
    }
}
