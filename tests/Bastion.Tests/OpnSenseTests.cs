using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Demo;
using Bastion.Server.Firewalls;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>OPNsense-Firewalls lesen, ändern und in Wellen bearbeiten (ab 0.85.0). Felder und Einträge stammen aus der Demo, die Felder dort von einer OPNsense 26.7.</summary>
public class OpnSenseTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static DemoMachine Machine => DemoMachine.All().First(m => m.Firewall);

    private static Dictionary<string, string> Row(params (string Key, string Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);
    private static OpnState State(string area, params Dictionary<string, string>[] rows) => new(new() { [area] = new(rows, rows.SelectMany(r => r.Keys).Where(k => k != ".id").Distinct().ToDictionary(k => k, _ => new OpnField("Text"))) }, []);
    private static JsonObject Step(OpnOrder? order, int at = 0) => order!.Steps[at]!.AsObject();
    private static string Sent(JsonObject step) => step["values"]!.ToJsonString(OpnState.Json);

    /// <summary>Alles, was die Beispiel-Firewall meldet.</summary>
    private static OpnState Demo()
    {
        var plan = new JsonObject { ["areas"] = new JsonArray([.. OpnCatalog.Areas.Select(a => a.Source).Concat(OpnCatalog.Forms.Select(f => f.Key)).Append(OpnCatalog.NetFlow.Key).Distinct().Select(k => (JsonNode)new JsonObject { ["key"] = k })]) };
        using var answer = Unpack(DemoOpnSense.Read(Machine, plan.ToJsonString(), Now));
        return new(answer.RootElement.GetProperty("parts").EnumerateObject().ToDictionary(p => p.Name, p => OpnReader.Named(p.Value.Deserialize<OpnPart>(OpnState.Json)!)), []);
    }

    private static JsonDocument Unpack(AgentActionResult result)
    {
        Assert.True(result.Ok, result.Message);
        using var zip = new System.IO.Compression.GZipStream(new MemoryStream(Convert.FromBase64String(result.Output!)), System.IO.Compression.CompressionMode.Decompress);
        return JsonDocument.Parse(zip);
    }

    // ---- Verzeichnis der Bereiche ----

    [Fact]
    public void Every_area_is_complete()
    {
        Assert.Equal(OpnCatalog.Areas.Count, OpnCatalog.Areas.Select(a => a.Key).Distinct().Count());
        Assert.All(OpnCatalog.Areas, a => { Assert.NotEmpty(a.Label); Assert.NotEmpty(a.Columns); Assert.NotEmpty(a.Model); });
        // Jeder Bereich aus dem Verzeichnis steht auch in der Demo, und seine Spalten gibt es an der Firewall.
        var state = Demo();
        foreach (var a in OpnCatalog.Areas)
        {
            var fields = state.Part(a.Source)?.Fields;
            Assert.True(fields is { Count: > 0 }, a.Key);
            Assert.All(a.Front, f => Assert.True(fields.ContainsKey(f) || a.Virtual?.Contains(f) == true || f is "enabled" or "disabled", $"{a.Key}: {f}"));
        }
    }

    [Theory]
    [InlineData("privkey", true)]
    [InlineData("psk", true)]
    [InlineData("key", true)]
    [InlineData("password", true)]
    [InlineData("pubkey", false)]
    [InlineData("no_private_reverse", false)]
    [InlineData("monkey", false)]
    public void Knows_which_fields_are_secret(string field, bool secret) => Assert.Equal(secret, OpnPlans.IsSecret(field));

    // ---- Änderungen ----

    [Fact]
    public void Sends_only_what_changed_and_what_was_there_before()
    {
        var state = State("aliases", Row((".id", "a1"), ("name", "drucker"), ("content", "192.0.2.1"), ("description", "Alt")));
        var (order, error) = OpnPlans.For(new("aliases", "set", ["a1"], Row(("name", "drucker"), ("content", "192.0.2.1\n192.0.2.2")), Row(("name", "drucker"), ("content", "192.0.2.1"))), state);
        Assert.Null(error);
        Assert.Equal("{\"content\":\"192.0.2.1\\n192.0.2.2\"}", Sent(Step(order)));
        Assert.Equal("{\"content\":\"192.0.2.1\"}", Step(order)["seen"]!.ToJsonString());
        Assert.Contains("„192.0.2.1“ → „192.0.2.1, 192.0.2.2“", order!.What);
        Assert.Equal("Es ist nichts geändert.", OpnPlans.For(new("aliases", "set", ["a1"], Row(("name", "drucker"))), state).Error);
    }

    [Fact]
    public void Refuses_what_does_not_belong_there()
    {
        var state = State("aliases", Row((".id", "a1"), ("name", "drucker")));
        Assert.NotNull(OpnPlans.For(new("aliases", "set", ["a1"], Row(("system", "1"))), state).Error);
        Assert.NotNull(OpnPlans.For(new("aliases", "set", ["a1"], Row(("name", "a\0b"))), state).Error);
        Assert.NotNull(OpnPlans.For(new("aliases", "set", ["weg"], Row(("name", "x"))), state).Error);
        Assert.NotNull(OpnPlans.For(new("aliases", "drop", ["a1"]), state).Error);
        Assert.NotNull(OpnPlans.For(new("../../etc", "remove", ["a1"]), state).Error);
        Assert.NotNull(OpnPlans.For(new("rules", "remove", ["a1"]), state).Error);
        Assert.NotNull(OpnPlans.For(new("aliases", "remove", [.. Enumerable.Range(0, OpnPlans.MaxIds + 1).Select(i => $"{i}")]), state).Error);
    }

    [Fact]
    public void Secrets_never_reach_the_log()
    {
        var state = State("wg-peers", Row((".id", "p1"), ("name", "Notebook"), ("psk", ""), ("pubkey", "alt")));
        var (order, _) = OpnPlans.For(new("wg-peers", "set", ["p1"], Row(("psk", "streng-geheim"))), state);
        Assert.Contains("streng-geheim", Sent(Step(order)));
        Assert.DoesNotContain("geheim", order!.What);
        // Leer heißt: unverändert lassen.
        Assert.NotNull(OpnPlans.For(new("wg-peers", "set", ["p1"], Row(("psk", ""))), state).Error);
    }

    [Fact]
    public void Switching_skips_what_is_already_right()
    {
        var state = State("aliases", Row((".id", "a"), ("name", "a"), ("enabled", "1")), Row((".id", "b"), ("name", "b"), ("enabled", "0")));
        var (order, _) = OpnPlans.For(new("aliases", "disable", ["a", "b"]), state);
        Assert.Equal("a", (string?)Step(order)["id"]);
        Assert.Single(order!.Steps);
        Assert.Equal("Ist schon ausgeschaltet.", OpnPlans.For(new("aliases", "disable", ["b"]), state).Error);
    }

    [Theory]
    [InlineData("100,200,300", 2, 0, "50", "")] // vor den ersten
    [InlineData("100,200,300", 0, 2, "250", "")] // dazwischen
    [InlineData("100,200,300", 0, -1, "400", "")] // ans Ende
    [InlineData("1,2,3", 2, 0, "1", "0=11,1=21")] // kein Platz mehr: Die folgenden rücken auf
    public void Moves_a_rule(string numbers, int from, int before, string place, string shifts)
    {
        var rows = numbers.Split(',').Select((n, i) => Row((".id", $"{i}"), ("sequence", n), ("prio_group", "4"))).ToList();
        var (seat, moved) = OpnPlans.Reorder(rows, $"{from}", before < 0 ? null : $"{before}", "sequence");
        Assert.Equal((place, shifts), ($"{seat}", string.Join(',', moved.Select(m => $"{m.Id}={m.Number}"))));
        // Danach stimmt die Reihenfolge wirklich.
        foreach (var (id, number) in moved.Append(($"{from}", seat))) rows.Single(r => r[".id"] == id)["sequence"] = $"{number}";
        var order = rows.OrderBy(r => long.Parse(r["sequence"])).Select(r => r[".id"]).ToList();
        Assert.Equal(before < 0 ? order.Count - 1 : order.IndexOf($"{before}") - 1, order.IndexOf($"{from}"));
        Assert.Equal(rows.Count, rows.Select(r => r["sequence"]).Distinct().Count());
    }

    [Fact]
    public void Rules_stay_in_their_group()
    {
        var state = State("rules", Row((".id", "a"), ("description", "a"), ("sequence", "1"), ("prio_group", "200000")), Row((".id", "b"), ("description", "b"), ("sequence", "2"), ("prio_group", "400000")));
        Assert.Contains("derselben Gruppe", OpnPlans.For(new("rules", "move", ["b"], Before: "a"), state).Error);
    }

    // ---- Vorlagen ----

    [Fact]
    public void Templates_carry_no_secrets_and_no_foreign_ids()
    {
        var area = OpnCatalog.Find("wg-peers")!;
        var fields = Row(("name", ""), ("psk", ""), ("servers", ""), ("keepalive", ""), ("tunneladdress", "")).ToDictionary(f => f.Key, _ => new OpnField("Text"));
        var item = OpnPlans.ToItem(area, Row((".id", "x"), ("name", "NB{{1}}"), ("psk", "geheim"), ("servers", Guid.NewGuid().ToString()), ("tunneladdress", "10.0.0.2/32")), fields);
        Assert.False(item.Values.ContainsKey("servers"));
        Assert.DoesNotContain("geheim", string.Join(' ', item.Values.Values));
        // Bastion fragt danach, und der Eintrag steht dabei.
        Assert.Contains(OpnRuns.Asked(JsonSerializer.Serialize(new[] { item with { Values = Row(("psk", item.Values["psk"])) } }, OpnState.Json)), a => a.EndsWith("NB1", StringComparison.Ordinal));
    }

    [Fact]
    public void Ready_made_templates_fit_the_firewall()
    {
        var state = Demo();
        Assert.NotEmpty(OpnSamples.All);
        foreach (var sample in OpnSamples.All)
        {
            var (order, error) = OpnPlans.ForItems(sample.Name, OpnRuns.Fill(sample.Items, _ => "1"), state);
            Assert.True(error is null, $"{sample.Name}: {error}");
            Assert.Equal(sample.Items.Count, order!.Steps.Count);
        }
    }

    [Fact]
    public void Filled_in_values_cannot_break_out()
    {
        var items = OpnRuns.Fill([new("aliases", Row(("name", "{{Name}}"), ("content", "{{lan-netz}}")))], n => n == "Name" ? "\",\"system\":\"1" : "192.0.2.0/24");
        var (order, _) = OpnPlans.ForItems("x", items, State("aliases", Row((".id", "a"), ("name", ""), ("content", ""))));
        Assert.Equal(2, Step(order)["values"]!.AsObject().Count);
    }

    /// <summary>Zweimal angewendet soll nichts doppelt entstehen, auch wenn ein Merkmal leer ist.</summary>
    [Fact]
    public void Templates_find_entries_with_empty_marks()
    {
        var state = State("dns-dots", Row((".id", "a"), ("domain", ""), ("server", ""), ("description", "")));
        var step = Step(OpnPlans.ForItems("x", [new("dns-dots", Row(("server", "192.0.2.53")))], state).Order);
        Assert.Equal(["domain", "server"], step["match"]!.AsArray().Select(f => (string)f!));
        Assert.Equal("", (string?)step["values"]!["domain"]);
        Assert.Null(Step(OpnPlans.ForItems("x", [new("dns-dots", Row(("description", "ohne")))], state).Order)["match"]);
    }

    [Fact]
    public void Broken_templates_are_refused()
    {
        Assert.Null(OpnRuns.Items("kein json"));
        Assert.Null(OpnRuns.Items("[{\"values\":{}}]"));
        Assert.Null(OpnRuns.Items("[null]"));
        Assert.Contains("26.1", OpnPlans.ForItems("x", [new("dnat", Row(("descr", "x")))], State("aliases", Row((".id", "a")))).Error);
    }

    [Theory]
    [InlineData("192.0.2.17/24", "192.0.2.0/24")]
    [InlineData("10.20.33.9/20", "10.20.32.0/20")]
    [InlineData("192.0.2.17", "")]
    [InlineData("", "")]
    [InlineData("fd00::1/64", "")]
    public void Finds_the_network_of_an_address(string address, string net) => Assert.Equal(net, OpnRuns.NetOf(address));

    // ---- Verkehr ----

    [Fact]
    public void Traffic_leaves_other_targets_alone()
    {
        static OpnState With(string targets, string nets, string collect) => new(new() { [OpnCatalog.NetFlow.Key] = new([Row((".id", ""), ("capture.targets", targets), ("capture.interfaces", nets), ("collect.enable", collect))], new Dictionary<string, OpnField> { ["capture.interfaces"] = new("Interface", Options: [["lan", "LAN"], ["opt1", "Gäste"], ["wan", "WAN"]]) }) }, []);
        static JsonObject Values((OpnOrder? Order, string? Error) r) { Assert.Null(r.Error); return Step(r.Order)["values"]!.AsObject(); }
        var mine = $"127.0.0.1:{FlowLimits.FirewallPort}";
        Assert.Equal((mine, "lan"), Two(Values(OpnFlows.Order(With("", "", "0"), true, ["lan"]))));
        Assert.Equal(($"192.0.2.9:2055,{mine}", "wan,lan"), Two(Values(OpnFlows.Order(With("192.0.2.9:2055", "wan", "0"), true, ["lan"]))));
        // Beim Ausschalten bleibt stehen, was schon vorher da war.
        Assert.Equal(("192.0.2.9:2055", "wan,lan"), Two(Values(OpnFlows.Order(With($"192.0.2.9:2055,{mine}", "wan,lan", "0"), false, []))));
        Assert.Equal(("", ""), Two(Values(OpnFlows.Order(With(mine, "lan", "0"), false, []))));
        Assert.NotNull(OpnFlows.Order(With("", "", "0"), true, []).Item2);
        Assert.NotNull(OpnFlows.Order(With("", "", "0"), true, ["em9"]).Item2);
        static (string?, string?) Two(JsonObject v) => ((string?)v["capture.targets"], (string?)v["capture.interfaces"]);
    }

    // ---- Sicherungen ----

    [Fact]
    public void Compares_two_versions_without_the_time_of_saving()
    {
        static string Config(string rule, string time) => $"<opnsense>\n  <revision>\n    <time>{time}</time>\n  </revision>\n  <filter>\n    <rule>\n      <descr>{rule}</descr>\n    </rule>\n  </filter>\n</opnsense>\n";
        Assert.DoesNotContain(OpnDiff.Of(Config("a", "1"), Config("a", "2")), l => l.Kind is "+" or "-");
        var lines = OpnDiff.Of(Config("alt", "1"), Config("neu", "2"));
        Assert.Contains(lines, l => l.Kind == "-" && l.Text.Contains("alt"));
        Assert.Contains(lines, l => l.Kind == "+" && l.Text.Contains("neu"));
    }

    // ---- Was die Firewall antwortet ----

    [Theory]
    [InlineData("""{"id":"1","state":"failed","results":[{"ok":false,"validations":{"content":"Entry is not valid."}}]}""", "Entry is not valid.")]
    [InlineData("""{"id":"1","state":"failed","results":[{"ok":false,"changed":"content","now":"192.0.2.9"}]}""", "steht jetzt auf „192.0.2.9“")]
    [InlineData("""{"id":"1","state":"failed","results":[{"ok":false,"gone":true}]}""", "gibt es an der Firewall nicht mehr")]
    [InlineData("""{"id":"1","state":"failed","reason":"offline"}""", "keine zweite Verbindung")]
    [InlineData("""{"id":"1","state":"failed","reason":"backup","detail":"voll"}""", "Sie meldet: voll")]
    [InlineData("""{"id":"1","state":"failed"}""", "abgelehnt")]
    public void Says_why_a_change_failed(string progress, string part) => Assert.Contains(part, OpnChanges.Failure(JsonSerializer.Deserialize<OpnProgress>(progress, OpnState.Json)!, "aliases"));

    [Fact]
    public void Secrets_stay_out_of_the_reason()
        => Assert.DoesNotContain("geheim", OpnChanges.Failure(JsonSerializer.Deserialize<OpnProgress>("""{"id":"1","state":"failed","results":[{"ok":false,"changed":"psk","now":"geheim"}]}""", OpnState.Json)!, "wg-peers"));

    // ---- Demo ----

    [Fact]
    public void The_example_firewall_takes_changes_and_gives_them_back()
    {
        try
        {
            AgentActionResult Send(OpnOrder order, bool confirm, string id) => DemoOpnSense.Edit(Machine, new JsonObject { ["id"] = id, ["label"] = order.What, ["confirm"] = confirm, ["steps"] = order.Steps.DeepClone(), ["apply"] = order.Apply.DeepClone() }.ToJsonString(), "test", Now);
            var before = Demo().Rows(OpnCatalog.Find("aliases")!).Count;
            var (order, error) = OpnPlans.For(new("aliases", "add", Values: Row(("name", "neu"), ("type", "host"), ("content", "192.0.2.1"))), Demo());
            Assert.Null(error);
            Assert.True(Send(order!, true, "eins").Ok);
            Assert.Equal(before + 1, Demo().Rows(OpnCatalog.Find("aliases")!).Count);
            DemoOpnSense.Guard(Machine, "undo", "eins", Now);
            Assert.Equal(before, Demo().Rows(OpnCatalog.Find("aliases")!).Count);
            Send(order!, false, "zwei");
            Assert.Contains(Demo().Rows(OpnCatalog.Find("aliases")!), r => r["name"] == "neu");
        }
        finally { DemoOpnSense.Reset(); }
    }

    [Fact]
    public void The_page_shows_no_secrets()
    {
        var state = Demo();
        foreach (var (key, part) in state.Areas)
            foreach (var row in part.Rows ?? [])
                Assert.All(row.Where(v => OpnPlans.IsSecret(v.Key.TrimStart('%'))), v => Assert.True(v.Value.Length == 0 || v.Value.All(c => c == '*'), $"{key}.{v.Key}"));
    }
}
