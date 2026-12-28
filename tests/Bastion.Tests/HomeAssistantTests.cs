using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Queue;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Bastion.Extensions;

namespace Bastion.Tests;

/// <summary>Home Assistant OS mit der App „Bastion Agent“ (ab 0.83.0).</summary>
public class HomeAssistantTests
{
    private static string App(string file) => Repository("homeassistant", "bastion_agent", file);
    private static string Repository(params string[] path)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        return File.ReadAllText(Path.Combine([folder.FullName, .. path]));
    }

    [Theory]
    [InlineData("homeassistant", null, "homeassistant")]
    [InlineData("homeassistant", "homeassistant", "homeassistant")]
    [InlineData("any", "homeassistant", "homeassistant")]
    [InlineData("small", "homeassistant", null)]
    [InlineData("homeassistant", "windows", null)]
    public void The_app_asks_with_every_token_the_same_way(string token, string? asked, string? expected) => Assert.Equal(expected, InstallTokens.SystemFor(token, asked));

    [Fact]
    public void The_app_loads_packages_that_exist()
    {
        Assert.All(HomeAssistantApp.Rids, rid => Assert.Contains(AgentPackageCatalog.Platforms, p => p.Rid == rid && p.Os == AgentOs.Small));
        var script = App("run.sh");
        Assert.All(HomeAssistantApp.Rids, rid => Assert.Contains("rid=" + rid + " ", script));
        // Diese Antworten des Servers muss das Skript kennen.
        Assert.All(["active", "expired", "revoked", "exhausted"], s => Assert.Contains($"        {s}) ", script));
    }

    /// <summary>Was in Bastion zum Eintragen steht, muss in der App auch so heißen.</summary>
    [Fact]
    public void The_dialog_uses_the_names_of_the_app()
    {
        var names = App(Path.Combine("translations", "de.yaml"));
        Assert.All(["Server-Adresse", "Installations-Token"], n => Assert.Contains("name: " + n + "\n", names));
        Assert.StartsWith("https://my.home-assistant.io/redirect/supervisor_add_addon_repository/?repository_url=https%3A%2F%2F", HomeAssistantApp.AddLink);
    }

    [Theory]
    [InlineData("""{"name":"Vor dem Umbau","full":true,"core":true,"apps":["core_mosquitto"]}""", "Home Assistant: Vor dem Umbau, Vollständig")]
    [InlineData("""{"name":"Nur Teile","full":false,"core":true,"apps":["core_mosquitto","core_ssh"]}""", "Home Assistant: Nur Teile, Home Assistant Core, 2 Apps")]
    [InlineData("""{"name":"Eine","full":false,"core":false,"apps":["core_mosquitto"]}""", "Home Assistant: Eine, 1 App")]
    [InlineData("""{"name":"","full":true}""", "Home Assistant: Vollständig")]
    public void A_backup_is_named_in_the_feed(string data, string expected)
    {
        var op = SystemOps.Find(SystemAreas.HomeAssistantBackups, "create")!;
        Assert.Equal((Permissions.BackupStart, false), (op.Permission, op.Queue));
        Assert.Equal(expected, op.Text!((JsonObject)JsonNode.Parse(data)!));
    }

    [Fact]
    public void Logs_need_their_own_right_and_apps_the_one_for_services()
    {
        Assert.All([SystemAreas.HomeAssistantSystem, SystemAreas.HomeAssistantApps], a => Assert.Equal(["log"], SystemOps.Allowed(a, p => p == Permissions.EventsView)));
        Assert.Equal(["start", "stop", "restart"], SystemOps.Allowed(SystemAreas.HomeAssistantApps, p => p is Permissions.ServicesControlStart or Permissions.ServicesControlStop or Permissions.ServicesControlRestart));
    }

    /// <summary>Für die Apps gibt es keine Liste mit Schwachstellen. Der Name „Alpine“ aus dem Container darf nicht dazu führen, dass verglichen wird.</summary>
    [Fact]
    public void Apps_are_not_compared_with_vulnerability_lists()
    {
        var device = new AgentEntity { Hostname = "HA-01", OsPlatform = "linux", OsDescription = "Home Assistant OS 18.1", OsVersion = "18.1", Architecture = "arm64", AgentVersion = "0.86.0", SecretHash = [], SmallJson = SmallAgents.Write(new("homeassistant", "homeassistant", [], [])) };
        Assert.False(VulnMatcher.Covers(device));
        Assert.True(SmallAgents.IsHomeAssistant(device));
        Assert.Equal("Home Assistant OS", SmallAgents.SystemName(SmallAgents.SystemOf(device)));
    }

    [Theory]
    [InlineData("ha.apps", true)]
    [InlineData("opn.vpn", true)]
    [InlineData("sys.usage", false)]
    public void Only_special_areas_may_be_missing(string kind, bool special) => Assert.Equal(special, SystemAreas.IsSpecial(kind));

    /// <summary>Eine Quelle, die Bastion für eine ausgeschaltete Erweiterung hält, fällt aus der Liste der Updates.</summary>
    [Fact]
    public void Every_source_of_the_go_agent_is_known()
    {
        var line = Repository("src", "Bastion.Agent.Go", "unix", "pkgs", "managers.go").Split('\n').Single(l => l.StartsWith("var names = ", StringComparison.Ordinal));
        var names = line[(line.IndexOf('{') + 1)..line.IndexOf('}')].Split(',').Select(n => n.Trim(' ', '"')).ToList();
        Assert.Contains("homeassistant", names);
        Assert.All(names, n => Assert.False(ExtensionPackage.IsId(n), n));
    }
}
