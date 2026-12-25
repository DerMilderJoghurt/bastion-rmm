using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Der kleine Agent in Go: was der Server aus seinen Angaben macht und wie er auf das Gerät kommt.</summary>
public class SmallAgentTests
{
    private static AgentEntity Agent(string? system, string[]? actions = null, string[]? channels = null) => new()
    {
        Hostname = "FW-01", OsPlatform = "freebsd", Architecture = "x64", AgentVersion = "0.85.0", SecretHash = [], SmallJson = system is null ? null : SmallAgents.Write(new(system, "freebsd", actions ?? [], channels ?? [])),
    };

    [Fact]
    public void Offers_only_what_the_device_reports()
    {
        var agent = Agent("opnsense", [AgentActions.Restart, AgentActions.FirewallConfig], [RemoteChannelKinds.Shell]);
        Assert.True(SmallAgents.Can(agent, AgentActions.Restart));
        Assert.False(SmallAgents.Can(agent, AgentActions.UpdateAction));
        Assert.True(SmallAgents.HasChannel(agent, RemoteChannelKinds.Shell));
        Assert.False(SmallAgents.HasChannel(agent, RemoteChannelKinds.Files));
        Assert.False(SmallAgents.Offers(agent, "remote"));
        Assert.True(ConfigBackups.Supports(agent));
        Assert.False(SmallAgents.Measures(agent.SmallJson));
    }

    [Fact]
    public void Big_agents_are_not_limited()
    {
        var agent = Agent(null);
        Assert.True(SmallAgents.Can(agent, AgentActions.UpdateAction));
        Assert.True(SmallAgents.HasChannel(agent, RemoteChannelKinds.Files));
        Assert.True(SmallAgents.Offers(agent, "remote"));
        Assert.True(SmallAgents.Measures(null));
        Assert.False(ConfigBackups.Supports(agent));
    }

    [Theory]
    [InlineData("opnsense", true, true)]
    [InlineData("pfsense", true, true)]
    [InlineData("openwrt", true, false)]
    [InlineData("synology", false, false)]
    [InlineData("freebsd", false, false)]
    public void Firewalls_and_routers_need_chosen_networks(string system, bool picks, bool firewall)
        => Assert.Equal((picks, firewall), (SmallAgents.PicksNetworks(Agent(system)), SmallAgents.IsFirewall(Agent(system))));

    [Fact]
    public void What_a_device_reports_is_cleaned()
    {
        var json = SmallAgents.Write(new("<b>", "rc\0d", ["svc.list", "svc.list", "böse aktion", "log"], null))!;
        Assert.DoesNotContain("<", json);
        Assert.DoesNotContain("\\u0000", json);
        var small = SmallAgents.Parse(json)!;
        Assert.Null(small.System);
        Assert.Equal(["log", "svc.list"], small.Actions);
        Assert.False(SmallAgents.Can("kaputt", "log"));
    }

    [Theory]
    [InlineData("linux", "x64", null, "linux-x64")]
    [InlineData("linux", "x64", "go-linux-x64", "go-linux-x64")]
    [InlineData("linux", "mipsle", "go-linux-mipsle", "go-linux-mipsle")]
    [InlineData("freebsd", "x64", "go-freebsd-x64", "go-freebsd-x64")]
    [InlineData("freebsd", "x64", null, null)]
    [InlineData("linux", "arm64", "ubuntu.24.04-arm64", "linux-arm64")]
    public void The_reported_package_decides(string platform, string architecture, string? reported, string? expected)
        => Assert.Equal(expected, AgentPackageCatalog.RidOf(platform, architecture, reported));

    [Fact]
    public void Install_script_is_filled_and_keeps_its_first_line()
    {
        var script = InstallScripts.Build(InstallTokens.Small, "Muster GmbH\nZentrale", DateTimeOffset.UtcNow.AddDays(1), "https://rmm.example.com/install/abc.small", "https://rmm.example.com", "bit_o'k", "");
        Assert.StartsWith("#!/bin/sh\n# Bastion RMM: Agent-Installation für Muster GmbH Zentrale\n", script);
        Assert.Contains("\nserver='https://rmm.example.com'\n", script);
        Assert.Contains("\ntoken='bit_o'\\''k'\n", script);
        Assert.StartsWith("#!/bin/sh", UninstallScripts.Script(InstallTokens.Small));
    }

    /// <summary>root arbeitet auf OPNsense und FreeBSD mit csh, deshalb steckt alles in „sh -c“. Ein fehlendes Ladeprogramm darf den Befehl nicht sprengen.</summary>
    [Fact]
    public void Commands_run_in_any_shell()
    {
        var commands = InstallScripts.For(InstallTokens.Small, "https://rmm.example.com/install/abc.small.sh");
        string[] all = [commands.Plain, commands.Force, commands.Quiet, commands.QuietForce, UninstallScripts.OneLiner(InstallTokens.Small, "https://rmm.example.com/uninstall/small.sh", true)];
        Assert.All(all, c => { Assert.StartsWith("sh -c '", c); Assert.EndsWith("'", c); Assert.DoesNotContain("sudo", c); Assert.DoesNotContain("!", c); });
        Assert.Contains("--force", commands.QuietForce);
        if (!File.Exists("/bin/sh")) return;
        foreach (var command in all)
        {
            var info = new ProcessStartInfo("/bin/sh") { RedirectStandardError = true };
            foreach (var a in new[] { "-n", "-c", command }) info.ArgumentList.Add(a);
            using var process = Process.Start(info)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
        }
    }

    [Fact]
    public void Every_package_belongs_to_one_system()
    {
        var small = AgentPackageCatalog.Platforms.Where(p => p.IsSmall).ToList();
        Assert.Equal(13, small.Count);
        Assert.All(small, p => { Assert.StartsWith("go-", p.Rid); Assert.Equal(p.Rid, p.ListName); });
        Assert.All(AgentPackageCatalog.Platforms.Where(p => !p.IsSmall), p => Assert.Contains(p.ListName, new[] { "x64", "arm64" }));
        // Dieselben Kennungen baut build.sh.
        var build = File.ReadAllText(Path.Combine(TestRepo(), "src", "Bastion.Agent.Go", "build.sh"));
        Assert.All(small, p => Assert.Contains(p.Rid.Split('-')[1], build));
    }

    [Fact]
    public void The_example_firewall_hands_out_what_its_history_names()
    {
        var now = DateTimeOffset.UtcNow;
        var machine = DemoMachine.All().Single(m => m.Firewall);
        var current = AreaRows.Read(DemoInventory.Build(machine, now).Snapshots![SystemAreas.FirewallHistory]).Single(r => r["state"] as string == "Aktuell");
        using var answer = JsonDocument.Parse(DemoFirewall.Backup(machine, now).Output!);
        using var gzip = new GZipStream(new MemoryStream(answer.RootElement.GetProperty("data").GetBytesFromBase64()), CompressionMode.Decompress);
        var sum = Convert.ToHexStringLower(SHA256.HashData(gzip));
        Assert.Equal(sum, answer.RootElement.GetProperty("sha256").GetString());
        Assert.Equal(sum, current["sha256"]);
    }

    private static string TestRepo() { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!File.Exists(Path.Combine(d.FullName, "CHANGELOG.md"))) d = d.Parent!; return d.FullName; }
}
