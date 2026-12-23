using Bastion.Agent.Remote.Windows;

namespace Bastion.Tests;

/// <summary>„Desktop entschlacken“: Worauf wird hinterher zurückgestellt?</summary>
public class DesktopEffectsTests
{
    private static readonly DesktopEffects On = new(true, true, true, true);

    [Fact]
    public void ReadsTheProfile()
    {
        // Vorgabe von Windows 10 und 11, danach „Für optimale Leistung anpassen“.
        Assert.Equal(On, DesktopEffects.FromProfile("1", [0x9E, 0x3E, 0x07, 0x80, 0x12, 0, 0, 0]));
        Assert.Equal(DesktopEffects.Off, DesktopEffects.FromProfile("0", [0x90, 0x12, 0x01, 0x80, 0x10, 0, 0, 0]));
        Assert.Null(DesktopEffects.FromProfile(null, new byte[8]));
        Assert.Null(DesktopEffects.FromProfile("1", new byte[4]));
    }

    [Fact]
    public void AlreadyDeclutteredDesktopIsNotTakenForTheOriginal()
    {
        Assert.Equal(On, DesktopEffects.Original(DesktopEffects.Off, null, On, remoteDesktop: false));
        // Eine zweite Fernwartung findet den gemerkten Zustand der ersten.
        Assert.Equal(On, DesktopEffects.Original(DesktopEffects.Off, On, null, remoteDesktop: true));
    }

    [Fact]
    public void RemoteDesktopKeepsItsOwnReducedEffects()
        => Assert.Equal(DesktopEffects.Off, DesktopEffects.Original(DesktopEffects.Off, null, On, remoteDesktop: true));
}
