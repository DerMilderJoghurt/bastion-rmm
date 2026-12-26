using System.Diagnostics;
using System.Text.Json;
using Bastion.Agent;
using Bastion.Agent.Services;
using Bastion.Agent.Uninstall;
using Bastion.Server.Agents;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Bastion.Tests;

/// <summary>Gerät nach Neuinstallation wiedererkennen (ab 0.67.0).</summary>
public class DeviceReturnTests
{
    private static string Net(params string[] macs) => JsonSerializer.Serialize(macs.Select(m => new NetworkAdapterDto("eth", m, [], true)).ToList());
    private static DeviceReturn.Traits T(string host, string? serial = null, params string[] macs) => new(host, serial, macs.Length == 0 ? null : Net(macs));

    [Fact]
    public void ReinstalledDeviceIsRecognisedByEachTrait()
    {
        Assert.Equal(["gleiche Seriennummer", "gleiche MAC-Adresse", "gleicher Name"],
            DeviceReturn.Match(T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55"), T("pc-01", "5cg1234xyz", "00-11-22-33-44-55")));
        Assert.Equal(["gleiche Seriennummer"], DeviceReturn.Match(T("DESKTOP-NEU", "5CG1234XYZ"), T("PC-01", "5CG1234XYZ")));
        Assert.Empty(DeviceReturn.Match(T("PC-01"), T("PC-02")));
    }

    [Fact]
    public void DifferentSerialNumbersMeanDifferentDevices()
        => Assert.Empty(DeviceReturn.Match(T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55"), T("PC-01", "5CG9999ABC", "00:11:22:33:44:55")));

    [Theory]
    [InlineData("To be filled by O.E.M.")]
    [InlineData("Default string")]
    [InlineData("System Serial Number")]
    [InlineData("00000000")]
    [InlineData("0")]
    [InlineData("")]
    public void PlaceholderSerialNumbersDoNotCount(string serial) => Assert.Empty(DeviceReturn.Match(T("A", serial), T("B", serial)));

    [Fact]
    public void VirtualAdaptersDoNotCount() => Assert.Empty(DeviceReturn.Match(T("A", null, "02:42:AC:11:00:02", "00:00:00:00:00:00"), T("B", null, "02:42:AC:11:00:02", "00:00:00:00:00:00")));

    /// <summary>Von selbst nur, wenn beides passt (ab 0.91.0). Fehlt die Seriennummer oder ist sie eine Attrappe, bleibt es beim Vorschlag.</summary>
    [Theory]
    [InlineData("5CG1234XYZ", "00:11:22:33:44:55", true)]
    [InlineData("5CG1234XYZ", "00:11:22:33:44:66", false)]
    [InlineData("To Be Filled By O.E.M.", "00:11:22:33:44:55", false)]
    [InlineData("Serial Number", "00:11:22:33:44:55", false)]
    [InlineData(null, "00:11:22:33:44:55", false)]
    [InlineData("", "00:11:22:33:44:55", false)]
    public void OnlySerialAndMacTogetherProveTheDevice(string? serial, string mac, bool proven)
        => Assert.Equal(proven, DeviceReturn.Proven(DeviceReturn.Match(T("PC-01", serial, "00:11:22:33:44:55"), T("PC-01", serial, mac))));

    [Fact]
    public void ARenamedDeviceIsStillProven()
        => Assert.True(DeviceReturn.Proven(DeviceReturn.Match(T("DESKTOP-NEU", "5CG1234XYZ", "00:11:22:33:44:55"), T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55"))));

    /// <summary>VMware und VPN-Programme vergeben auf jedem Gerät dieselben Adressen.</summary>
    [Theory]
    [InlineData("00:50:56:C0:00:01")]
    [InlineData("00:05:9A:3C:7A:00")]
    [InlineData("00:09:0F:FE:00:01")]
    public void AddressesOfProgramsDoNotProveAnything(string mac)
        => Assert.False(DeviceReturn.Proven(DeviceReturn.Match(T("PC-01", "5CG1234XYZ", mac), T("PC-01", "5CG1234XYZ", mac))));

    [Fact]
    public void ACloneMakesTheDeviceAmbiguous()
    {
        var own = T("PC-01", "5CG1234XYZ", "00:11:22:33:44:55");
        Assert.True(DeviceReturn.Shared(own, [T("PC-02", "5CG1234XYZ", "00:11:22:33:44:77")])); // geklonte VM mit neuer Netzwerkkarte
        Assert.True(DeviceReturn.Shared(own, [T("PC-02", null, "00:11:22:33:44:55")]));
        Assert.False(DeviceReturn.Shared(own, [T("PC-02", "5CG9999ABC", "00:11:22:33:44:55")])); // dieselbe Dockingstation
        Assert.False(DeviceReturn.Shared(own, [T("PC-01", null, "00:11:22:33:44:77")])); // nur der Name
    }

    // ---------- Geräte-Kennung (ab 0.92.0) ----------

    private const string Vm = "8f1c2d3e-4b5a-4c6d-9e7f-0a1b2c3d4e5f", OtherVm = "7e1c2d3e-4b5a-4c6d-9e7f-0a1b2c3d4e5f";
    private static DeviceReturn.Traits V(string? machine, string mac, string? serial = null) => new("VM", serial, Net(mac), machine);

    /// <summary>Die Adressen von Proxmox und KVM sind selbst vergeben und zählen nur, wenn auch die Kennung stimmt.</summary>
    [Theory]
    [InlineData(Vm, Vm, "BC:24:11:22:33:44", true)]
    [InlineData(Vm, Vm, "52:54:00:22:33:44", true)]
    [InlineData(Vm, Vm, "00:15:5D:22:33:44", true)]
    [InlineData(Vm, "8F1C2D3E-4B5A-4C6D-9E7F-0A1B2C3D4E5F", "BC:24:11:22:33:44", true)]
    [InlineData(Vm, OtherVm, "BC:24:11:22:33:44", false)]
    [InlineData(Vm, null, "BC:24:11:22:33:44", false)]
    [InlineData(null, null, "BC:24:11:22:33:44", false)]
    [InlineData(Vm, Vm, "02:42:AC:11:00:02", false)]
    [InlineData("03000200-0400-0500-0006-000700080009", "03000200-0400-0500-0006-000700080009", "BC:24:11:22:33:44", false)]
    [InlineData("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "BC:24:11:22:33:44", false)]
    public void TheMachineIdReplacesAMissingSerialNumber(string? own, string? old, string mac, bool proven)
        => Assert.Equal(proven, DeviceReturn.Proven(DeviceReturn.Match(V(own, mac), V(old, mac))));

    [Fact]
    public void TheMachineIdAloneProvesNothing()
    {
        Assert.False(DeviceReturn.Proven(DeviceReturn.Match(V(Vm, "BC:24:11:22:33:44"), V(Vm, "BC:24:11:22:33:55")))); // Kopie mit neuer Netzwerkkarte
        Assert.Empty(DeviceReturn.Match(V(Vm, "BC:24:11:22:33:44", "5CG1234XYZ"), V(Vm, "BC:24:11:22:33:44", "5CG9999ABC")));
        Assert.True(DeviceReturn.Shared(V(Vm, "BC:24:11:22:33:44"), [V(Vm, "BC:24:11:22:33:55")]));
        Assert.False(DeviceReturn.Shared(V(Vm, "52:54:00:22:33:44"), [V(OtherVm, "52:54:00:22:33:44")]));
        var bridge = new DeviceReturn.Traits("VM", null, JsonSerializer.Serialize(new[] { new NetworkAdapterDto("virbr0", "52:54:00:22:33:44", [], true) }), Vm);
        Assert.False(DeviceReturn.Proven(DeviceReturn.Match(bridge, bridge)));
    }
}
