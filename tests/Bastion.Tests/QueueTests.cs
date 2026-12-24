using System.Text.Json;
using Bastion.Server.Queue;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class QueueTests
{
    private static Dictionary<string, string> Args(params (string Key, string Value)[] args) => args.ToDictionary(a => a.Key, a => a.Value);
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

    [Theory]
    [InlineData(AgentActions.LocalUserAction, "create", true)]
    [InlineData(AgentActions.LocalUserAction, "password", true)]
    [InlineData(AgentActions.ServiceControl, "restart", true)]
    [InlineData(AgentActions.AutostartAction, "toggle", true)]
    [InlineData(AgentActions.FirewallAction, "add", true)]
    [InlineData(AgentActions.UpdateAction, "appinstall", true)]
    [InlineData(AgentActions.SoftwareUninstall, null, true)]
    [InlineData(AgentActions.TimeZone, null, true)]
    [InlineData(AgentActions.Restart, null, true)]
    [InlineData(AgentActions.FirewallAction, "profile", false)] // Firewall ganz ein oder aus
    [InlineData(AgentActions.Shutdown, null, false)]
    [InlineData(AgentActions.ProcessKill, null, false)]
    [InlineData(AgentActions.TerminalLogoff, null, false)]
    public void Only_what_still_makes_sense_later_is_queued(string kind, string? op, bool allowed)
        => Assert.Equal(allowed, QueueRules.Allows(kind, op is null ? [] : Args(("op", op))));

    [Fact]
    public void A_user_is_compared_with_what_the_device_has_now()
    {
        static string Users(params LocalUserDto[] users) => Write(new LocalUsersDto("local", null, users));
        static LocalUserDto User(string name, bool enabled = true, bool admin = false) => new(name, null, enabled, admin, false, null, null, null);
        QueueRules.Verdict Check(Dictionary<string, string> args, string json) => QueueRules.Check(AgentActions.LocalUserAction, args, null, QueueRules.Find(AgentActions.LocalUserAction, args, json));

        Assert.Equal(QueueRules.Verdict.Run, Check(Args(("op", "create"), ("name", "anna")), Users(User("ben"))));
        Assert.False(Check(Args(("op", "create"), ("name", "anna")), Users(User("Anna"))).Ok);
        Assert.Equal(QueueRules.Verdict.Run, Check(Args(("op", "disable"), ("name", "anna")), Users(User("anna"))));
        var done = Check(Args(("op", "disable"), ("name", "anna")), Users(User("anna", enabled: false)));
        Assert.True(done.Ok); Assert.NotNull(done.Text);
        Assert.True(Check(Args(("op", "delete"), ("name", "anna")), Users()).Ok);
        Assert.False(Check(Args(("op", "password"), ("name", "anna")), Users()).Ok);
        Assert.NotNull(Check(Args(("op", "admin"), ("name", "anna"), ("admin", "1")), Users(User("anna", admin: true))).Text);
    }

    [Fact]
    public void A_service_that_already_runs_is_left_alone()
    {
        static string Service(string status, string start = "auto", int pid = 0) => Write(new[] { new ServiceDto("Spooler", "Druckwarteschlange", status, start, pid, null) });
        QueueRules.Verdict Check(Dictionary<string, string> args, string json) => QueueRules.Check(AgentActions.ServiceControl, args, null, QueueRules.Find(AgentActions.ServiceControl, args, json));

        Assert.NotNull(Check(Args(("op", "start"), ("name", "spooler")), Service("running")).Text);
        Assert.Equal(QueueRules.Verdict.Run, Check(Args(("op", "restart"), ("name", "spooler")), Service("running")));
        Assert.NotNull(Check(Args(("op", "starttype"), ("name", "spooler"), ("type", "auto")), Service("stopped")).Text);
        Assert.False(Check(Args(("op", "start"), ("name", "fehlt")), Service("running")).Ok);
        // Die Prozessnummer ändert sich bei jedem Start und zählt nicht.
        Assert.Equal(QueueRules.Find(AgentActions.ServiceControl, Args(("name", "Spooler")), Service("running", pid: 4)), QueueRules.Find(AgentActions.ServiceControl, Args(("name", "Spooler")), Service("running", pid: 9)));
    }

    [Fact]
    public void A_changed_rule_or_entry_is_not_deleted()
    {
        var args = Args(("op", "delete"), ("id", "r1"));
        Assert.False(QueueRules.Check(AgentActions.FirewallAction, args, "{\"id\":\"r1\",\"port\":\"80\"}", "{\"id\":\"r1\",\"port\":\"443\"}").Ok);
        Assert.Equal(QueueRules.Verdict.Run, QueueRules.Check(AgentActions.FirewallAction, args, "{\"id\":\"r1\"}", "{\"id\":\"r1\"}"));
        Assert.True(QueueRules.Check(AgentActions.FirewallAction, args, "{\"id\":\"r1\"}", null).Ok);
        Assert.False(QueueRules.Check(AgentActions.AutostartAction, args, "{\"id\":\"r1\",\"name\":\"a\"}", "{\"id\":\"r1\",\"name\":\"b\"}").Ok);
        Assert.False(QueueRules.Check(AgentActions.AutostartAction, Args(("op", "run"), ("id", "r1")), null, null).Ok);
        Assert.Equal(QueueRules.Verdict.Run, QueueRules.Check(AgentActions.AutostartAction, Args(("op", "create")), null, null));
    }

    [Fact]
    public void Deadlines()
    {
        var settings = new QueueSettings();
        Assert.Equal(TimeSpan.FromDays(30), settings.For(AgentActions.ServiceControl));
        Assert.Equal(TimeSpan.FromHours(24), settings.For(AgentActions.Restart));
        Assert.True(QueueSettings.IsValid(1, 1));
        Assert.False(QueueSettings.IsValid(0, 24));
        Assert.False(QueueSettings.IsValid(30, 0));
        Assert.Equal("1 Tag", QueueSettings.DaysText(1));
        Assert.Equal("24 Stunden", QueueSettings.HoursText(24));
        Assert.Equal("3 Tage", QueueSettings.HoursText(72));
    }
}
