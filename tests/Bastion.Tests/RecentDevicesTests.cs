using Bastion.Server.Recent;

namespace Bastion.Tests;

public class RecentDevicesTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    [Fact]
    public void Visit_KeepsPinnedAndLimits()
    {
        var list = new List<RecentDevices.Entry> { new(G(1), true) };
        for (var i = 2; i <= 12; i++) list = RecentDevices.Visit(list, G(i));
        Assert.Equal(G(1), list[0].Id);
        Assert.True(list[0].Pinned);
        Assert.Equal(1 + RecentDevices.MaxRecent, list.Count);
        Assert.Equal(G(12), list[1].Id);
        list = RecentDevices.Visit(list, G(1));
        Assert.True(list.Single(e => e.Id == G(1)).Pinned);
    }

    [Fact]
    public void Apply_And_Parse()
    {
        var list = RecentDevices.Apply([new(G(1), false), new(G(2), false)], "pin", G(2));
        Assert.True(list[1].Pinned);
        list = RecentDevices.Apply(list, "remove", G(1));
        Assert.Single(list);
        Assert.Equal(list, RecentDevices.Parse(RecentDevices.Serialize(list)));
        Assert.Empty(RecentDevices.Parse("kaputt"));
    }
}
