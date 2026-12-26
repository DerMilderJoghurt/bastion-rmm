using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Installationsfehler, die jemand am Gerät selbst behoben hat (0.84.2).</summary>
public class InstallMatchTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static InstallFailureEntity Failure(string action, string key, string title, string? version = null, string source = "winget") => new() { Action = action, Key = key, Title = title, Version = version, Source = source, AtUtc = At };
    private static SoftwareDto App(string name, string? version, string id = "HKLM64|{A}", string source = "msi", DateOnly? installed = null) => new(id, name, version, null, null, source, "machine", null, installed, null, true);
    private static DeviceChangeEntity Change(string kind, string name, string? before, string? after, int hours = 1) => new() { Area = DeviceChanges.Software, Kind = kind, Name = name, Before = before, After = after, AtUtc = At.AddHours(hours) };
    private static bool Done(InstallFailureEntity f, SoftwareDto[] software, DeviceChangeEntity[]? changes = null, string? known = null, string? offered = null) => InstallMatches.IsDone(f, software, changes ?? [], known, offered);

    [Fact]
    public void Update_by_hand_closes_the_failure()
    {
        var failure = Failure(InstallActions.Upgrade, "winget:Beispiel.Seafile", "Seafile 9.0.21");
        Assert.True(Done(failure, [App("Seafile 9.0.22", "9.0.22"), App("7-Zip 26.00 (x64)", "26.00")]));
        Assert.False(Done(failure, [App("Seafile 9.0.21", "9.0.21")]));
        Assert.False(Done(failure, [App("7-Zip 26.00 (x64)", "26.00")]));
        // Zwei passende Programme: Welches gemeint war, ist offen.
        Assert.False(Done(failure, [App("Seafile 9.0.22", "9.0.22"), App("Seafile 9.0.21", "9.0.21", "HKLM32|{B}")]));
    }

    [Fact]
    public void The_offered_version_decides()
    {
        var failure = Failure(InstallActions.Upgrade, "winget:Beispiel.App", "Beispiel App");
        Assert.True(Done(failure, [App("Beispiel App", "2.1.0.0")], offered: "2.1"));
        Assert.False(Done(failure, [App("Beispiel App", "2.0.5")], [Change(DeviceChanges.Changed, "Beispiel App", "2.0", "2.0.5")], offered: "2.1"));
        Assert.False(Done(failure, [App("Beispiel App", "2.0.5")], offered: "neuere Version"));
        Assert.True(Done(Failure(InstallActions.Upgrade, "nginx", "nginx", "1.24.0-2ubuntu7.20", "apt"), [App("nginx", "1.24.0-2ubuntu7.20", "dpkg|nginx", "dpkg")]));
        Assert.False(Done(Failure(InstallActions.Upgrade, "nginx", "nginx", "1.24.0-2ubuntu7.20", "apt"), [App("nginx", "1.24.0-2ubuntu7.9", "dpkg|nginx", "dpkg"), App("nginx-common", "1.24.0-2ubuntu7.20", "dpkg|nginx-common", "dpkg")]));
    }

    [Fact]
    public void Without_versions_the_history_decides()
    {
        var failure = Failure(InstallActions.Upgrade, "winget:Beispiel.App", "Beispiel App");
        SoftwareDto[] now = [App("Beispiel App", "2.1")];
        Assert.False(Done(failure, now));
        Assert.True(Done(failure, now, [Change(DeviceChanges.Changed, "Beispiel App", "2.0", "2.1")]));
        Assert.False(Done(failure, now, [Change(DeviceChanges.Changed, "Beispiel App", "2.0", "2.1", hours: -1)]));
        Assert.False(Done(failure, now, [Change(DeviceChanges.Changed, "Beispiel App", "2.2", "2.1")]));
    }

    [Fact]
    public void Installing_by_hand_closes_the_failure()
    {
        // In der Paketquelle heißt das Programm anders als in der Software-Liste.
        var failure = Failure(InstallActions.Install, "winget:Beispiel.App", "Beispiel App Client");
        SoftwareDto[] now = [App("Beispiel App 2.1", "2.1")];
        DeviceChangeEntity[] added = [Change(DeviceChanges.Added, "Beispiel App 2.1", null, "2.1")];
        Assert.False(Done(failure, now, added));
        Assert.True(Done(failure, now, added, known: "Beispiel App 2.1"));
        Assert.False(Done(failure, now, known: "Beispiel App 2.1")); // war womöglich schon vorher da
        var again = Failure(InstallActions.Reinstall, "winget:Beispiel.App", "Beispiel App 2.1");
        Assert.True(Done(again, [App("Beispiel App 2.1", "2.1", installed: new(2026, 12, 22))]));
        Assert.False(Done(again, [App("Beispiel App 2.1", "2.1", installed: new(2026, 12, 1))]));
    }

    [Fact]
    public void Removing_by_hand_closes_a_failed_uninstall()
    {
        var failure = Failure(InstallActions.Uninstall, "HKLM64|{A}", "Beispiel App 2.1", "2.1", "msi");
        SoftwareDto[] others = [App("7-Zip 26.00 (x64)", "26.00", "HKLM64|7-Zip")];
        Assert.True(Done(failure, others));
        Assert.False(Done(failure, [.. others, App("Beispiel App 2.1", "2.1")]));
        Assert.False(Done(failure, [.. others, App("Beispiel App 2.2", "2.2", "HKLM64|{C}")])); // aktualisiert, nicht entfernt
        var user = Failure(InstallActions.Uninstall, "HKU:S-1-5-21-1|App", "Beispiel App", source: "exe");
        Assert.False(Done(user, others));
        Assert.True(Done(user, others, [Change(DeviceChanges.Removed, "Beispiel App (anna)", "2.1", null)]));
        Assert.False(Done(Failure(InstallActions.Uninstall, "winget:Beispiel.App", "Beispiel App"), others));
    }

    [Fact]
    public void Windows_updates_and_takeovers_stay_open()
    {
        SoftwareDto[] now = [App("Beispiel App 2.1", "2.1")];
        Assert.False(Done(Failure(InstallActions.Upgrade, "0c1a5a52-0000-4000-8000-000000000001", "Beispiel App 2.0", source: "windows"), now));
        Assert.False(Done(Failure(InstallActions.Upgrade, "adopt:beispiel", "Beispiel App 2.0", source: "brewadopt"), now));
    }
}
