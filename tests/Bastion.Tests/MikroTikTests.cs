using System.Net;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>MikroTik-Router lesen, ändern und in Wellen aktualisieren (ab 0.83.0). Die Antworten stammen aus RouterOS 6.49 und 7.25, die Werte sind Beispiele.</summary>
public class MikroTikTests
{
    private static Dictionary<string, string> Row(params (string Key, string Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);
    private static RosArea Area(string key) => RosCatalog.Find(key)!;
    private static MikroTikState State(params (string Area, Dictionary<string, string>[] Rows)[] areas) => new(areas.ToDictionary(a => a.Area, a => a.Rows.ToList()));

    // ---- Sprache von RouterOS ----

    [Theory]
    [InlineData("einfach", "\"einfach\"")]
    [InlineData("a\"b\\c", "\"a\\\"b\\\\c\"")]
    [InlineData("$[/system reboot]", "\"\\$[/system reboot]\"")]
    [InlineData("zwei\nZeilen", "\"zwei\\nZeilen\"")]
    [InlineData("Büro?", "\"B\\C3\\BCro\\3F\"")]
    public void A_text_never_becomes_a_command(string text, string expected) => Assert.Equal(expected, Ros.Quote(text));

    [Theory]
    [InlineData("1w2d03:04:05", 788645)]
    [InlineData("1w2d3h4m5s", 788645)]
    [InlineData("00:01:02", 62)]
    [InlineData("4s500ms", 4)]
    [InlineData("4.5s", 4)]
    [InlineData("500ms", 0)]
    [InlineData("00:00:04.500", 4)]
    [InlineData("never", null)]
    [InlineData("", null)]
    public void Durations(string text, int? seconds) => Assert.Equal(seconds, (int?)Ros.Seconds(text));

    [Theory]
    [InlineData("1Gbps", 1_000_000_000)]
    [InlineData("2.5Gbps", 2_500_000_000)]
    [InlineData("10M", 10_000_000)]
    [InlineData("", 0)]
    public void Speeds(string text, long bits) => Assert.Equal(bits, Ros.Speed(text));

    [Fact]
    public void Reads_the_same_over_the_console_and_over_rest()
    {
        var q = new RosQuery("ip address", ["address", "interface", "comment"]);
        var console = Ros.Parse(q, new SshStepResult($"{Ros.Row}*1{Ros.Column}192.0.2.1/24{Ros.Column}ether1{Ros.Column}Büro; hinten\r\n{Ros.Row}*2{Ros.Column}198.51.100.1/24{Ros.Column}ether2{Ros.Column}\r\n", 0));
        var rest = Ros.Parse(q, new RestResult(200, """[{".id":"*1","address":"192.0.2.1/24","interface":"ether1","comment":"Büro; hinten","invalid":"false"},{".id":"*2","address":"198.51.100.1/24","interface":"ether2"}]"""));
        Assert.Equal(JsonSerializer.Serialize(console), JsonSerializer.Serialize(rest));
        Assert.Equal("Büro; hinten", console![0]["comment"]);
        Assert.False(console[1].ContainsKey("comment"));
    }

    [Fact]
    public void A_menu_the_router_does_not_have_is_not_an_empty_one()
    {
        var q = new RosQuery("interface wifi", ["name"]);
        Assert.Null(Ros.Parse(q, new SshStepResult("bad command name wifi (line 1 column 12)", 0)));
        Assert.Empty(Ros.Parse(q, new SshStepResult("", 0))!);
        Assert.Null(Ros.Parse(q, new RestResult(400, """{"error":400,"message":"Bad Request"}""")));
        // Die abgeschnittene letzte Zeile fehlt lieber ganz.
        Assert.Single(Ros.Parse(new("ip arp", ["address", "interface"]), new SshStepResult($"{Ros.Row}*1{Ros.Column}192.0.2.7{Ros.Column}ether1\n{Ros.Row}*2{Ros.Column}192.0", 0))!);
    }

    [Fact]
    public void A_command_says_why_it_failed()
    {
        var c = new RosCommand("/ip address add");
        Assert.Equal(("*5", null), Ros.Ended(c, "*5\r\n" + Ros.Done + "\r\n"));
        Assert.NotNull(Ros.Ended(c, "failure: already have such address").Problem);
        // Verweigert der Router den Neustart, sagt er nur das.
        Assert.Contains("Recht", Ros.Ended(new("/system reboot", MayDrop: true), "interrupted").Problem);
    }

    // ---- Änderungen ----

    private static readonly List<Dictionary<string, string>> Rules =
    [
        Row((".id", "*1"), ("chain", "input"), ("action", "accept"), ("comment", "Bestehende"), ("disabled", "false")),
        Row((".id", "*2"), ("chain", "input"), ("action", "drop"), ("in-interface", "ether1"), ("disabled", "false")),
        Row((".id", "*3"), ("chain", "forward"), ("action", "drop"), ("disabled", "true")),
    ];

    [Fact]
    public void A_new_rule_works_only_once_its_undo_is_in_place()
    {
        var (plan, error) = RosPlans.For(Area("filter"), new("filter", "add", Values: Row(("chain", "input"), ("action", "drop"), ("protocol", "tcp"), ("dst-port", "23")), Before: "*2"), Rules);
        Assert.Null(error);
        Assert.Contains("disabled=\"yes\"", plan!.Prepare);
        Assert.Contains("place-before=\"*2\"", plan.Prepare);
        Assert.EndsWith("set $n disabled=no", plan.Do);
        Assert.EndsWith("remove $n", plan.Undo);
        var script = RosPlans.Apply(plan).Script;
        Assert.True(script.IndexOf("/system scheduler add", StringComparison.Ordinal) < script.IndexOf("disabled=no", StringComparison.Ordinal));
        // Im Zeitplan steht die Nummer selbst, $n gibt es dort nicht mehr.
        Assert.Contains("\" . $n . \"", script);
    }

    [Fact]
    public void Deleting_only_turns_off_until_the_router_answers_again()
    {
        var (plan, _) = RosPlans.For(Area("filter"), new("filter", "remove", ["*2", "*3"]), Rules);
        Assert.Equal("/ip firewall filter set *2,*3 disabled=yes", plan!.Do);
        Assert.Equal("/ip firewall filter remove *2,*3", plan.Finish);
        // Was vorher aus war, bleibt nach der Rücknahme aus.
        Assert.Equal("/ip firewall filter set *2 disabled=no; /ip firewall filter set *3 disabled=yes", plan.Undo);
    }

    [Fact]
    public void Changing_a_value_knows_the_old_one()
    {
        var (plan, _) = RosPlans.For(Area("filter"), new("filter", "set", ["*2"], Row(("in-interface", ""), ("action", "reject"))), Rules);
        Assert.Contains(" !in-interface", plan!.Do);
        Assert.Contains("in-interface=\"ether1\"", plan.Undo);
        Assert.Contains("action=\"drop\"", plan.Undo);
        Assert.Contains("„drop“ → „reject“", plan.What);
    }

    [Theory]
    [InlineData("set", "*9", "action", "drop", "gibt es am Router nicht mehr")]
    [InlineData("set", "*2; /system reset", "action", "drop", "unvollständig")]
    [InlineData("set", "*2", "bytes", "1", "nicht ändern")]
    [InlineData("set", "*2", "comment", "a\u0007b", "nicht annimmt")]
    [InlineData("set", "*2", "action", "drop", "nichts geändert")]
    [InlineData("enable", "*2", "", "", "schon eingeschaltet")]
    [InlineData("reset", "*2", "", "", "nicht ändern")]
    public void Refuses_what_does_not_fit(string verb, string id, string key, string value, string expected)
    {
        var (plan, error) = RosPlans.For(Area("filter"), new("filter", verb, [id], key.Length > 0 ? Row((key, value)) : null), Rules);
        Assert.Null(plan);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Someone_else_was_faster()
    {
        var (plan, error) = RosPlans.For(Area("filter"), new("filter", "set", ["*2"], Row(("action", "accept")), Seen: Row(("action", "reject"))), Rules);
        Assert.Null(plan);
        Assert.Contains("inzwischen am Router geändert", error);
    }

    [Fact]
    public void Entries_the_router_made_itself_stay()
    {
        var (_, error) = RosPlans.For(Area("addresses"), new("addresses", "remove", ["*1"]), [Row((".id", "*1"), ("address", "192.0.2.1/24"), ("dynamic", "true"))]);
        Assert.Contains("selbst angelegt", error);
    }

    [Fact]
    public void Passwords_never_reach_the_log()
    {
        foreach (var area in RosCatalog.All.Where(a => a.Add && a.Fields.Any(f => f.Kind == "secret" && f.Edit)))
        {
            var values = area.Fields.Where(f => f.Edit && (f.Required || f.Kind == "secret")).ToDictionary(f => f.Key, f => f.Kind == "secret" ? "Streng-Geheim" : "192.0.2.1");
            Assert.DoesNotContain("Streng-Geheim", RosPlans.For(area, new(area.Key, "add", Values: values), []).Plan!.What);
        }
        // Und Bastion fragt sie gar nicht erst ab.
        Assert.All(RosCatalog.All, a => Assert.DoesNotContain(a.Query.Props, p => a.Fields.Any(f => f.Kind == "secret" && f.Key == p)));
    }

    [Fact]
    public void Keys_and_paths_of_the_catalog_are_unique()
    {
        Assert.Equal(RosCatalog.All.Count, RosCatalog.All.Select(a => a.Key).Distinct().Count());
        Assert.All(RosCatalog.All, a => Assert.Equal(a.Fields.Count, a.Fields.Select(f => f.Key).Distinct().Count()));
        Assert.All(RosCatalog.All, a => Assert.Matches("^[a-z0-9 -]+$", a.Path));
    }

    // ---- Sicherungen, Aufträge, Einrichten ----

    [Fact]
    public void Compares_two_exports()
    {
        const string before = "# 2026-01-01 03:00:00 by RouterOS 7.20\n/ip address\nadd address=192.0.2.1/24 \\\n    interface=ether1\nadd address=192.0.2.2/24 interface=ether2\n/ip dns\nset servers=9.9.9.9";
        const string now = "# 2026-01-02 03:00:00 by RouterOS 7.20\n/ip address\nadd address=192.0.2.1/24 interface=ether1\nadd address=192.0.2.3/24 interface=ether2\n/ip dns\nset servers=9.9.9.9";
        var lines = RosDiff.Of(before, now);
        Assert.Equal(["-add address=192.0.2.2/24 interface=ether2", "+add address=192.0.2.3/24 interface=ether2"], lines.Where(l => l.Kind is "+" or "-").Select(l => l.Kind + l.Text));
        Assert.Contains(lines, l => l.Text == "/ip address");
        Assert.Empty(RosDiff.Of(before, before.Replace("2026-01-01", "2026-01-05")));
        Assert.All(RosDiff.Of(null, now), l => Assert.Equal("", l.Kind));
    }

    [Theory]
    [InlineData(1, 1, "1")]
    [InlineData(6, 1, "1,2,2,2,3,3")]
    [InlineData(7, 2, "1,1,2,2,2,2,2")]
    [InlineData(3, 0, "1,2,2")]
    public void Updates_start_small(int count, int first, string expected) => Assert.Equal(expected, string.Join(',', RosRuns.Waves(count, first)));

    [Fact]
    public void Placeholders_are_filled_but_never_run()
    {
        var device = new NetworkDeviceEntity { Name = "Büro \"Nord\"", Host = "192.0.2.1" };
        const string script = "/system identity set name=\"{{name}}\"\n/interface wifi security set [find] passphrase=\"{{ WLAN-Kennwort }}\"";
        Assert.Equal(["WLAN-Kennwort"], RosRuns.Asked(script));
        var filled = RosRuns.Fill(script, device, null, new Dictionary<string, string> { ["wlan-kennwort"] = "\"; /system reset; $[x]" });
        Assert.Contains("name=\"B\\C3\\BCro \\\"Nord\\\"\"", filled);
        Assert.Contains("passphrase=\"\\\"; /system reset; \\$[x]\"", filled);
    }

    [Fact]
    public void Setting_up_a_router_gives_the_user_only_what_it_needs()
    {
        var (look, change) = (RosAdopt.Commands("Beispiel", manage: false, harden: false), RosAdopt.Commands("Beispiel", manage: true, harden: true, "Router Büro"));
        Assert.Contains("!write,!policy", look);
        Assert.DoesNotContain("telnet", look);
        Assert.DoesNotContain("!write", change);
        Assert.Contains("telnet disabled=yes", change);
        Assert.Contains("/system identity set name=\"Router B\\C3\\BCro\"", change);
        Assert.NotEqual(RosAdopt.NewPassword(), RosAdopt.NewPassword());
    }

    // ---- NetFlow ----

    private static byte[] U16(params int[] values) => [.. values.SelectMany(v => new[] { (byte)(v >> 8), (byte)v })];
    private static byte[] U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static byte[] Ip(string ip) => IPAddress.Parse(ip).GetAddressBytes();

    [Fact]
    public void Reads_netflow_5()
    {
        byte[] record = [.. Ip("10.20.10.5"), .. Ip("198.51.100.9"), .. Ip("0.0.0.0"), .. U16(1, 2), .. U32(10), .. U32(1500), .. U32(0), .. U32(0), .. U16(50000, 443), 0, 0, 6, 0, .. U16(0, 0, 0, 0)];
        byte[] packet = [.. U16(5, 1), .. new byte[20], .. record];
        Assert.Equal(new Flow(IPAddress.Parse("10.20.10.5"), IPAddress.Parse("198.51.100.9"), 50000, 443, 6, 1500), Assert.Single(new FlowParser().Read("192.0.2.1", packet)));
        Assert.Empty(new FlowParser().Read("192.0.2.1", packet[..60]));
    }

    [Fact]
    public void Netflow_9_needs_the_layout_first_and_finds_the_device_behind_nat()
    {
        // Aufbau 256: Bytes, Protokoll, Ports, Quelle, Ziel, Ziel nach NAT
        byte[] head = [.. U16(9, 1), .. new byte[12], .. U32(7)];
        byte[] layout = [.. head, .. U16(0, 36, 256, 7, 1, 4, 4, 1, 7, 2, 11, 2, 8, 4, 12, 4, 226, 4)];
        byte[] data = [.. head, .. U16(256, 28), .. U32(4000), 17, .. U16(443, 50000), .. Ip("198.51.100.9"), .. Ip("203.0.113.1"), .. Ip("10.20.10.5"), 0, 0, 0];
        var parser = new FlowParser();
        Assert.Empty(parser.Read("192.0.2.1", data));
        Assert.Empty(parser.Read("192.0.2.1", layout));
        Assert.Equal(new Flow(IPAddress.Parse("198.51.100.9"), IPAddress.Parse("10.20.10.5"), 443, 50000, 17, 4000), Assert.Single(parser.Read("192.0.2.1", data)));
        // Der Aufbau gilt nur für den Router, der ihn geschickt hat.
        Assert.Empty(parser.Read("192.0.2.2", data));
    }

    [Fact]
    public void Broken_packets_do_no_harm()
    {
        var parser = new FlowParser();
        var random = new Random(42);
        for (var i = 0; i < 20_000; i++)
        {
            var packet = new byte[random.Next(0, 200)];
            random.NextBytes(packet);
            if (packet.Length > 2) (packet[0], packet[1]) = (0, (byte)(i % 3 == 0 ? 5 : i % 3 == 1 ? 9 : 10));
            // Damit auch die Blöcke darin manchmal passen.
            if (packet.Length > 30 && i % 2 == 0) (packet[20], packet[21], packet[22], packet[23]) = (0, 0, 0, (byte)(packet.Length - 20));
            _ = parser.Read("192.0.2.1", packet);
        }
    }

    // ---- Was die Checks daraus lesen ----

    [Fact]
    public void Knows_the_way_to_the_internet()
    {
        var seven = State(("routes", [Row(("dst-address", "0.0.0.0/0"), ("gateway", "192.0.2.254"), ("immediate-gw", "192.0.2.254%ether1"), ("distance", "2"), ("active", "true")), Row(("dst-address", "0.0.0.0/0"), ("gateway", "lte1"), ("immediate-gw", "lte1"), ("distance", "1"), ("active", "false"))]));
        var six = State(("routes", [Row(("dst-address", "0.0.0.0/0"), ("gateway", "192.0.2.254"), ("gateway-status", "192.0.2.254 reachable via  ether1"), ("active", "true"))]));
        Assert.Equal(["ether1"], RosFacts.Ways(seven));
        Assert.Equal(["ether1"], RosFacts.Ways(six));
        Assert.True(RosFacts.HasRoutes(State(("routes", [Row(("dst-address", "0.0.0.0/0"))]))));
        Assert.Empty(RosFacts.Ways(State(("routes", [Row(("dst-address", "0.0.0.0/0"))]))));
    }

    [Fact]
    public void Only_connections_between_sites_must_stay_up()
    {
        var tunnels = RosFacts.Tunnels(State(
            ("wireguard-peers", [Row(("name", "zentrale"), ("endpoint-address", "vpn.example.com"), ("last-handshake", "1h")), Row(("name", "notebook"), ("last-handshake", "3w")), Row(("name", "alt"), ("disabled", "true"))]),
            ("interfaces", [Row(("name", "l2tp-lager"), ("type", "l2tp-out"), ("running", "true")), Row(("name", "ether1"), ("type", "ether"), ("running", "false"))])));
        Assert.Equal([("zentrale", false, true), ("notebook", false, false), ("l2tp-lager", true, true)], tunnels.Select(t => (t.Name, t.Up, t.Fixed)));
    }

    [Fact]
    public void Finds_weak_settings()
    {
        var weak = RosFacts.Weak(State(
            ("services", [Row(("name", "telnet")), Row(("name", "www"), ("address", "192.0.2.0/24")), Row(("name", "ftp"), ("disabled", "true")), Row(("name", "ssh"))]),
            ("users", [Row(("name", "admin"), ("expired", "true"))]),
            ("nat", [Row(("action", "dst-nat"), ("dst-port", "3389")), Row(("action", "dst-nat"), ("dst-port", "3389"), ("src-address-list", "zuhause")), Row(("action", "dst-nat"), ("dst-port", "443"))]))).ToList();
        Assert.Equal(["Unverschlüsselte Dienste sind offen: telnet", "Ein Benutzer am Router hat kein Kennwort", "Riskante Portfreigabe ohne Begrenzung: Port 3389"], weak);
    }

    [Fact]
    public void Versions_are_compared_as_numbers()
    {
        static MikroTikState With(string now, string? latest) => State(("resource", [Row(("version", now))]), ("update", [latest is null ? Row() : Row(("latest-version", latest))]));
        Assert.True(With("7.9.2 (stable)", "7.10").Outdated);
        Assert.False(With("7.10 (stable)", "7.10").Outdated);
        Assert.Null(With("7.10", null).Outdated);
    }

    // ---- Demo ----

    [Fact]
    public void The_example_routers_answer_like_real_ones()
    {
        DemoMikroTik.Reset();
        var now = DateTimeOffset.UtcNow;
        var access = new SshAccess(22, DemoMikroTik.User, DemoMikroTik.Password, null, null, DemoMikroTik.HostKey);
        SshStepResult Run(string script) => DemoMikroTik.Answer(new SshOrder(DemoMikroTik.HotelHost, access, [SshStep.Run(script)]), now)!.Results[0];
        List<Dictionary<string, string>> Read() => Ros.Parse(Area("filter").Query, Run(Ros.Cli(Area("filter").Query)))!;
        var before = Read();
        Assert.NotEmpty(before);
        var (plan, _) = RosPlans.For(Area("filter"), new("filter", "add", Values: Row(("chain", "input"), ("action", "drop"), ("comment", "Test \"1\"")), Before: before[1][".id"]), before);
        Assert.Null(Ros.Ended(RosPlans.Apply(plan!), Run(Ros.Cli(RosPlans.Apply(plan!))).Output).Problem);
        Assert.Equal("Test \"1\"", Read()[1]["comment"]);
        Assert.Equal("kept", Ros.Ended(RosPlans.Confirm(null), Run(Ros.Cli(RosPlans.Confirm(null))).Output).Output);
        Assert.Null(DemoMikroTik.Answer(new SshOrder("192.0.2.77", access, []), now));
        DemoMikroTik.Reset();
    }
}
