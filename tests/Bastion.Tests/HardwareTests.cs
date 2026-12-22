using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Data;

namespace Bastion.Tests;

public class HardwareTests
{
    private static Dictionary<string, string> A(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    private static byte[] Edid()
    {
        var e = new byte[128];
        e[1] = e[2] = e[3] = e[4] = e[5] = e[6] = 0xFF;
        // Hersteller "ABC": A=1, B=2, C=3 → 00001 00010 00011
        var id = (1 << 10) | (2 << 5) | 3;
        e[8] = (byte)(id >> 8); e[9] = (byte)id;
        e[21] = 52; e[22] = 32; // cm
        // Erste Timing-Beschreibung: 1920x1200, Pixeltakt 154 MHz, Blank 160/35 → ~60 Hz
        var o = 54; var clock = 15400;
        e[o] = (byte)clock; e[o + 1] = (byte)(clock >> 8);
        e[o + 2] = 1920 & 0xFF; e[o + 3] = 160; e[o + 4] = (byte)(((1920 >> 8) << 4) | 0);
        e[o + 5] = 1200 & 0xFF; e[o + 6] = 35; e[o + 7] = (byte)(((1200 >> 8) << 4) | 0);
        void Text(int at, byte tag, string s) { e[at + 3] = tag; var b = System.Text.Encoding.ASCII.GetBytes(s + "\n"); Array.Copy(b, 0, e, at + 5, b.Length); }
        Text(72, 0xFC, "Testmonitor");
        Text(90, 0xFF, "SN12345");
        return e;
    }

    [Fact]
    public void Edid_Parses_Name_Serial_Mode_Size()
    {
        var m = HardwareCollector.ParseEdid(Edid())!;
        Assert.Equal("Testmonitor", m.Name);
        Assert.Equal("SN12345", m.Serial);
        Assert.Equal("ABC", m.Manufacturer);
        Assert.Equal((1920, 1200), (m.Width!.Value, m.Height!.Value));
        Assert.Equal(60, m.RefreshHz);
        Assert.Equal(24.0, m.DiagonalInch);
        Assert.Null(HardwareCollector.ParseEdid(new byte[10]));
    }

    [Fact]
    public void Dmidecode_Skips_Empty_Slots()
    {
        const string text = "Handle 0x0011, DMI type 17, 40 bytes\nMemory Device\n\tSize: 32 GB\n\tLocator: DIMM A1\n\tType: DDR4\n\tSpeed: 3200 MT/s\n\tConfigured Memory Speed: 2666 MT/s\n\tManufacturer: Beispiel\n\tPart Number: TEST-123\n\n"
            + "Handle 0x0012, DMI type 17, 40 bytes\nMemory Device\n\tSize: No Module Installed\n\tLocator: DIMM A2\n";
        var list = HardwareCollector.ParseDmidecode(text);
        var m = Assert.Single(list);
        Assert.Equal("DIMM A1", m.Slot);
        Assert.Equal(32L << 30, m.CapacityBytes);
        Assert.Equal(2666, m.SpeedMhz);
        Assert.Equal("TEST-123", m.PartNumber);
    }

    [Fact]
    public void Users_Delete_And_NeverExpires()
    {
        Assert.Null(LocalUserActions.Validate(A(("op", "delete"), ("name", "max")), false, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "delete"), ("name", "root")), false, out _));
        Assert.NotNull(LocalUserActions.Validate(A(("op", "delete"), ("name", "max")), true, out _, ad: true));
        Assert.Null(LocalUserActions.Validate(A(("op", "password"), ("name", "max"), ("password", "x"), ("mustchange", "1"), ("neverexpires", "1")), false, out var env));
        Assert.Equal("1", env["neverexpires"]);
        Assert.Equal("0", env["mustchange"]);
    }

    [Fact]
    public void Linux_Counts_As_Server()
    {
        Assert.Equal("Server", new AgentEntity { OsPlatform = "linux", DeviceType = "Workstation" }.EffectiveDeviceType);
        Assert.Equal("Workstation", new AgentEntity { OsPlatform = "linux", DeviceTypeOverride = "Workstation" }.EffectiveDeviceType);
        Assert.Equal("Workstation", new AgentEntity { OsPlatform = "windows", DeviceType = "Workstation" }.EffectiveDeviceType);
    }
}
