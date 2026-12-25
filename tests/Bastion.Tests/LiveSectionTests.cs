using System.Runtime.CompilerServices;
using Bastion.Agent.Platform;
using Bastion.Agent.Services;
using Bastion.Server.Pages;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Knöpfe zum Live-Abfragen an den Karten (ab 0.80.0) und die Kennung für „Neu installieren“ auf der Seite „Installationsfehler“.</summary>
public class LiveSectionTests
{
    private static InventoryDto? Section(string name) => new InventoryCollector(PlatformInfoFactory.Create(), NullLogger<InventoryCollector>.Instance).Section(name);

    [Fact]
    public void Jede_Karte_holt_nur_ihren_Teil()
    {
        if (!OperatingSystem.IsLinux()) return;
        var drives = Section(LiveSections.Drives)!;
        Assert.NotNull(drives.Drives);
        Assert.Null(drives.Details);
        Assert.Null(drives.Hardware);
        Assert.Null(drives.Network);

        var network = Section(LiveSections.Network)!;
        Assert.NotNull(network.Network);
        Assert.Null(network.Drives);

        var general = Section(LiveSections.General)!;
        Assert.Null(general.Drives);
        Assert.Null(general.Hardware);
        Assert.Null(general.Software);
        Assert.Null(Section("alles"));
    }

    [Theory]
    [InlineData(LiveSections.Hardware)]
    [InlineData(LiveSections.Memory)]
    [InlineData(LiveSections.Monitors)]
    public void Ein_Teil_der_Hardware_ersetzt_nie_die_ganze(string name)
    {
        if (!OperatingSystem.IsLinux()) return;
        var data = Section(name)!;
        // Als Lücke gemeldet füllt der Server den Rest aus dem gespeicherten Stand auf.
        Assert.Contains(InventorySections.Hardware, data.Incomplete!);
        Assert.Equal(InventoryReasons.Section, data.Sync!.Reason);
    }

    [Theory]
    [InlineData(0, "–")]
    [InlineData(300, "1 KB")]
    [InlineData(512L << 10, "512 KB")]
    [InlineData(100L << 20, "100 MB")]
    [InlineData(1023L << 20, "1023 MB")]
    [InlineData(1L << 30, "1 GB")]
    [InlineData((15L << 30) + (717L << 20), "15,7 GB")]
    public void Kleine_Laufwerke_stehen_in_MB(long bytes, string text) => Assert.Equal(text, IndexModel.FormatBytes(bytes));

    [Theory]
    [InlineData(InstallActions.Upgrade, "winget:7zip.7zip", "winget", "winget:7zip.7zip")]
    [InlineData(InstallActions.Install, "flatpak:org.mozilla.firefox", "flatpak", "flatpak:org.mozilla.firefox")]
    // Systempakete stehen ohne Quelle in der Liste.
    [InlineData(InstallActions.Upgrade, "curl", "apt", "apt:curl")]
    // Eine gescheiterte Deinstallation, Windows-Updates und Office lassen sich nicht neu installieren.
    [InlineData(InstallActions.Uninstall, "winget:7zip.7zip", "winget", null)]
    [InlineData(InstallActions.Upgrade, "KB5000001", "windows", null)]
    [InlineData(InstallActions.Upgrade, "mau:MSWD2019", "mau", null)]
    [InlineData(InstallActions.Upgrade, "apt:curl; reboot", "apt", null)]
    public void Neu_installieren_gibt_es_nur_bei_einzelnen_Paketen(string action, string key, string source, string? package)
        => Assert.Equal(package, ((InstallErrorsModel)RuntimeHelpers.GetUninitializedObject(typeof(InstallErrorsModel))).PackageOf(action, key, source));
}
