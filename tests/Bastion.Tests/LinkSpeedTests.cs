using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class LinkSpeedTests
{
    private const long M = 1_000_000;
    private static SnmpInterfaceDto Port(string name, long mega, bool enabled = true, int type = 6)
        => new(name.GetHashCode(), name, null, type, mega * M, null, enabled, enabled ? "up" : "down", 0, 0, true, 0, 0, 0, 0);

    private static string Speeds(params SnmpInterfaceDto[] ports) => string.Join(" ", LinkSpeed.WithoutGuesses(ports).Select(i => i.Speed / M));

    [Fact]
    public void ModemThatGuessesShowsNoSpeed()
        => Assert.Equal("0 0 0 0 0 0 0", Speeds(Port("lo", 10, type: 24), Port("lan_int2_if", 100, false), Port("eth0", 0), Port("eth0.1", 100), Port("eth0.2", 100), Port("br0", 0), Port("ptm0.7", 0)));

    [Fact]
    public void MeasuredSpeedsStay()
    {
        // Der echte Anschluss nennt seinen Wert, also stimmt auch der des VLANs.
        Assert.Equal("0 1000 1000 100 100", Speeds(Port("lo", 10, type: 24), Port("eth0", 1000), Port("eth0.1", 1000), Port("eth1", 100), Port("eth1.7", 100)));
        // Mehr als 100 Mbit/s kommt nie aus der Vorgabe.
        Assert.Equal("0 1000", Speeds(Port("eth0", 0), Port("eth0.1", 1000)));
        // Switches: „1/0.1“ hat keinen Anschluss „1/0“ in der Liste, abgeschaltete Anschlüsse behalten ihren Wert.
        Assert.Equal("100 100 0 10", Speeds(Port("1/0.1", 100), Port("Port 2", 100, false), Port("Port 3", 0), Port("Port 4", 10, false)));
    }
}
