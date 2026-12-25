using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Recent;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Wer angemeldet, gesperrt oder getrennt ist (0.70.4).</summary>
public class SessionWatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero), Boot = Now.AddDays(-2);
    private static DeviceSessionDto User(string name, string state, DateTimeOffset? since = null) => new(name, state, since);

    [Fact]
    public void A_change_counts_from_now_and_everything_else_keeps_its_time()
    {
        var first = SessionWatch.Next(null, [User("anna", "active")], Now, Boot);
        Assert.Null(first.Users[0].Since); // schon vor dem Start des Agents so
        var locked = SessionWatch.Next(first, [User("anna", "locked")], Now.AddMinutes(5), Boot);
        Assert.Equal(Now.AddMinutes(5), locked.Users[0].Since);
        Assert.Equal(Now.AddMinutes(5), SessionWatch.Next(locked, [User("ANNA", "locked")], Now.AddMinutes(9), Boot).Users[0].Since);
        var empty = SessionWatch.Next(locked, [], Now.AddMinutes(10), Boot);
        Assert.Equal(Now.AddMinutes(10), empty.EmptySince);
        Assert.Equal(empty.EmptySince, SessionWatch.Next(empty, [], Now.AddHours(3), Boot).EmptySince);
        Assert.Null(SessionWatch.Next(empty, [User("ben", "active")], Now.AddHours(4), Boot).EmptySince);
    }

    [Fact]
    public void Nobody_there_right_after_switching_on_counts_from_the_start()
    {
        Assert.Equal(Now.AddMinutes(-1), SessionWatch.Next(null, [], Now, Now.AddMinutes(-1)).EmptySince);
        Assert.Null(SessionWatch.Next(null, [], Now, Boot).EmptySince);
    }

    [Fact]
    public void One_line_per_user_with_the_session_in_use_first()
    {
        var list = SessionWatch.Next(null, [User("carla", "disconnected", Now.AddHours(-2)), User("anna", "disconnected"), User("ben", "locked"), User("Anna", "active")], Now, Boot).Users;
        Assert.Equal(["Anna:active", "ben:locked", "carla:disconnected"], list.Select(u => $"{u.User}:{u.State}"));
        Assert.Equal(Now.AddHours(-2), list[2].Since);
    }

    [Fact]
    public void Logind_blocks()
    {
        var list = SessionWatch.ParseLogind("""
            Name=anna
            Class=user
            State=active
            Active=yes
            Seat=seat0
            LockedHint=yes

            Name=ben
            Class=user
            State=online
            Active=no
            Seat=seat0
            LockedHint=no

            Name=root
            Class=user
            State=active
            Active=yes
            Seat=
            LockedHint=no

            Name=gdm
            Class=greeter
            State=active
            Active=yes
            Seat=seat0

            Name=alt
            Class=user
            State=closing
            Active=no
            Seat=
            """);
        Assert.Equal(["anna:locked", "ben:disconnected", "root:active"], list.Select(u => $"{u.User}:{u.State}"));
        Assert.Equal(["anna", "ben"], SessionWatch.ParseWho("anna  tty2  2026-12-24 08:00\nben pts/0 2026-12-24 09:00 (192.0.2.4)\n").Select(u => u.User));
    }

    [Fact]
    public void Mac_console_users()
    {
        static string Person(string name, int uid, bool console, string more = "") => $"<dict><key>kCGSSessionUserNameKey</key><string>{name}</string><key>kCGSSessionUserIDKey</key><integer>{uid}</integer><key>kCGSSessionOnConsoleKey</key><{(console ? "true" : "false")}/><key>kCGSessionLoginDoneKey</key><true/>{more}</dict>";
        string Root(string users) => $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>IOConsoleLocked</key><false/><key>IOConsoleUsers</key><array>{users}</array></dict></plist>";
        var list = SessionWatch.ParseMac(Root(Person("anna", 501, true, "<key>CGSSessionScreenIsLocked</key><true/>") + Person("ben", 502, false) + Person("root", 0, true)));
        Assert.Equal(["anna:locked", "ben:disconnected"], list.Select(u => $"{u.User}:{u.State}"));
        Assert.Empty(SessionWatch.ParseMac(Root("")));
    }

    [Fact]
    public async Task Only_changes_are_sent()
    {
        var watch = new SessionWatch(Microsoft.Extensions.Logging.Abstractions.NullLogger<SessionWatch>.Instance, TimeProvider.System);
        List<DeviceSessionsDto> sent = [];
        await watch.SeenAsync([User("anna", "active")], Boot);
        await watch.ConnectedAsync(s => { sent.Add(s); return Task.CompletedTask; });
        await watch.SeenAsync([User("anna", "active")], Boot);
        await watch.SeenAsync([User("anna", "locked")], Boot);
        Assert.Equal(["active", "locked"], sent.Select(s => s.Users[0].State));
    }

    [Fact]
    public void Server_keeps_the_time_a_restarted_agent_does_not_know()
    {
        var before = new DeviceSessionsDto([User("anna", "locked", Now.AddHours(-1))], null);
        Assert.Equal(Now.AddHours(-1), DeviceSessions.Merge(before, new([User("anna", "locked")], null), Now).Users[0].Since);
        Assert.Null(DeviceSessions.Merge(before, new([User("anna", "disconnected")], null), Now).Users[0].Since);
        var empty = new DeviceSessionsDto([], Now.AddDays(-1));
        Assert.Equal(Now.AddDays(-1), DeviceSessions.Merge(empty, new([], Now), Now).EmptySince);
        Assert.Equal(Now, DeviceSessions.Merge(before, new([], Now.AddYears(1)), Now).EmptySince); // falsch gehende Uhr
        Assert.Empty(DeviceSessions.Merge(null, new([User("x", "quatsch"), User("", "active")], null), Now).Users);
    }

    [Fact]
    public void View_for_the_device_list()
    {
        var device = new AgentEntity { AgentVersion = "0.78.0", LastUser = "MUSTER\\david", SessionsJson = System.Text.Json.JsonSerializer.Serialize(new DeviceSessionsDto([User("MUSTER\\admin", "active"), User("MUSTER\\ben", "locked", Now)], null)) };
        var view = DeviceSessions.View(device, online: true);
        Assert.Equal(("active", null, "MUSTER\\admin"), (view.Kind, view.Last, view.Users[0].User));
        Assert.Equal((null, "MUSTER\\david"), (DeviceSessions.View(device, online: false).Kind, DeviceSessions.View(device, online: false).Last));
        device.SessionsJson = System.Text.Json.JsonSerializer.Serialize(new DeviceSessionsDto([], Now));
        Assert.Equal(("empty", (DateTimeOffset?)Now), (DeviceSessions.View(device, true).Kind, DeviceSessions.View(device, true).Since));
        device.AgentVersion = "0.77.0";
        Assert.Null(DeviceSessions.View(device, true).Kind);
        // Ohne Domäne steht der Computername davor, nicht der eigene Name aus Bastion.
        var linux = new AgentEntity { Hostname = "Empfang", SystemHostname = "pc-empfang", LastUser = "anna" };
        Assert.Equal("pc-empfang\\anna", DeviceSessions.Last(linux));
        Assert.Equal("PC-1\\anna", DeviceSessions.Full(".\\anna", "PC-1"));
        Assert.Equal("anna@firma.example", DeviceSessions.Full("anna@firma.example", "PC-1"));
        Assert.Null(DeviceSessions.Last(new()));
    }

    [Fact]
    public void Own_columns_get_the_new_one_exactly_once()
    {
        var old = ColumnLayouts.Devices("""{"columns":["customer","user","status"],"auto":true}""");
        Assert.Equal(["customer", "user", "session", "status", "checks"], old.Columns!);
        // Wer sie danach ausblendet, bekommt sie nicht wieder.
        Assert.Equal(["customer", "user"], ColumnLayouts.Devices(new ColumnLayout(["customer", "user"]).Serialize()).Columns!);
        Assert.Null(ColumnLayouts.Devices(null).Columns);
    }
}
