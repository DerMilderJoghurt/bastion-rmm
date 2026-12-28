using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.ServerRoles;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Reiter „Serverrollen“: ein Reiter für alles, was auf einem Server läuft.</summary>
public class ServerRoleTests
{
    private static readonly AgentHealthDto Everything = new(null, null, null, null, HyperV: true, Server: true, Docker: true, Proxmox: true, TerminalServer: true);
    private static string Json(object value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
    private static IReadOnlyList<ShownRole> Shown(AgentHealthDto? health, params (string Kind, object Data)[] saved)
        => ServerRoleBook.Of(ServerRoleBook.All, new RoleSource(new AgentEntity(), health, saved.ToDictionary(s => s.Kind, s => s.Data as string ?? Json(s.Data))));
    private static ContainerDto Container(string name, string state, string? health = null) => new(name, name, "image", state, "", [], null, null, null, null, null, health);
    private static VmDto Vm(string name, string state) => new(name, name, state, 0, 0, 0, 0, 0);

    /// <summary>In Lesezeichen, im Activity Feed und in Verweisen stehen diese Adressen seit langem.</summary>
    [Fact]
    public void Old_addresses_stay() => Assert.All(["roles", "hyperv", "sessions", "docker", "proxmox"], key => Assert.NotNull(ServerRoleBook.Find(key)));

    [Fact]
    public void Every_entry_is_complete()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "BastionRmm.slnx"))) root = Path.GetDirectoryName(root)!;
        Assert.Equal(ServerRoleBook.All.Count, ServerRoleBook.All.Select(r => r.Key).Append(ServerRoleBook.AnyKey).Distinct().Count() - 1);
        foreach (var r in ServerRoleBook.All)
        {
            Assert.Matches("^[a-z]+$", r.Key);
            Assert.Contains(r.Group, RoleGroups.All);
            Assert.True(FinerPermissionTests.Asks(r.Permission), r.Key);
            Assert.True(File.Exists(Path.Combine(root, "src/Bastion.Server/Pages/Devices", r.View + ".cshtml")), r.View);
            Assert.Matches(new Regex("^M[0-9a-zA-Z .-]+$"), r.Icon);
            Assert.NotEmpty(r.Kinds);
        }
    }

    [Fact]
    public void Nothing_found_means_no_tab()
    {
        Assert.Empty(Shown(null));
        Assert.Empty(Shown(new AgentHealthDto(null, null, null, null)));
        Assert.Null(ServerRoleBook.Worst([]));
    }

    [Fact]
    public void The_menu_follows_the_groups_and_ends_with_the_windows_features()
    {
        Assert.Equal(["sessions", "hyperv", "proxmox", "docker", "roles"], Shown(Everything).Select(r => r.Role.Key));
        // Auch mit einem einzigen Dienst.
        Assert.Equal(["docker"], Shown(new AgentHealthDto(null, null, null, null, Docker: true)).Select(r => r.Role.Key));
    }

    /// <summary>Ein PC ist kein Server: Backup oder Hyper-V steht dort unter eigenem Namen.</summary>
    [Theory]
    [InlineData("windows", "Server", null, true)]
    [InlineData("linux", null, null, true)]
    [InlineData("linux", "NAS", null, true)]
    [InlineData("windows", "Workstation", null, false)]
    [InlineData("windows", "Server", "Workstation", false)]
    [InlineData("windows", "Workstation", "Server", true)]
    [InlineData("macos", null, null, false)]
    public void Only_servers_have_the_common_tab(string platform, string? detected, string? chosen, bool server)
    {
        var agent = new AgentEntity { OsPlatform = platform, DeviceType = detected, DeviceTypeOverride = chosen };
        var roles = Shown(new AgentHealthDto(null, null, null, null, HyperV: true), (BackupAreas.Jobs, """[{"title":"PC"}]"""));
        Assert.Equal(server ? [(ServerRoleBook.AnyKey, "Serverrollen")] : [("hyperv", "Hyper-V"), ("backup", "Backup")], ServerRoleBook.Tabs(agent, roles));
        Assert.Equal(server ? "Serverrollen" : "Auf diesem Gerät", ServerRoleBook.TitleFor(agent));
        Assert.Empty(ServerRoleBook.Tabs(agent, []));
    }

    [Fact]
    public void Tiles_say_how_it_is_going()
    {
        var shown = Shown(Everything, (AgentActions.HyperVList, new[] { Vm("a", "running"), Vm("b", "off"), Vm("c", "running") }), (AgentActions.TerminalSessions, Array.Empty<object>()), (AgentActions.Roles, new[] { new RoleDto("a", "a", "role", null) }),
            (AgentActions.DockerList, new[] { Container("web", "running", "healthy"), Container("alt", "exited") }), (AgentActions.ProxmoxList, "kaputt"));
        string? Text(string key) => shown.First(r => r.Role.Key == key).Stand?.Text;
        Assert.Equal("2 von 3 VMs laufen", Text("hyperv"));
        Assert.Equal("Niemand angemeldet", Text("sessions"));
        Assert.Equal("1 Einträge installiert", Text("roles"));
        Assert.Equal("1 von 2 Containern laufen", Text("docker"));
        Assert.Null(Text("proxmox")); // unlesbar zählt wie „noch kein Stand“
        Assert.Null(ServerRoleBook.Worst(shown));
    }

    [Theory]
    [InlineData("restarting", null, "Container web startet immer wieder neu")]
    [InlineData("running", "unhealthy", "Container web meldet ein Problem")]
    public void A_container_in_trouble_shows_up_first(string state, string? health, string text)
    {
        var shown = Shown(Everything, (AgentActions.DockerList, new[] { Container("web", state, health), Container("db", "running") }));
        Assert.Equal(("docker", RoleStand.Warn, text), (ServerRoleBook.Worst(shown)!.Role.Key, ServerRoleBook.Worst(shown)!.Tone, ServerRoleBook.Worst(shown)!.Stand!.Text));
        Assert.Equal("docker", ServerRoleBook.ByUrgency(shown).First().Role.Key);
        Assert.Equal("sessions", shown[0].Role.Key); // im Menü bleibt die Reihenfolge
    }
}
