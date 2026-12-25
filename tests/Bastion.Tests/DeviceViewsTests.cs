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
    public void Change_overwrites_renames_and_colors()
    {
        static DeviceViews.ChangeRequest Req(string op, string name, string? state = null, string? color = null, string? newName = null) => new(op, name, state is null ? null : J(state), null, null, color, newName);
        var list = DeviceViews.Change([], Req("save", "Server", """{"q":"a"}""", "#22c55e"))!;
        list = DeviceViews.Change(list, Req("save", "Offline", """{"q":"b"}""", ""))!;
        Assert.Equal(["#22c55e", null], list.Select(v => v.Color));
        // Überschreiben ändert nur den Filter.
        list = DeviceViews.Change(list, Req("save", "Server", """{"q":"c"}"""))!;
        Assert.Equal(("Server", "c", "#22c55e"), (list[0].Name, list[0].State.GetProperty("q").GetString(), list[0].Color));
        // Bearbeiten ändert nur Name und Farbe und lässt die Reihenfolge stehen.
        list = DeviceViews.Change(list, Req("edit", "server", color: "#ef4444", newName: "Alle Server"))!;
        Assert.Equal(["Alle Server", "Offline"], list.Select(v => v.Name));
        Assert.Equal(("c", "#ef4444"), (list[0].State.GetProperty("q").GetString(), list[0].Color));
        Assert.Null(DeviceViews.Change(list, Req("edit", "Offline", color: "", newName: "alle server")));
        Assert.Null(DeviceViews.Change(list, Req("edit", "Fehlt", color: "", newName: "x")));
        Assert.Null(DeviceViews.Change(list, Req("save", "x", "{}", "red;background:url(x)")));
        Assert.Null(DeviceViews.Change(list, Req("drop", "Offline")));
        Assert.Equal("fest", DeviceViews.Change(list, Req("save", "x", "{}"), "fest")![2].Scope);
        Assert.Single(DeviceViews.Change(list, Req("delete", "Offline"))!);
        // Vorlagen von vor der 0.75.0 haben keine Farbe.
        Assert.Null(Assert.Single(DeviceViews.Parse("""[{"name":"Alt","state":{},"scope":""}]""")).Color);
    }

    [Fact]
    public void Columns_OnlyKnownKeyShapes()
    {
        var id = Guid.NewGuid();
        var cols = DeviceViews.CleanColumns(["customer", "site", "customer", "cf:" + id, "cf:kaputt", "<script>", "ram"]);
        Assert.Equal(["customer", "site", "cf:" + id, "ram"], cols);
    }

    [Fact]
    public void Alte_Spaltenauswahl_bekommt_neue_Spalten_genau_einmal()
    {
        var old = ColumnLayouts.Devices("""["customer","agent","seen"]""");
        Assert.Equal(["customer", "agent", "updates", "seen", "session", "checks"], old.Columns);
        Assert.True(old.Auto);
        // Danach ist die Auswahl in der neuen Form gespeichert, eine ausgeblendete Spalte bleibt weg.
        Assert.Equal(["customer", "agent"], ColumnLayouts.Devices(new ColumnLayout(["customer", "agent"]).Serialize()).Columns);
        Assert.Equal(["customer", "updates", "session", "checks"], ColumnLayouts.Devices("""["customer"]""").Columns);
        // Wer „Sitzung“ schon einmal bekommen und ausgeblendet hat, bekommt nur „Checks“ dazu.
        Assert.Equal(["customer", "user", "status", "checks", "os"], ColumnLayouts.Devices("""{"columns":["customer","user","status","os"],"auto":true,"rev":1}""").Columns);
        Assert.Null(ColumnLayouts.Devices(null).Columns);
        Assert.Null(ColumnLayouts.Devices("{kaputt").Columns);
        Assert.Null(ColumnLayouts.Devices("[]").Columns);
    }

    [Theory]
    [InlineData("""["customer","os","ram","osRelease","serial"]""", "customer,os,osFeature,osBuild,ram,serial")]
    [InlineData("""["customer","osRelease","serial"]""", "customer,osFeature,osBuild,serial")]
    [InlineData("""["os"]""", "os,osFeature,osBuild")]
    [InlineData("""["ram"]""", "ram")]
    public void Hardware_uebernimmt_OS_Release(string saved, string expected) => Assert.Equal(expected, string.Join(',', ColumnLayouts.Hardware(saved).Columns!));

    [Fact]
    public void Breiten_bleiben_in_Grenzen()
    {
        var layout = new ColumnLayout(["os"], new() { ["os"] = 5, ["ram"] = 99999, ["<script>"] = 100 }, Auto: false).Clean();
        Assert.Equal(new Dictionary<string, int> { ["os"] = ColumnLayout.MinWidth, ["ram"] = ColumnLayout.MaxWidth }, layout.Widths);
        Assert.False(ColumnLayouts.Hardware(layout.Serialize()).Auto);
        Assert.Equal(ColumnLayout.MinWidth, ColumnLayouts.Hardware(layout.Serialize()).Widths!["os"]);
        // Ohne eigene Breiten gibt es nichts Festes, und alles ab Werk braucht keinen Eintrag.
        Assert.True(new ColumnLayout(["os"], [], Auto: false).Clean().Auto);
        Assert.Null(new ColumnLayout([], []).Clean().Serialize());
    }

    [Theory]
    [InlineData("""{"OsUpdates":null,"AppUpdates":null}""", null, null)] // unbekannt ist nicht „keine“
    [InlineData("""{"OsUpdates":0,"AppUpdates":0}""", 0, 0)]
    [InlineData("""{"OsUpdates":null,"AppUpdates":2}""", 2, null)]
    [InlineData("""{"OsUpdates":3,"AppUpdates":1}""", 4, 3)]
    [InlineData("kaputt", null, null)]
    [InlineData(null, null, null)]
    public void Updates_zaehlen_und_Unbekanntes_bleibt_unbekannt(string? health, int? total, int? system) => Assert.Equal((total, system), Bastion.Server.Pages.IndexModel.UpdateCounts(health));
}
