using Bastion.Server.NetworkDevices;

namespace Bastion.Tests;

public class NetworkDeviceKindTests
{
    [Fact]
    public void KindsAreUniqueAndEndWithOther()
    {
        Assert.Equal(NetworkDeviceKinds.All.Count, NetworkDeviceKinds.All.Select(k => k.Key).Distinct().Count());
        // Zuweisungen vergleichen die Bezeichnung.
        Assert.Equal(NetworkDeviceKinds.All.Count, NetworkDeviceKinds.All.Select(k => k.Label).Distinct().Count());
        Assert.All(NetworkDeviceKinds.All, k => Assert.InRange(k.Key.Length, 1, 32));
        Assert.Equal(NetworkDeviceKinds.Other, NetworkDeviceKinds.Find("gibt es nicht").Key);
    }

    [Theory]
    [InlineData("Router", "Router")]
    [InlineData("Proxmox", "Virtualisierungs-Host")]
    [InlineData("NAS", "NAS")]
    [InlineData(null, "Sonstiges")]
    public void ScanSuggestsKind(string? found, string label) => Assert.Equal(label, NetworkDeviceKinds.Find(NetworkDeviceKinds.FromScan(found)).Label);
}
