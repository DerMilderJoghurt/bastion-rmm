using Bastion.Server.Assignments;
using Bastion.Server.NetworkDevices;
using Xunit;

namespace Bastion.Tests;

/// <summary>Eigene und geänderte Gerätekategorien (ab 0.70.2).</summary>
public sealed class DeviceCategoryTests
{
    [Fact]
    public void BuiltInKindsUseKnownSymbolsAndColors()
    {
        Assert.All(NetworkDeviceKinds.BuiltIn, k => Assert.Contains(NetworkDeviceKinds.Symbols, s => s.Key == k.Symbol));
        Assert.All(NetworkDeviceKinds.BuiltIn, k => Assert.Contains(NetworkDeviceKinds.Colors, c => c.Key == k.Color));
        Assert.Equal(NetworkDeviceKinds.Symbols.Count, NetworkDeviceKinds.Symbols.Select(s => s.Key).Distinct().Count());
        Assert.All(NetworkDeviceKinds.Symbols, s => Assert.Matches("^[MmLlHhVvAaCcZz0-9 .,-]+$", s.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("kein JSON")]
    [InlineData("[]")]
    [InlineData("[null]")]
    public void BrokenListFallsBackToBuiltIn(string? json) => Assert.Equal(NetworkDeviceKinds.BuiltIn, DeviceCategories.Parse(json));

    [Fact]
    public void KeepsOrderAndOwnKindsAndAddsMissingOnes()
    {
        var list = DeviceCategories.Parse("""
            [{"key":"nas","label":"Speicher","symbol":"nas","color":"rot","active":false},{"key":"own-1","label":"Wallbox","symbol":"charger","color":"gruen","active":true},
             {"key":"own-2","label":"Unbekannt","symbol":"<script>","color":"gruen","active":true},{"key":"other","label":"Sonstiges","symbol":"other","color":"grau","active":true}]
            """);
        Assert.Equal(["nas", "own-1"], list.Take(2).Select(k => k.Key));
        Assert.Equal("Speicher", list[0].Label);
        Assert.False(list[0].Active);
        Assert.True(list[1].Own);
        Assert.False(list[0].Own);
        Assert.DoesNotContain(list, k => k.Key == "own-2");
        Assert.Equal(NetworkDeviceKinds.Other, list[^1].Key);
        Assert.Equal(NetworkDeviceKinds.BuiltIn.Count + 1, list.Count);
    }

    [Theory]
    [InlineData("Server", null, "server")]
    [InlineData("Workstation", true, "notebook")]
    [InlineData("Workstation", false, "workstation")]
    [InlineData(null, null, "workstation")]
    public void AgentsGetACategory(string? type, bool? laptop, string key) => Assert.Equal(key, NetworkDeviceKinds.ForAgent(type, laptop).Key);

    [Fact]
    public void OldRulesWithNamesKeepWorking()
    {
        var filter = AssignmentFilter.Parse("""{"op":"and","items":[{"field":"category","cmp":"eq","value":"Drucker"},{"op":"or","items":[{"field":"name","cmp":"eq","value":"Drucker"}]}]}""");
        Assert.Equal("printer", filter.Items![0].Value);
        Assert.Equal("Drucker", filter.Items[1].Items![0].Value);
        DeviceCategories.Replace(filter, "printer", "scanner");
        Assert.Equal("scanner", filter.Items[0].Value);
    }
}
