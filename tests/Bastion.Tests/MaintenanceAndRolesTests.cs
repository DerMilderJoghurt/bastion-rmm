using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Pages.Settings;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using AuditPage = Bastion.Server.Pages.Audit.AuditPage;

namespace Bastion.Tests;

/// <summary>Neu in 0.46.0: vererbte Wartung, Rollen, gespeicherter Stand der Reiter, Terminalserver, Activity Feed.</summary>
public class MaintenanceAndRolesTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Maintenance_IsInheritedFromSiteAndCustomer()
    {
        var customer = new CustomerEntity { Id = Guid.NewGuid(), Name = "Beispiel GmbH" };
        var site = new SiteEntity { Id = Guid.NewGuid(), Name = "Zentrale" };
        var agent = new AgentEntity { Id = Guid.NewGuid(), SiteId = site.Id };
        Assert.Empty(Maintenance.For(agent, site, customer, Now));

        (customer.MaintenanceUntilUtc, customer.MaintenanceNote, customer.MaintenancePaused) = (Now.AddHours(2), "Umzug", true);
        Assert.True(Assert.Single(Maintenance.For(agent, site, customer, Now)).Paused);
        agent.MaintenanceUntilUtc = MaintenanceWindows.Forever;
        Assert.Equal(["", "vom Kunden Beispiel GmbH"], Maintenance.For(agent, site, customer, Now).Select(m => m.Origin));
        // Die Wartung des Kunden läuft ab, die des Geräts bleibt.
        Assert.Single(Maintenance.For(agent, site, customer, Now.AddHours(3)));

        agent.MaintenanceUntilUtc = null;
        Assert.False(Maintenance.Covers(agent, new HashSet<Guid>(), Now));
        Assert.True(Maintenance.Covers(agent, new HashSet<Guid> { site.Id }, Now));
    }

    [Fact]
    public void Maintenance_RejectsInvalidDurations()
    {
        Assert.Equal((Now.AddHours(1), null), Maintenance.End(1, null, Now));
        Assert.Equal((MaintenanceWindows.Forever, null), Maintenance.End(-1, null, Now));
        Assert.Equal((null, null), Maintenance.End(0, null, Now));
        Assert.Equal(Now.AddHours(1), Maintenance.End(-2, new(2027, 1, 4, 11, 0, 0), Now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")).End);
        Assert.NotNull(Maintenance.End(-2, null, Now).Error);
        Assert.NotNull(Maintenance.End(-2, Now.AddDays(-2).DateTime, Now).Error);
        Assert.NotNull(Maintenance.End(-7, null, Now).Error);
        Assert.NotNull(Maintenance.End(Maintenance.MaxHours + 1, null, Now).Error);
    }

    [Fact]
    public void Maintenance_StampNamesTheTimeZone()
    {
        Assert.Equal("04.01.2027, 10:00 (Berlin (UTC+01:00))", Maintenance.Stamp(Now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")));
        Assert.Equal("04.01.2027, 09:00 (UTC)", Maintenance.Stamp(Now, TimeZoneInfo.Utc));
        Assert.Equal("bis auf Weiteres", Maintenance.Text(DateTimeOffset.MaxValue.AddYears(-1)));
    }

    [Fact]
    public void Roles_FullAccessCoversEverythingAndImpliedRightsAreIncluded()
    {
        var all = RolesModel.Effective([Permissions.FullAccess]);
        Assert.All(Permissions.All, p => Assert.Contains(p.Key, all));
        var some = RolesModel.Effective([Permissions.UsersManageEdit]);
        Assert.Contains(Permissions.UsersView, some);
        Assert.DoesNotContain(Permissions.FullAccess, some);
        // Jedes eingeschlossene Recht gibt es wirklich, und die Kette ist vollständig aufgezählt.
        Assert.All(Permissions.All, p => Assert.All(p.Implies, i => Assert.Subset(Permissions.Expand(p.Key).ToHashSet(), Permissions.Expand(i).ToHashSet())));
    }

    [Fact]
    public void Snapshots_AcceptKnownKindsOnlyAndDropInstallOutput()
    {
        Assert.Null(SnapshotStore.Normalize("proc.list", "[]"));
        Assert.Null(SnapshotStore.Normalize(AgentActions.DockerList, "{kaputt"));
        Assert.Null(SnapshotStore.Normalize(AgentActions.DockerList, "null"));
        Assert.Null(SnapshotStore.Normalize(AgentActions.DockerList, ""));
        Assert.Equal("[]", SnapshotStore.Normalize(AgentActions.HyperVList, "[]"));
        Assert.Contains("FS-Role", SnapshotStore.Normalize(AgentActions.Roles, """[{"name":"Storage","displayName":"Speicher","type":"roleservice","parent":"FS-Role"}]"""));
        var updates = SnapshotStore.Normalize(AgentActions.Updates, """
            {"scannedUtc":null,"available":[],"history":[],"progress":0,"rebootPending":false,"supported":true,
             "installs":[{"id":"1","op":"appinstall","name":"x","package":"x","manager":"winget","runAs":"system","status":"ok","output":"GEHEIM","startedUtc":"2027-01-04T09:00:00Z"}]}
            """);
        Assert.NotNull(updates);
        Assert.DoesNotContain("GEHEIM", updates);
    }

    [Theory]
    [InlineData(0x110, 3, false)] // nur Remoteverwaltung
    [InlineData(0x010, 3, true)]
    [InlineData(0x010, 2, true)]
    [InlineData(0x010, 1, false)] // Arbeitsplatz
    [InlineData(0x000, 3, false)]
    public void SessionHost_NeedsServerWithRole(int suite, int product, bool expected)
        => Assert.Equal(expected, DeviceHealth.IsSessionHost((ushort)suite, (byte)product));

    [Theory]
    [InlineData("2", "BEISPIEL\\a.muster", true)]
    [InlineData("0", "a.muster", false)]
    [InlineData("-1", "a.muster", false)]
    [InlineData("70000", "a.muster", false)]
    [InlineData("2", "", false)]
    public void Logoff_NeedsSessionAndUser(string id, string user, bool ok)
        => Assert.Equal(ok, TerminalSessionActions.Validate(new Dictionary<string, string> { ["id"] = id, ["user"] = user }, out _, out _) is null);

    [Fact]
    public void ServiceStartType_MapsToFixedCommands()
    {
        Assert.Equal(["config", "Spooler", "start=", "delayed-auto"], ServiceActions.StartTypeCommand(true, "Spooler", "delayed")!);
        Assert.Equal(["config", "Spooler", "start=", "demand"], ServiceActions.StartTypeCommand(true, "Spooler", "manual")!);
        Assert.Equal(["disable", "cron.service"], ServiceActions.StartTypeCommand(false, "cron.service", "manual")!);
        Assert.Null(ServiceActions.StartTypeCommand(false, "cron.service", "disabled"));
        Assert.Null(ServiceActions.StartTypeCommand(true, "Spooler", "boot"));
    }

    [Theory]
    [InlineData("--host=example.com")]
    [InlineData("a;b")]
    [InlineData("bastion-agent.service")]
    public async Task ServiceStartType_RejectsBadNamesAndTheAgentItself(string name)
        => Assert.False((await ServiceActions.ControlAsync(new Dictionary<string, string> { ["name"] = name, ["op"] = "starttype", ["type"] = "manual" })).Ok);

    [Fact]
    public void Sessions_IdleTimeAndState()
    {
        var s = TimeSpan.TicksPerSecond;
        Assert.Equal(60, TerminalSessionActions.IdleSeconds(0, 1000 * s, 940 * s, 0));
        Assert.Equal(100, TerminalSessionActions.IdleSeconds(4, 1000 * s, 0, 900 * s));
        Assert.Null(TerminalSessionActions.IdleSeconds(0, 1000 * s, 0, 900 * s));
        Assert.Equal("disconnected", TerminalSessionActions.StateOf(4));
    }

    [Fact]
    public void AuditFeed_PagesCsvAndActions()
    {
        Assert.Equal([1, 2, 3], AuditPage.PageNumbers(1, 3));
        Assert.Equal([1, 0, 8, 9, 10, 11, 12, 0, 20], AuditPage.PageNumbers(10, 20));
        Assert.Equal("'=1+1", AuditPage.Csv("=1+1"));
        Assert.Equal("\"a;\"\"b\"\"\"", AuditPage.Csv("a;\"b\""));
        Assert.Null(AuditPage.LocalTime("gestern"));
        Assert.Equal("role", AuditActions.TypeOf("role.create"));
        Assert.Equal("role", AuditActions.TypeOf("group.create"));
        Assert.All(new[] { "role.create", "role.update", "role.delete", "user.role", "site.maintenance", "customer.maintenance", "terminal.logoff" },
            a => Assert.NotEqual(a, AuditActions.Describe(a)));
    }
}
