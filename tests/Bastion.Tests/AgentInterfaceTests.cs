using System.Text;
using Bastion.Agent;
using Bastion.Agent.Actions;
using Bastion.Agent.Channels;
using Bastion.Agent.Interface;
using Bastion.Agent.Services;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Bastion.Tests;

public class AgentInterfaceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bastion-interface-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly InterfaceCaller Anna = new(2, "PC-01\\anna");

    private InterfaceRequests Requests(ActiveRemoteSessions? remote = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostApplicationLifetime, NoLifetime>();
        services.Configure<AgentOptions>(o => o.DataDirectory = _dir);
        services.AddSingleton(Bastion.Agent.Platform.PlatformInfoFactory.Create());
        services.AddSingleton<AgentStateStore>().AddSingleton<InventoryCollector>().AddSingleton<UpdateManager>().AddSingleton<Bastion.Agent.Updates.PackageSetup>().AddSingleton<OwnComputer>()
            .AddSingleton(TimeProvider.System).AddSingleton<Bastion.Agent.Actions.AdminAccountKeeper>().AddSingleton<Bastion.Agent.Uninstall.AgentUninstaller>().AddSingleton(Bastion.Agent.RustDesk.RustDeskProgram.Create(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)).AddSingleton<Bastion.Agent.RustDesk.RustDeskManager>().AddSingleton<LogBuffer>().AddSingleton<Bastion.Agent.Updates.UpdateGuard>().AddSingleton<Bastion.Agent.Updates.AgentTrial>().AddSingleton<ServerCertificateValidator>().AddSingleton(remote ?? new()).AddSingleton<RemoteVisitors>().AddSingleton<ChatRooms>().AddSingleton<NoticeBoard>().AddSingleton<RestartQuestions>().AddSingleton<InterfaceRequests>();
        return services.BuildServiceProvider().GetRequiredService<InterfaceRequests>();
    }

    private sealed class NoLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => default;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() { }
    }

    private static AgentInterfaceDto Config(bool enabled, bool updates, params string[] sections) => new(enabled, sections, updates, "Beispiel GmbH");
    private static string? ErrorOf(object answer) => (answer as InterfaceResult)?.Error;

    [Fact]
    public void Off_without_a_rule_and_with_broken_json()
    {
        Assert.Null(InterfaceRule.Parse(null));
        Assert.Null(InterfaceRule.Parse("{kaputt"));
        Assert.False(new InterfaceRule().AppliesTo(new AgentEntity { DeviceType = "Desktop" }));
    }

    [Fact]
    public void Rule_keeps_only_known_sections_in_order()
    {
        var rule = InterfaceRule.Parse(new InterfaceRule { Enabled = true, UserUpdates = true, Sections = ["vpn", "unbekannt", "device"] }.ToJson())!;
        Assert.Equal(["device", "vpn"], rule.Sections);
        Assert.True(rule is { Enabled: true, UserUpdates: true, Servers: false });
        // Eine Regel von vor 0.68.0 zeigt die Dateisuche nicht von selbst.
        Assert.DoesNotContain(InterfaceSections.Search, InterfaceRule.Parse("""{"enabled":true,"sections":["device","hardware","software","tools","updates","remote","vpn"]}""")!.Sections);
        Assert.Empty(InterfaceRule.Parse("""{"enabled":true,"sections":null}""")!.Sections);
        Assert.True(new InterfaceRule { Enabled = true, Servers = true, UserUpdates = true }.ToJson().Length <= 1000);
    }

    [Fact]
    public void Rule_keeps_its_own_order()
    {
        string[] order = ["vpn", "remote", "unbekannt", "vpn", "device"];
        var rule = InterfaceRule.Parse(new InterfaceRule { Enabled = true, Sections = ["device", "vpn", "search"], Order = order }.ToJson())!;
        Assert.Equal(["vpn", "device", "search"], rule.Sections);
        // Bereiche, die es beim Speichern noch nicht gab, stehen am Ende, nur die Übersicht vorn.
        Assert.Equal(["home", "vpn", "remote", "device", .. InterfaceSections.All.Except(["home", "vpn", "remote", "device"])], rule.Order!);
        Assert.Equal(InterfaceSections.All, InterfaceRule.Parse("{}")!.Order!);
        Assert.Equal(["device", "vpn"], InterfaceRule.Parse("""{"enabled":true,"sections":["device","vpn"]}""")!.Sections);
    }

    [Theory]
    [InlineData("Desktop", false, true, true)]
    [InlineData("Server", false, false, false)]
    [InlineData("Server", true, true, false)]
    public void Servers_need_their_own_switch_and_never_allow_updates(string type, bool servers, bool shown, bool updates)
    {
        var rule = new InterfaceRule { Enabled = true, Servers = servers, UserUpdates = true };
        var agent = new AgentEntity { OsPlatform = "windows", DeviceType = type };
        Assert.Equal(shown, rule.AppliesTo(agent));
        Assert.Equal(updates, rule.AllowsUpdates(agent));
        Assert.False((rule with { Sections = [InterfaceSections.Device] }).AllowsUpdates(agent));
        Assert.False((rule with { Sections = [] }).AppliesTo(agent));
    }

    [Theory]
    [InlineData(true, false, "0.54.0", false)]
    [InlineData(false, true, "0.54.0", true)]
    [InlineData(false, true, "0.53.0", false)] // ältere Agents zeigten dort ein VPN, das allen gehört
    public void Terminal_servers_follow_only_their_own_switch(bool servers, bool terminals, string version, bool shown)
    {
        var rule = new InterfaceRule { Enabled = true, Servers = servers, Terminals = terminals, UserUpdates = true };
        var agent = new AgentEntity { OsPlatform = "windows", DeviceType = "Server", AgentVersion = version, HealthJson = HealthStore.Serialize(new AgentHealthDto(null, null, null, null, TerminalServer: true)) };
        Assert.Equal(shown, rule.AppliesTo(agent));
        // Auch mit umgestelltem Gerätetyp installiert dort kein Benutzer Updates.
        Assert.False(rule.AllowsUpdates(new AgentEntity { OsPlatform = "windows", DeviceType = "Server", DeviceTypeOverride = "Workstation", AgentVersion = version, HealthJson = agent.HealthJson }));
    }

    [Theory]
    [InlineData("windows", "x64", "0.53.0", true)]
    [InlineData("windows", "x64", "0.52.0", false)]
    [InlineData("windows", "arm64", "0.53.0", false)]
    [InlineData("linux", "x64", "0.60.0", false)]
    [InlineData("macos", "arm64", "0.60.0", true)]
    [InlineData("macos", "x64", "0.60.0", true)]
    [InlineData("macos", "arm64", "0.59.0", false)]
    public void Only_windows_x64_and_mac_with_a_new_agent(string os, string arch, string version, bool expected)
        => Assert.Equal(expected, InterfaceSettings.CanShow(new AgentEntity { OsPlatform = os, Architecture = arch, AgentVersion = version }));

    [Fact]
    public void Window_quits_and_everything_is_denied_while_switched_off()
    {
        var requests = Requests();
        requests.Configure(Config(false, true, [.. InterfaceSections.All]));
        Assert.True(Assert.IsType<InterfaceState>(requests.Handle(new("state"), Anna)).Quit);
        foreach (var op in new[] { "device", "software", "updates", "inventory", "scan", "install", "endremote", "gibtesnicht", null })
            Assert.Equal("denied", ErrorOf(requests.Handle(new(op), Anna)));
    }

    [Fact]
    public void Hidden_sections_are_denied_by_the_service()
    {
        var requests = Requests();
        requests.Configure(Config(true, false, InterfaceSections.Device, InterfaceSections.Updates));
        Assert.Equal("denied", ErrorOf(requests.Handle(new("software"), Anna)));
        Assert.Equal("denied", ErrorOf(requests.Handle(new("endremote"), Anna)));
        Assert.Equal("denied", ErrorOf(requests.Handle(new("install"), Anna)));
        Assert.IsType<InterfaceUpdateLists>(requests.Handle(new("updates"), Anna));
        Assert.Equal("offline", ErrorOf(requests.Handle(new("inventory"), Anna)));
    }

    [Fact]
    public void Rule_survives_a_restart()
    {
        Requests().Configure(Config(true, false, InterfaceSections.Device));
        var again = Requests();
        Assert.True(again.Enabled);
        Assert.Equal("Beispiel GmbH", again.Config!.Company);
    }

    [Fact]
    public void Remote_sessions_belong_to_the_screen_they_show()
    {
        var remote = new ActiveRemoteSessions();
        Guid console = Guid.NewGuid(), other = Guid.NewGuid();
        remote.Add(new(console, "Technik", default, () => null, () => { }));
        var b = remote.Add(new(other, "Technik", default, () => 5, () => { }));
        Assert.Equal([console], remote.For(1, 1).Select(e => e.Id));
        Assert.Equal([other], remote.For(5, 1).Select(e => e.Id));
        Assert.Empty(remote.For(7, 1));
        remote.Remove(b);
        Assert.Empty(remote.For(5, 1));
    }

    [Fact]
    public void User_ends_only_the_session_on_the_own_screen()
    {
        var remote = new ActiveRemoteSessions();
        Guid own = Guid.NewGuid(), other = Guid.NewGuid();
        var ended = new List<Guid>();
        remote.Add(new(own, "Technik", default, () => 2, () => ended.Add(own)));
        remote.Add(new(other, "Technik", default, () => 5, () => ended.Add(other)));
        var requests = Requests(remote);
        requests.Configure(Config(true, false, InterfaceSections.Remote));
        Assert.Equal("none", ErrorOf(requests.Handle(new("endremote", other.ToString()), Anna)));
        Assert.True(Assert.IsType<InterfaceResult>(requests.Handle(new("endremote", own.ToString()), Anna)).Ok);
        Assert.Equal([own], ended);
    }

    [Theory]
    [InlineData("PC-01\\Anna", true)]
    [InlineData("anna", true)]
    [InlineData("PC-01\\bernd", false)]
    public void Software_of_other_accounts_stays_hidden(string owner, bool same) => Assert.Equal(same, InterfaceRequests.SameUser(owner, Anna.Account));

    [Fact]
    public async Task Lines_are_split_and_limited()
    {
        var reader = new LineReader(new MemoryStream(Encoding.UTF8.GetBytes("eins\nzwei\n12345678901234567890\n")), 16);
        Assert.Equal("eins", await reader.ReadAsync(default));
        Assert.Equal("zwei", await reader.ReadAsync(default));
        Assert.Null(await reader.ReadAsync(default));
    }
}
