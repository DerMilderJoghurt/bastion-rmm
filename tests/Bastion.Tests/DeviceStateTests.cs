using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class DeviceStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LongRunning = Now.AddDays(-1);
    private static OfflineRules Rules(DateTimeOffset start, int warn = 5, int fault = 10) => new(TimeSpan.FromMinutes(warn), TimeSpan.FromMinutes(fault), start);

    private static AgentEntity Device(string type, double minutesAgo, string? kind = null) => new()
    {
        Hostname = "SRV-01", OsPlatform = "windows", DeviceType = type, LastSeenUtc = Now.AddMinutes(-minutesAgo),
        ShutdownKind = kind, ShutdownUtc = kind is null ? null : Now.AddMinutes(-minutesAgo),
    };

    [Theory]
    [InlineData("Server", 4.9, null, "offline", OfflineLevel.None)]
    [InlineData("Server", 5, null, "offline", OfflineLevel.Warning)]
    [InlineData("Server", 10, null, "offline", OfflineLevel.Fault)]
    [InlineData("Laptop", 60, null, "offline", OfflineLevel.None)]
    [InlineData("Server", 600, ShutdownKind.Shutdown, "down", OfflineLevel.None)]
    [InlineData("Server", 600, ShutdownKind.Removed, "removed", OfflineLevel.None)]
    [InlineData("Server", 2, ShutdownKind.Restart, "restarting", OfflineLevel.None)]
    [InlineData("Server", 5, ShutdownKind.Restart, "offline", OfflineLevel.Warning)]
    [InlineData("Server", 10, ShutdownKind.Restart, "offline", OfflineLevel.Fault)]
    [InlineData("Laptop", 60, ShutdownKind.Restart, "offline", OfflineLevel.None)]
    public void Status_Warnung_und_Stoerung(string type, double minutes, string? kind, string key, OfflineLevel level)
    {
        var state = DeviceState.For(Device(type, minutes, kind), false, false, Now, Rules(LongRunning));
        Assert.Equal(key, state.Key);
        Assert.Equal(level, state.Level);
    }

    [Fact]
    public void Eigene_Fristen_und_Schalter_am_Server()
    {
        Assert.Equal(OfflineLevel.None, DeviceState.For(Device("Server", 25), false, false, Now, Rules(LongRunning, 30, 60)).Level);
        Assert.Equal(OfflineLevel.Fault, DeviceState.For(Device("Server", 6), false, false, Now, Rules(LongRunning, 5, 5)).Level);
        var off = Device("Server", 60); off.OfflineMonitoring = false;
        Assert.Equal(("offline", OfflineLevel.None), (DeviceState.For(off, false, false, Now, Rules(LongRunning)).Key, DeviceState.For(off, false, false, Now, Rules(LongRunning)).Level));
    }

    [Theory]
    [InlineData(5, 10, true)]
    [InlineData(5, 5, true)]
    [InlineData(10, 5, false)]
    [InlineData(0, 10, false)]
    [InlineData(5, 1441, false)]
    public void Fristen_werden_geprueft(int warn, int fault, bool ok) => Assert.Equal(ok, OfflineSettings.Validate(warn, fault) is null);

    [Fact]
    public void Verbunden_ist_immer_online()
        => Assert.Equal("online", DeviceState.For(Device("Server", 0, ShutdownKind.Shutdown), true, false, Now, Rules(LongRunning)).Key);

    [Fact]
    public void Keine_Stoerung_in_Wartung_beim_Entfernen_und_ohne_ersten_Kontakt()
    {
        Assert.False(DeviceState.For(Device("Server", 60), false, true, Now, Rules(LongRunning)).Fault);
        var removing = Device("Server", 60); removing.RemovalRequestedUtc = Now;
        Assert.False(DeviceState.For(removing, false, false, Now, Rules(LongRunning)).Fault);
        var never = Device("Server", 60); never.LastSeenUtc = null;
        Assert.False(DeviceState.For(never, false, false, Now, Rules(LongRunning)).Fault);
    }

    [Fact]
    public void Nach_einem_Start_von_Bastion_gilt_die_Frist_neu()
    {
        Assert.False(DeviceState.For(Device("Server", 60), false, false, Now, Rules(Now.AddMinutes(-1))).Fault);
        Assert.True(DeviceState.For(Device("Server", 60), false, false, Now, Rules(Now.AddMinutes(-10))).Fault);
    }

    [Theory]
    [InlineData("  12 reboot.target start waiting\n  40 cron.service stop running", ShutdownKind.Restart)]
    [InlineData("  12 poweroff.target start waiting\n  40 cron.service stop running", ShutdownKind.Shutdown)]
    [InlineData("  12 halt.target start waiting", ShutdownKind.Shutdown)]
    [InlineData("  40 cron.service stop running", null)]
    [InlineData("", null)]
    public void Systemd_Auftraege(string jobs, string? kind) => Assert.Equal(kind, ShutdownWatcher.KindOfJobs(jobs));

    [Theory]
    [InlineData("Neustart", true)]
    [InlineData("restart", true)]
    [InlineData("Ausschalten", false)]
    [InlineData("Herunterfahren", false)]
    [InlineData("power off", false)]
    [InlineData(null, false)]
    public void Ereignis_1074(string? text, bool restart) => Assert.Equal(restart, ShutdownWatcher.IsRestartText(text));

    [Theory]
    [InlineData(1074, "Neustart", ShutdownKind.Restart)]
    [InlineData(1074, "Ausschalten", ShutdownKind.Shutdown)]
    [InlineData(1074, "", null)]
    [InlineData(1075, "Neustart", null)] // abgebrochen
    public void Ohne_klare_Angabe_wird_nichts_gemeldet(int id, string? type, string? kind) => Assert.Equal(kind, ShutdownWatcher.KindOfEvent(id, type));

    [Theory]
    [InlineData("/sbin/launchd\nshutdown: -r now\n", false)]
    [InlineData("/sbin/launchd\n/sbin/shutdown -r now\n", true)]
    [InlineData("reboot\n", true)]
    [InlineData("sudo reboot\n/sbin/reboot -q\n", true)]
    [InlineData("/sbin/shutdown -h now\n", false)]
    [InlineData("vi /tmp/reboot\n/usr/bin/reboot-check\n", false)]
    public void Mac_Neustart_per_Befehl(string processes, bool restart) => Assert.Equal(restart, MacShutdown.IsRestartCommand(processes));
}
