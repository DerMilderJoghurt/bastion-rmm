using Bastion.Agent.Actions;
using Bastion.Server.Agents;
using Bastion.Server.Customers;

namespace Bastion.Tests;

public class InventoryTabTests
{
    private const string Vm = "6a7f1f0e-2d3b-4c5a-9e8f-1a2b3c4d5e6f";
    private const string Cp = "0b1c2d3e-4f50-4617-8899-aabbccddeeff";

    [Fact]
    public void HyperV_Validate_AcceptsKnownOpsOnly()
    {
        Assert.Null(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "start" }, out var env));
        Assert.Equal(Vm, env["id"]);
        Assert.NotNull(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "format c:" }, out _));
        Assert.NotNull(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = "'; Remove-Item", ["op"] = "start" }, out _));
    }

    [Fact]
    public void HyperV_Validate_Checkpoints()
    {
        Assert.Null(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "checkpoint", ["name"] = "" }, out var env));
        Assert.StartsWith("Bastion ", env["name"]);
        Assert.NotNull(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "checkpoint", ["name"] = new string('x', 101) }, out _));
        Assert.NotNull(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "checkpoint", ["name"] = "a\nb" }, out _));
        Assert.NotNull(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "restore" }, out _));
        Assert.Null(HyperVActions.Validate(new Dictionary<string, string> { ["id"] = Vm, ["op"] = "deletecheckpoint", ["checkpoint"] = Cp }, out env));
        Assert.Equal(Cp, env["checkpoint"]);
    }

    [Fact]
    public void HyperV_ParseDetail_MapsStateMacAndCheckpoints()
    {
        var json = $$"""
            {"vm":{"id":"{{Vm}}","name":"Test-VM","state":"Running","cpu":7,"memoryAssigned":4294967296,"memoryDemand":2147483648,"uptime":3600,"checkpoints":1},
             "guestOs":"Windows Server","guestName":"vm.example.local","generation":2,"version":"12.0","integration":"6 von 6 aktiv","autoStart":"StartIfRunning",
             "processors":4,"memoryStartup":4294967296,"dynamicMemory":true,"memoryMin":536870912,"memoryMax":8589934592,
             "network":[{"name":"Netzwerkkarte","switch":"Extern","addresses":["10.0.0.5"],"mac":"00155D010203","vlan":20}],
             "disks":[{"path":"D:\\VMs\\test.vhdx","controller":"SCSI 0:0","type":"Dynamic","format":"VHDX","size":100,"used":50}],
             "checkpoints":[{"id":"{{Cp}}","name":"Vor Update","created":"2026-12-01T10:00:00.0000000+01:00","parent":null}]}
            """;
        var d = HyperVActions.ParseDetail(json)!;
        Assert.Equal("running", d.Vm.State);
        Assert.Equal("00:15:5D:01:02:03", d.Network[0].Mac);
        Assert.Equal(20, d.Network[0].Vlan);
        Assert.Equal("Starten, wenn zuvor gelaufen", d.AutoStart);
        Assert.Single(d.Checkpoints);
        Assert.NotNull(d.Checkpoints[0].Created);
    }

    [Fact]
    public void Roles_Parse_MapsTypes()
    {
        var list = RolesActions.Parse("""[{"name":"Hyper-V","displayName":"Hyper-V","type":"Role","parent":""},{"name":"FS-SMB1","displayName":"SMB 1.0","type":"Feature","parent":null},{"name":"Web-Server","displayName":"Webserver","type":"Role Service","parent":"Web"}]""");
        Assert.Equal(["role", "feature", "roleservice"], list.Select(r => r.Type));
        Assert.Null(list[0].Parent);
        Assert.Equal("Web", list[2].Parent);
    }

    [Fact]
    public void InstallToken_WellFormed()
    {
        Assert.True(InstallTokens.IsWellFormed("bit_" + Bastion.Server.Auth.SecretHasher.NewSecret()));
        Assert.False(InstallTokens.IsWellFormed("bst_abcdefghijkl"));
        Assert.False(InstallTokens.IsWellFormed("bit_abc/../def12"));
        Assert.False(InstallTokens.IsWellFormed(null));
    }

    [Fact]
    public void InstallScripts_QuoteValuesAndCheckHash()
    {
        const string url = "https://rmm.example.com/install/bit_x";
        var ps = InstallScripts.Build("windows", "Kunde · O'Brien\nNeu", DateTimeOffset.UnixEpoch, url, "https://rmm.example.com", "bit_x'y", "");
        Assert.StartsWith("# Bastion RMM: Agent-Installation für Kunde · O'Brien Neu\n", ps);
        Assert.Contains("$EnrollmentToken = 'bit_x''y',", ps);
        Assert.Contains($"$ServerUrl = 'https://rmm.example.com',", ps);
        Assert.Contains("$ServerCertificateThumbprint = '',", ps);
        Assert.Contains($"$Source = '{url}',", ps);
        var sh = InstallScripts.Build("linux", "Test", DateTimeOffset.MaxValue, url, "https://rmm.example.com", "bit_x'y", "AA");
        Assert.StartsWith("#!/bin/sh\n# Bastion RMM: Agent-Installation für Test\n", sh);
        Assert.Contains("\nserver='https://rmm.example.com'\ntoken='bit_x'\\''y'\nthumbprint='AA'\nsource='" + url + "'\n", sh);
        Assert.DoesNotContain('\r', sh);
        Assert.Equal($"curl -fsSL '{url}.sh' | sudo sh", InstallScripts.For("linux", url + ".sh").Plain);
        var quiet = InstallScripts.For("windows", url + ".ps1").QuietForce;
        Assert.EndsWith(" -Force; exit (Get-Variable LASTEXITCODE -ValueOnly)\"", quiet);
        // In einer PowerShell eingefügt würde alles mit $ schon vorher ersetzt.
        Assert.DoesNotContain('$', quiet);
    }

    [Fact]
    public void InstallScripts_ListPackagesOnlyForAnActiveToken()
    {
        InstallScripts.Package[] packages = [new("x64", "https://rmm.example.com/a?t=1", "ABCDEF"), new("arm64", "https://rmm.example.com/b?t=2", "12")];
        Assert.Equal("active\nx64 https://rmm.example.com/a?t=1 abcdef\narm64 https://rmm.example.com/b?t=2 12\n", InstallScripts.List("active", packages));
        Assert.Equal("expired\n", InstallScripts.List("expired", packages));
    }
}
