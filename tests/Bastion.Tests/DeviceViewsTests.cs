using System.Text.Json;
using Bastion.Server.Recent;

namespace Bastion.Tests;

public class DeviceViewsTests
{
    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();

    [Fact]
    public void Clean_RejectsBadInput()
    {
        Assert.Null(DeviceViews.Clean("", J("{}"), ""));
        Assert.Null(DeviceViews.Clean("a\u0001", J("{}"), ""));
        Assert.Null(DeviceViews.Clean("a", J("[1]"), ""));
        Assert.Null(DeviceViews.Clean("a", J("{\"q\":\"" + new string('x', 9000) + "\"}"), ""));
        Assert.Equal(80, DeviceViews.Clean(new string('n', 200), J("{}"), "")!.Name.Length);
    }

    [Fact]
    public void Save_ReplacesSameNameInPlaceAndDeleteWorks()
    {
        var list = DeviceViews.Save([], DeviceViews.Clean("Server", J("{\"quick\":[\"server\"]}"), "")!);
        list = DeviceViews.Save(list, DeviceViews.Clean("Offline", J("{}"), "")!);
        list = DeviceViews.Save(list, DeviceViews.Clean("server", J("{\"quick\":[]}"), "c:x")!);
        Assert.Equal(["server", "Offline"], list.Select(v => v.Name));
        var back = DeviceViews.Parse(DeviceViews.Serialize(list));
        Assert.Equal("c:x", back[0].Scope);
        Assert.Single(DeviceViews.Delete(back, "SERVER"));
    }

    [Fact]
    public void CockpitTiles_OnlyKnownOnes()
    {
        Assert.Equal(["online", "removed"], CockpitTiles.Clean(["removed", "<script>", "online", "online"]));
        Assert.Null(CockpitTiles.Parse(null));
        Assert.Null(CockpitTiles.Parse("{kaputt"));
        Assert.Empty(CockpitTiles.Parse("[]")!);
    }

    [Fact]
    public void Columns_OnlyKnownKeyShapes()
    {
        var id = Guid.NewGuid();
        var cols = DeviceViews.CleanColumns(["customer", "site", "customer", "cf:" + id, "cf:kaputt", "<script>", "ram"]);
        Assert.Equal(["customer", "site", "cf:" + id, "ram"], cols);
        Assert.Null(DeviceViews.ParseColumns("{kaputt"));
    }
}
