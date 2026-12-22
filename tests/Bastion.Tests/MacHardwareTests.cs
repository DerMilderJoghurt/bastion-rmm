using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class MacHardwareTests
{
    private const string Profile = """
        { "SPHardwareDataType": [ { "machine_name": "MacBook Pro", "boot_rom_version": "18000.1.2" } ],
          "SPDisplaysDataType": [ { "_name": "Apple M5", "sppci_model": "Apple M5", "sppci_cores": "10", "spdisplays_ndrvs": [
            { "_name": "Color LCD", "spdisplays_connection_type": "spdisplays_internal", "_spdisplays_pixels": "3024 x 1964", "_spdisplays_resolution": "1512 x 982 @ 120.00Hz" },
            { "_name": "Muster 27", "_spdisplays_pixels": "3840 x 2160", "_spdisplays_resolution": "1920 x 1080 @ 59.94Hz" } ] } ],
          "SPMemoryDataType": [ { "SPMemoryDataType": "16 GB", "dimm_type": "LPDDR5", "dimm_manufacturer": "Hynix" } ] }
        """;

    [Fact]
    public void Profile_GivesGraphicsDisplaysAndMemory()
    {
        Assert.Equal("Apple M5 (10 Kerne)", Assert.Single(MacHardware.Gpus(Profile)).Name);
        Assert.Equal([("Integriertes Display", 3024, 120, "intern"), ("Muster 27", 3840, 60, null)], MacHardware.Monitors(Profile).Select(m => (m.Name, m.Width ?? 0, m.RefreshHz ?? 0, m.Connection)));
        Assert.Equal((16L << 30, "LPDDR5"), (MacHardware.Memory(Profile)[0].CapacityBytes, MacHardware.Memory(Profile)[0].Type));
        Assert.Equal("18000.1.2", MacHardware.FirmwareVersion(Profile));
        var intel = MacHardware.Memory("""{ "SPMemoryDataType": [ { "_name": "Slots", "_items": [ { "_name": "DIMM0", "dimm_size": "8 GB", "dimm_speed": "2667 MHz" }, { "_name": "DIMM1", "dimm_size": "empty" } ] } ] }""");
        Assert.Equal(("DIMM0", 2667), (Assert.Single(intel).Slot, intel[0].SpeedMhz));
        foreach (var broken in new[] { null, "", "kein JSON", "[]", "{}" })
            if (broken != "[]") Assert.Empty(MacHardware.Gpus(broken));
    }

    private static NicDto Nic(string name, params string[] gateways) => new(name, null, "ethernet", true, "02:00:00:00:00:01", ["192.0.2.10"], gateways, [], 0, null, null, false);

    [Fact]
    public void Network_KnowsGatewayDnsAndWifi()
    {
        const string ports = "\nHardware Port: Ethernet Adapter (en3)\nDevice: en3\nEthernet Address: 02:00:00:00:00:03\n\nHardware Port: Wi-Fi\nDevice: en0\nEthernet Address: 02:00:00:00:00:01\n";
        const string route = "   route to: default\ndestination: default\n       mask: default\n    gateway: 192.0.2.1\n  interface: en0\n      flags: <UP,GATEWAY>\n";
        const string dns = "DNS configuration\n\nresolver #1\n  search domain[0] : example.org\n  nameserver[0] : 192.0.2.53\n  nameserver[1] : 192.0.2.54\n  if_index : 14 (en0)\n\nresolver #2\n  domain   : local\n  nameserver[0] : 198.51.100.1\n";
        var list = MacHardware.Complete([Nic("en3"), Nic("en0")], ports, route, dns);

        Assert.Equal(("en0", "Wi-Fi", "wireless", true), (list[0].Name, list[0].Description, list[0].Type, list[0].Primary));
        Assert.Equal(["192.0.2.1"], list[0].Gateways);
        Assert.Equal(["192.0.2.53", "192.0.2.54"], list[0].Dns);
        Assert.Equal((false, 0), (list[1].Primary, list[1].Gateways.Count));
        // Über ein VPN ist das Gateway keine Adresse.
        Assert.Empty(MacHardware.Complete([Nic("en0")], null, "gateway: link#22\ninterface: en0", null)[0].Gateways);
        Assert.Single(MacHardware.Complete([Nic("en0", "192.0.2.1")], null, null, null)[0].Gateways);
    }

    [Theory]
    [InlineData("en0", false)] [InlineData("utun3", false)] [InlineData("awdl0", true)] [InlineData("bridge0", true)] [InlineData("ap1", true)]
    public void InternalInterfaces_AreHidden(string name, bool hidden) => Assert.Equal(hidden, MacHardware.IsInternal(name));

    [Theory]
    [InlineData("Mac17,2", " -InternalBattery-0 (id=1234)\t80%; discharging", true)]
    [InlineData("MacBookPro18,1", null, true)]
    [InlineData("Mac16,10", "Now drawing from 'AC Power'", false)]
    [InlineData(null, null, null)]
    public void Laptop_IsKnownByItsBattery(string? model, string? battery, bool? expected) => Assert.Equal(expected, MacHardware.IsLaptop(model, battery));

    [Theory]
    [InlineData("/var/db/timezone/zoneinfo/Europe/Berlin", "Europe/Berlin")]
    [InlineData("/usr/share/zoneinfo/UTC", "UTC")]
    [InlineData("/usr/share/zoneinfo/", null)]
    [InlineData(null, null)]
    public void TimeZone_ComesFromTheLink(string? target, string? zone) => Assert.Equal(zone, MacHardware.ZoneOf(target));

    [Fact]
    public void BootTime_IsRead()
    {
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798000000), MacHardware.ParseBoot("{ sec = 1798000000, usec = 123456 } Tue Dec 22 21:07:01 2026"));
        Assert.Null(MacHardware.ParseBoot("unbekannt"));
    }

    [Fact]
    public void Shutdown_OrderedByBastionCountsAroundItsTime()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        Assert.True(new MacShutdown.Order(ShutdownKind.Shutdown, now).IsDue(now.AddSeconds(3)));
        Assert.True(new MacShutdown.Order(ShutdownKind.Restart, now.AddMinutes(1)).IsDue(now));
        Assert.False(new MacShutdown.Order(ShutdownKind.Shutdown, now.AddMinutes(30)).IsDue(now)); // nur der Dienst endet, geplant ist es für später
        Assert.False(new MacShutdown.Order(ShutdownKind.Shutdown, now).IsDue(now.AddHours(1)));
    }
}
