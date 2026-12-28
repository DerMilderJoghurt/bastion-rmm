using System.Net;
using Bastion.Agent.Actions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Jobs;
using Bastion.Server.Packages;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

public class AgentActionTests
{
    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF")]
    [InlineData("aa-bb-cc-dd-ee-ff")]
    [InlineData("aabbccddeeff")]
    public void ParsesMac(string text) => Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF }, AgentActionRunner.ParseMac(text));

    [Theory]
    [InlineData("AA:BB:CC:DD:EE")]
    [InlineData("AA:BB:CC:DD:EE:FF:00")]
    [InlineData("zz:bb:cc:dd:ee:ff")]
    public void RejectsBadMac(string text) => Assert.Null(AgentActionRunner.ParseMac(text));

    [Fact]
    public void MagicPacketHasSixFfAndSixteenMacs()
    {
        var mac = new byte[] { 1, 2, 3, 4, 5, 6 };
        var p = AgentActionRunner.MagicPacket(mac);
        Assert.Equal(102, p.Length);
        Assert.All(p[..6], b => Assert.Equal(0xFF, b));
        for (var i = 0; i < 16; i++) Assert.Equal(mac, p[(6 + i * 6)..(12 + i * 6)]);
    }

    [Fact]
    public void SubnetBroadcast()
    {
        Assert.Equal(IPAddress.Parse("10.1.2.255"), AgentActionRunner.SubnetBroadcast(IPAddress.Parse("10.1.2.34"), IPAddress.Parse("255.255.255.0")));
        Assert.Equal(IPAddress.Parse("172.16.7.255"), AgentActionRunner.SubnetBroadcast(IPAddress.Parse("172.16.4.9"), IPAddress.Parse("255.255.252.0")));
        Assert.Null(AgentActionRunner.SubnetBroadcast(IPAddress.Parse("10.0.0.1"), null));
    }

    [Fact]
    public async Task LogReturnsTail()
    {
        var buffer = new LogBuffer();
        for (var i = 0; i < 30; i++) buffer.Add($"Zeile {i}");
        var runner = new AgentActionRunner(buffer, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentActionRunner>.Instance, new ProcessActions(), new UpdateManager(Microsoft.Extensions.Logging.Abstractions.NullLogger<UpdateManager>.Instance), null!, null!, new Bastion.Agent.Discovery.NetworkDevices(Microsoft.Extensions.Logging.Abstractions.NullLogger<Bastion.Agent.Discovery.NetworkDevices>.Instance), null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        var r = await runner.RunAsync(new(Bastion.Shared.Contracts.AgentActions.Log, new Dictionary<string, string> { ["lines"] = "10" }, "test"));
        Assert.True(r.Ok);
        Assert.Equal(10, r.Output!.Split('\n').Length);
        Assert.EndsWith("Zeile 29", r.Output);
    }

    [Fact]
    public async Task UnknownAndInvalidAreRejected()
    {
        var runner = new AgentActionRunner(new LogBuffer(), null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentActionRunner>.Instance, new ProcessActions(), new UpdateManager(Microsoft.Extensions.Logging.Abstractions.NullLogger<UpdateManager>.Instance), null!, null!, new Bastion.Agent.Discovery.NetworkDevices(Microsoft.Extensions.Logging.Abstractions.NullLogger<Bastion.Agent.Discovery.NetworkDevices>.Instance), null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        Assert.False((await runner.RunAsync(new("rm -rf", new Dictionary<string, string>(), "test"))).Ok);
        Assert.False((await runner.RunAsync(new(Bastion.Shared.Contracts.AgentActions.TimeZone, new Dictionary<string, string> { ["timezone"] = "Europe/Berlin; reboot" }, "test"))).Ok);
        Assert.False((await runner.RunAsync(new(Bastion.Shared.Contracts.AgentActions.WakeOnLan, new Dictionary<string, string> { ["macs"] = "nonsense" }, "test"))).Ok);
        Assert.False((await runner.RunAsync(new(Bastion.Shared.Contracts.AgentActions.Message, new Dictionary<string, string> { ["message"] = "  " }, "test"))).Ok);
    }

    /// <summary>Ist das Gerät mitten im Auftrag weg, weiß niemand, ob es ihn noch ausgeführt hat. Pakete kommen später noch einmal dran, ein Job nennt die Verbindung als Grund.</summary>
    [Fact]
    public void Abgebrochene_Verbindung_ist_keine_Ablehnung()
    {
        Assert.True(PackageService.Later(new(false, AgentActionService.Lost)));
        Assert.False(PackageService.Later(new(false, "Der Agent konnte den Auftrag nicht annehmen. Bitte Agent aktualisieren.")));
        Assert.Equal("lost", JobCauses.Of(new JobEntity { Kind = JobKinds.Cmd }, new JobRunEntity { State = JobRunEntity.Failed, Message = AgentActionService.Lost })?.Key);
    }
}
