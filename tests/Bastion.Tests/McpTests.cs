using System.Text.Json.Nodes;
using Bastion.Server.Api;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Bastion.Tests;

/// <summary>Der MCP-Server (ab 0.94.0): Geändert wird nur über einen Plan, und Kennwörter stehen in keinem.</summary>
public sealed class McpTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Mine = Guid.NewGuid(), Other = Guid.NewGuid();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = T0;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static McpPlan Plan(DateTimeOffset until, Guid? key = null) => new(McpPlans.NewId(), key ?? Mine, Operations.All[0], [], null, until, [], "", "");

    [Fact]
    public void Ein_Plan_gilt_einmal_eine_halbe_Stunde_und_nur_fuer_seinen_Key()
    {
        var clock = new Clock();
        var plans = new McpPlans(clock);
        var plan = Plan(T0 + McpPlans.Lifetime);
        plans.Add(plan);
        Assert.Null(plans.Find(plan.Id, Other));
        Assert.Same(plan, plans.Find(plan.Id, Mine));
        Assert.True(plans.Take(plan));
        Assert.False(plans.Take(plan));
        Assert.Null(plans.Find(plan.Id, Mine));
        var late = Plan(T0 + McpPlans.Lifetime);
        plans.Add(late);
        clock.Now = T0 + McpPlans.Lifetime;
        Assert.Null(plans.Find(late.Id, Mine));
    }

    [Fact]
    public void Zu_viele_offene_Plaene_verdraengen_nur_die_eigenen_aeltesten()
    {
        var plans = new McpPlans(new Clock());
        var foreign = Plan(T0.AddMinutes(1), Other);
        plans.Add(foreign);
        var own = Enumerable.Range(0, 51).Select(i => Plan(T0.AddMinutes(1).AddSeconds(i))).ToList();
        own.ForEach(plans.Add);
        Assert.Null(plans.Find(own[0].Id, Mine));
        Assert.All(own.Skip(1), p => Assert.NotNull(plans.Find(p.Id, Mine)));
        Assert.NotNull(plans.Find(foreign.Id, Other));
    }

    [Fact]
    public void Kennwoerter_stehen_nicht_im_Plan()
    {
        var shown = McpNames.Masked(JsonNode.Parse("""{"name":"Drucker","password":"geheim","snmp":{"community":"intern","port":161},"authKeys":["a","b"],"clearPassword":true,"token":""}"""))!;
        Assert.Equal("""{"name":"Drucker","password":"X","snmp":{"community":"X","port":161},"authKeys":["X","X"],"clearPassword":true,"token":""}""", shown.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Replace("••••••", "X"));
    }

    [Fact]
    public void Ids_werden_auch_in_Listen_gefunden()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var args = new JsonObject { ["id"] = a.ToString(), ["rule"] = new JsonObject { ["customers"] = new JsonArray(b.ToString()) }, ["devices"] = $"{c}, x", ["name"] = "Test" };
        Assert.Equal([("id", a), ("customers", b), ("devices", c)], McpNames.Ids(args));
    }

    [Fact]
    public void Eigene_Werkzeuge_lesen_nur_und_API_Keys_bleiben_aussen_vor()
    {
        Assert.All(McpTools.Direct, id => Assert.True(Operations.All.Single(o => o.Id == id).Reads));
        Assert.All(McpTools.Closed, id => Assert.Contains(Operations.All, o => o.Id == id));
        // Kommt eine Funktion dazu, die einen Key herausgibt, gehört sie auf die Liste.
        Assert.Empty(Operations.All.Where(o => o.Id.Contains("api_key") && !McpTools.Closed.Contains(o.Id)).Select(o => o.Id).Except(["list_api_keys", "revoke_api_key", "delete_api_key"]));
    }

    [Fact]
    public void Ohne_Plan_geht_nur_was_auf_der_Liste_steht_und_nichts_Gefaehrliches()
    {
        Assert.Empty(McpDirect.Allowed.Except(Operations.All.Select(o => o.Id)));
        var direct = Operations.All.Where(o => McpDirect.Allowed.Contains(o.Id)).ToList();
        Assert.Empty(direct.Where(o => o.Danger || McpTools.Closed.Contains(o.Id)).Select(o => o.Id));
        // Gelöscht wird nie ohne Plan. Ein Tag abzunehmen löscht nichts, was sich nicht mit einem Klick zurückholen lässt.
        Assert.Empty(direct.Where(o => o.Id.StartsWith("delete_") || o.Id.Contains("password") || o.Id.Contains("role") || o.Id.Contains("user") || o.Id.Contains("setting") || o.Id.Contains("rule")).Select(o => o.Id));
        Assert.Empty(direct.Where(o => o.Method == "DELETE").Select(o => o.Id).Except(["remove_device_tag", "remove_network_device_tag"]));
    }

    [Theory]
    [InlineData("delete_customer", "{}", false)]
    [InlineData("assign_device", "{}", false)]
    [InlineData("update_network_device", "{}", false)]
    [InlineData("set_device_notes", """{"notes":"Neu"}""", true)]
    [InlineData("set_field_value", """{"scope":"customer"}""", false)]
    [InlineData("set_field_value", """{"Scope":"site"}""", false)]
    public async Task Was_ohne_Plan_geht(string id, string args, bool ok)
    {
        var problem = await McpDirect.ProblemAsync(Operations.All.Single(o => o.Id == id), JsonNode.Parse(args, new() { PropertyNameCaseInsensitive = true })!.AsObject(), null!, null!, default);
        Assert.Equal(ok, problem is null);
    }

    [Theory]
    [InlineData(McpDirect.MaxEntries, true)]
    [InlineData(McpDirect.MaxEntries + 1, false)]
    public async Task Viele_Eintraege_brauchen_immer_einen_Plan(int count, bool ok)
    {
        var op = Operations.All.Single(o => o.Id == "acknowledge_alarms");
        var ids = Enumerable.Range(0, count).Select(_ => $"{Guid.NewGuid()}:{Guid.NewGuid()}").ToList();
        Assert.Equal(ok, await McpDirect.ProblemAsync(op, new() { ["items"] = new JsonArray([.. ids.Select(i => (JsonNode)i)]) }, null!, null!, default) is null);
        Assert.Equal(ok, await McpDirect.ProblemAsync(op, new() { ["items"] = string.Join(", ", ids) }, null!, null!, default) is null);
    }

    [Theory]
    [InlineData("VIP", "vip", true)]
    [InlineData("Büro, VIP", "Neu,VIP", true)]
    [InlineData("VI", "VIP", true)]
    [InlineData(null, "VIP", true)]
    [InlineData("Büro", "VIP", false)]
    public void Tags_nach_denen_eine_Zuweisung_fragt_brauchen_einen_Plan(string? value, string tags, bool matters) => Assert.Equal(matters, McpDirect.TagMatters(value, tags));

    [Fact]
    public void Die_Anweisung_nennt_den_kurzen_Weg_nur_wenn_er_erlaubt_ist()
    {
        Assert.DoesNotContain("„change“", McpTools.Instructions(false));
        Assert.Contains("„change“", McpTools.Instructions(true));
        Assert.Contains("plan_change", McpTools.Instructions(true));
    }

    [Fact]
    public void Jedes_Werkzeug_beschreibt_seine_Angaben_als_Objekt()
    {
        // Ohne „type: object“ lehnen manche Programme die ganze Liste ab.
        foreach (var needed in (string[][])[[], ["query"]])
        {
            var schema = McpTools.Tool("find", "Suchen", "Sucht.", true, new() { ["query"] = new JsonObject { ["type"] = "string" } }, needed)["inputSchema"]!;
            Assert.Equal("object", (string?)schema["type"]);
            Assert.Equal("string", (string?)schema["properties"]!["query"]!["type"]);
            Assert.Equal(needed.Length > 0, schema["required"] is not null);
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("https://rmm.example.com", true)]
    [InlineData("https://RMM.example.com", true)]
    [InlineData("https://boese.example", false)]
    [InlineData("https://rmm.example.com:8443", false)]
    [InlineData("null", false)]
    public void Fremde_Webseiten_kommen_nicht_heran(string? origin, bool fine) => Assert.Equal(fine, McpServer.FromHere(origin, new HostString("rmm.example.com")));

    [Theory]
    [InlineData("read", "read")]
    [InlineData("=?base64?R2Vyw6R0?=", "Gerät")]
    [InlineData("=?base64?###?=", "=?base64?###?=")]
    [InlineData("=?base64?=", "=?base64?=")]
    public void Kopfzeilen_duerfen_verpackt_sein(string sent, string meant) => Assert.Equal(meant, McpServer.Plain(sent));

    [Theory]
    [InlineData("Bearer bst_abc", "bst_abc")]
    [InlineData("bearer  bst_abc ", "bst_abc")]
    [InlineData("bst_abc", "bst_abc")]
    [InlineData("Bearer Bearer bst_abc", "bst_abc")]
    [InlineData("Bearer falsch", "falsch")]
    [InlineData("Basic YTpi", null)]
    [InlineData("", null)]
    public void Der_Key_geht_mit_und_ohne_Bearer(string header, string? key) => Assert.Equal(key, ApiEndpoints.SecretIn(header));

    [Fact]
    public void Die_Anleitung_nennt_ueberall_die_eigene_Adresse()
    {
        var all = McpGuide.For("https://rmm.example.com/mcp").SelectMany(g => g.Entries).ToList();
        Assert.Equal(all.Count, all.Select(e => e.Name).Distinct().Count());
        Assert.All(all.Where(e => e.Code is not null), e => Assert.Contains("https://rmm.example.com/mcp", e.Code));
        Assert.All(all.Where(e => e.Code?.StartsWith('{') == true), e => JsonNode.Parse(e.Code!));
    }

    [Fact]
    public void Lange_Listen_kommen_in_Teilen()
    {
        var list = new JsonArray([.. Enumerable.Range(0, 120).Select(i => (JsonNode)new JsonObject { ["id"] = i, ["name"] = "x" })]);
        JsonNode Part(JsonObject view) => JsonNode.Parse(McpTools.Shaped(list.DeepClone(), view))!;
        var first = Part([]);
        Assert.Equal((120, 50), ((int)first["part"]!["total"]!, first["result"]!.AsArray().Count));
        var last = Part(new() { ["offset"] = 100, ["fields"] = new JsonArray("id") });
        Assert.Equal(20, last["result"]!.AsArray().Count);
        Assert.Equal("""{"id":100}""", last["result"]![0]!.ToJsonString());
        Assert.Null(last["part"]!["next"]);
    }
}
