using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Server.Data;
using Bastion.Server.Defender;
using Bastion.Server.Queue;
using Bastion.Shared.Contracts;

namespace Bastion.Tests;

/// <summary>Virenscanner am Gerät und Vorgaben für Windows Defender (0.100.0).</summary>
public class AntivirusTests
{
    private static DefenderSetting S(string key) => DefenderSettings.Find(key)!;
    private static DefenderRule Rule(params (string Key, string Value)[] values) => new() { Values = values.ToDictionary(v => v.Key, v => v.Value) };
    private static DefenderPlan Plan(params (string Key, string Value)[] values) => DefenderPlan.Merge([(Rule(values), DefenderOrigin.Global)]);
    private static readonly string New = Bastion.Server.Agents.AgentFeatures.AntivirusMinVersion;

    private static AntivirusStateDto State(Dictionary<string, string> values, Dictionary<string, string>? locks = null, bool enabled = true, DateTimeOffset? paused = null, IReadOnlyList<string>? exclusions = null, params AvProductDto[] others)
        => new([new(AvArea.Defender, "Microsoft Defender", "Microsoft", "4.18", enabled ? "active" : "off", enabled), .. others], new(enabled, "Normal", true, values, locks, PausedUntil: paused, Exclusions: exclusions));

    // ---- Liste der Einstellungen ----

    [Fact]
    public void Every_setting_is_complete()
    {
        Assert.Equal(DefenderSettings.All.Count, DefenderSettings.All.Select(s => s.Key).Distinct().Count());
        foreach (var s in DefenderSettings.All)
        {
            Assert.Contains(DefenderSettings.Groups, g => g.Key == s.Group);
            Assert.True(s.Title.Length > 0, s.Key);
            Assert.True(DefenderSettings.Error(s, DefenderSettings.Clean(s, s.Default)) is null || s is { Type: "time", Default: "" }, $"{s.Key}: {s.Default}");
            if (s.Strength is { } order && s.Choices is { } choices) Assert.All(order, v => Assert.Contains(choices, c => c.Value == v));
        }
    }

    [Theory]
    [InlineData("realtime", "1", "0", true)]
    [InlineData("realtime", "0", "1", false)]
    [InlineData("realtime", null, "0", true)] // ohne Angabe zählt, was Windows von sich aus macht
    [InlineData("cloud", "2", "1", true)]
    [InlineData("cloud", "0", "2", false)]
    [InlineData("pua", "1", "2", true)] // nur protokollieren schützt schlechter als blockieren
    [InlineData("pua", "0", "2", false)]
    [InlineData("scantime", "12:00", "13:00", false)]
    public void Knows_what_weakens(string key, string? from, string to, bool weaker) => Assert.Equal(weaker, DefenderSettings.Weaker(S(key), from, to));

    [Theory]
    [InlineData("realtime", "2", false)]
    [InlineData("scancpu", "3", false)]
    [InlineData("scancpu", "0", true)]
    [InlineData("scancpu", "101", false)]
    [InlineData("scantime", "25:00", false)]
    [InlineData("scantime", "02:30", true)]
    [InlineData("cloud", "7", false)]
    public void Checks_values(string key, string value, bool ok) => Assert.Equal(ok, DefenderSettings.Error(S(key), value) is null);

    // ---- Vorgaben je Ebene ----

    [Fact]
    public void The_closer_level_wins_and_exclusions_add_up()
    {
        var (customer, device) = (new DefenderOrigin(DefenderOrigin.Customer, Guid.NewGuid(), "Beispiel GmbH"), new DefenderOrigin(DefenderOrigin.Device, Guid.NewGuid(), "PC-01"));
        var plan = DefenderPlan.Merge([
            (Rule(("scantime", "02:00")) with { Exclusions = [new("path", @"C:\Temp")] }, device),
            (Rule(("scantime", "18:00"), ("pua", "1")), customer),
            (Rule(("scantime", "12:30"), ("pua", "0"), ("cloud", "2")) with { Exclusions = [new("path", @"c:\temp"), new("extension", "vhdx")] }, DefenderOrigin.Global)]);
        Assert.Equal(("02:00", device), (plan.Values["scantime"].Value, plan.Values["scantime"].From));
        Assert.Equal(("1", customer), (plan.Values["pua"].Value, plan.Values["pua"].From));
        Assert.Equal(DefenderOrigin.Global, plan.Values["cloud"].From);
        Assert.Equal(["path|C:\\Temp", "extension|vhdx"], plan.Exclusions.Select(x => x.Entry.Key));
    }

    [Fact]
    public void A_rule_survives_saving_and_drops_what_does_not_belong()
    {
        var rule = DefenderRule.Parse((Rule(("pua", "1"), ("gibtsnicht", "1"), ("cloud", "9")) with { Exclusions = [new("path", "D:\\Daten\u0000", "Notiz")] }).ToJson());
        Assert.Equal(["pua"], rule.Values.Keys);
        Assert.Null(DefenderRule.Empty.ToJson());
        Assert.True(DefenderRule.Parse("kein json").SaysNothing);
        Assert.DoesNotContain('\u0000', rule.ToJson()!);
    }

    [Fact]
    public void Nothing_preset_changes_nothing() => Assert.Equal(DefenderVerdict.None, DefenderCheck.Judge(DefenderPlan.Nothing, State(new() { ["realtime"] = "0" }), null, New).State);

    [Fact]
    public void Old_agents_and_other_scanners_are_left_alone()
    {
        var plan = Plan(("pua", "1"));
        Assert.Equal(DefenderVerdict.Old, DefenderCheck.Judge(plan, State(new() { ["pua"] = "0" }), null, "0.95.0").State);
        var skipped = DefenderCheck.Judge(plan, State(new() { ["pua"] = "0" }, enabled: false, others: new AvProductDto("x", "Beispiel Security", null, null, "active", true)), null, New);
        Assert.Equal((DefenderVerdict.Skipped, "Defender ist aus, solange Beispiel Security schützt"), (skipped.State, skipped.Reason));
        Assert.Equal(DefenderVerdict.Wait, DefenderCheck.Judge(plan, null, null, New).State);
    }

    [Theory]
    [InlineData("pua", "1", "0", "policy", DefenderVerdict.Drift, "policy")]
    [InlineData("pua", "1", "0", null, DefenderVerdict.Wait, "wait")]
    [InlineData("pua", "1", "1", "policy", DefenderVerdict.Ok, null)]
    [InlineData("realtime", "0", "1", "tamper", DefenderVerdict.Drift, "tamper")] // abschwächen verhindert der Manipulationsschutz
    [InlineData("realtime", "1", "0", "tamper", DefenderVerdict.Wait, "wait")] // einschalten geht trotzdem
    public void Says_why_a_device_differs(string key, string want, string now, string? held, string state, string? why)
    {
        var verdict = DefenderCheck.Judge(Plan((key, want)), State(new() { [key] = now }, held is null ? null : new() { [key] = held }), null, New);
        Assert.Equal((state, why), (verdict.State, verdict.Gaps.SingleOrDefault()?.Why));
    }

    [Fact]
    public void A_pause_is_no_error_and_failures_are_remembered()
    {
        var plan = Plan(("realtime", "1"));
        Assert.Equal(DefenderGap.Paused, DefenderCheck.Judge(plan, State(new() { ["realtime"] = "0" }, paused: DateTimeOffset.UtcNow.AddHours(1)), null, New).Gaps.Single().Why);
        var last = new DefenderStateEntity { RuleKey = plan.Key, FailedJson = JsonSerializer.Serialize(new[] { new DefenderResultDto("realtime", false, "ignored") }, JsonSerializerOptions.Web) };
        Assert.Equal("ignored", DefenderCheck.Judge(plan, State(new() { ["realtime"] = "0" }), last, New).Gaps.Single().Why);
        Assert.Equal(DefenderGap.Wait, DefenderCheck.Judge(plan, State(new() { ["realtime"] = "0" }), last, New, again: true).Gaps.Single().Why);
    }

    [Fact]
    public void Weakening_counts_only_devices_it_really_hits()
    {
        var (before, after) = (Plan(("pua", "1")), Plan(("pua", "0")));
        var hit = Guid.NewGuid();
        var impact = DefenderImpact.Of(before, after, [
            (hit, before, after, State(new() { ["pua"] = "1" })), (Guid.NewGuid(), before, after, State(new() { ["pua"] = "1" }, new() { ["pua"] = "policy" })),
            (Guid.NewGuid(), before, after, State(new() { ["pua"] = "1" }, enabled: false)), (Guid.NewGuid(), before, after, null), (Guid.NewGuid(), after, after, State(new() { ["pua"] = "0" }))]);
        Assert.Equal([hit], impact.Weaker);
        Assert.Equal((1, 1, 1), (impact.Kept, impact.Skipped, impact.Unknown));
        Assert.Equal(["Unerwünschte Programme"], impact.Settings);
        Assert.False(DefenderImpact.Of(after, before, [(hit, after, before, State(new() { ["pua"] = "0" }))]).Any);
    }

    // ---- Aufträge ----

    [Theory]
    [InlineData("pause", """{"minutes":60}""", false)] // ohne Grund
    [InlineData("pause", """{"minutes":60,"reason":"Test"}""", true)]
    [InlineData("pause", """{"minutes":100000,"reason":"Test"}""", false)]
    [InlineData("pause", """{"reason":"Test"}""", false)]
    [InlineData("allow", """{"threat":"1","name":"X"}""", false)]
    [InlineData("scan", """{"kind":"quick"}""", true)]
    [InlineData("scan", "{}", true)]
    [InlineData("scan", """{"kind":"path","path":"C:\\Daten"}""", true)]
    [InlineData("scan", """{"kind":"custom","path":"C:\\Daten"}""", false)] // früher still eine Schnellprüfung
    public void Weakening_needs_a_reason(string op, string data, bool ok)
        => Assert.Equal(ok, SystemOps.Error(SystemOps.All.Single(o => o.Area == AvArea.Area && o.Op == op), JsonNode.Parse(data)!.AsObject()) is null);

    /// <summary>„Nicht vorgeben“ stellt am Gerät nichts zurück, das sagt die Antwort auch.</summary>
    [Fact]
    public void Resetting_says_that_the_value_stays()
    {
        var old = Rule(("scancpu", "40"), ("pua", "1"));
        Assert.Null(Bastion.Server.Pages.DefenderModel.Left(old, old, new HashSet<string>()));
        Assert.Contains(S("scancpu").Title, Bastion.Server.Pages.DefenderModel.Left(old, Rule(("pua", "1")), new HashSet<string>()));
        Assert.StartsWith("2 Werte", Bastion.Server.Pages.DefenderModel.Left(old, Rule(), new HashSet<string>()));
        // Eine höhere Ebene gibt den Wert weiter vor, dann stellt Bastion ihn auch ein.
        Assert.Null(Bastion.Server.Pages.DefenderModel.Left(old, Rule(("pua", "1")), new HashSet<string> { "scancpu" }));
    }

    // ---- Agent: erkennen ----

    private static ServiceDto Service(string name, string status = "running") => new(name, name, status, "auto", 0, null);

    [Fact]
    public void Finds_a_scanner_on_a_server_without_security_center()
    {
        var vendor = AntivirusVendors.All.First(v => v.Id == "sophos");
        var traces = new AntivirusCollector.Traces(null, [], [new("SophosED", "Sophos", true)], [new("Sophos Endpoint Agent", "2024.3", null)]);
        var products = AntivirusCollector.Products(traces, null, false, null, true);
        Assert.Equal(vendor.Id, products[0].Id);
        Assert.Equal(("running", null), (products[0].State, products[0].Realtime));
        Assert.Contains("Dateitreiber", products[0].Source);
        Assert.Equal("missing", products.Single(p => p.Id == AvArea.Defender).State);
    }

    [Fact]
    public void Leftovers_in_the_security_center_are_no_protection()
    {
        var traces = new AntivirusCollector.Traces([new("Altes Beispiel Antivirus", false, true, true), new("Windows Defender", true, false, false)], [], [], []);
        var products = AntivirusCollector.Products(traces, new("4.18", true, true, "Normal", "1.4", DateTimeOffset.UtcNow), true, null, false);
        Assert.Equal(["defender", "center:Altes Beispiel Antivirus"], products.Select(p => p.Id));
        Assert.Equal(["active", "rest"], products.Select(p => p.State));
    }

    [Theory]
    [InlineData("326000", true)]
    [InlineData("328010.5", true)]
    [InlineData("385200", false)]
    [InlineData(null, false)]
    public void Recognizes_antivirus_drivers(string? altitude, bool yes) => Assert.Equal(yes, AntivirusCollector.IsAntivirus(altitude));

    [Fact]
    public void Reads_the_values_of_defender()
    {
        var asr = DefenderSettings.Asr[0].Id;
        var raw = new Dictionary<string, object?> { ["DisableRealtimeMonitoring"] = false, ["DisableArchiveScanning"] = true, ["MAPSReporting"] = (byte)2, ["ScanScheduleTime"] = "00000000123000.000000:000", ["AttackSurfaceReductionRules_Ids"] = new[] { asr.ToLowerInvariant() }, ["AttackSurfaceReductionRules_Actions"] = new byte[] { 2 } };
        var values = AntivirusCollector.Values(n => (raw.ContainsKey(n), raw.GetValueOrDefault(n)), false);
        Assert.Equal(("1", "0", "2", "12:30", "2"), (values["realtime"], values["archives"], values["cloud"], values["scantime"], values[DefenderSettings.AsrPrefix + asr]));
        Assert.False(values.ContainsKey("pua")); // was es nicht gibt, fehlt
    }

    [Fact]
    public void Reads_a_threat()
    {
        var t = AntivirusCollector.Threat(new Dictionary<string, object?> { ["DetectionID"] = "{1}", ["ThreatID"] = 42L, ["ThreatStatusID"] = (byte)1, ["ThreatStatusErrorCode"] = unchecked((int)0x80070020), ["Resources"] = new[] { @"file:_C:\Temp\a.exe" }, ["DetectionSourceTypeID"] = (byte)3 },
            new Dictionary<string, object?> { ["ThreatName"] = "Trojan:Win32/Beispiel\u0000", ["SeverityID"] = (byte)5, ["IsActive"] = true }, _ => null);
        Assert.Equal(("open", "0x80070020", "Trojan:Win32/Beispiel", 5), (t.State, t.Error, t.Name, t.Severity));
        Assert.Equal([@"C:\Temp\a.exe"], t.Files);
    }

    // ---- Agent: einstellen ----

    [Fact]
    public void The_agent_changes_only_what_it_may()
    {
        var now = new Dictionary<string, string> { ["realtime"] = "1", ["pua"] = "0", ["cloud"] = "2", ["network"] = "0" };
        var (todo, said) = AntivirusActions.Plan(new Dictionary<string, string> { ["realtime"] = "0", ["pua"] = "1", ["cloud"] = "2", ["network"] = "1", ["mail"] = "1", ["gibtsnicht"] = "1", ["scancpu"] = "3" }, now, new Dictionary<string, string> { ["realtime"] = "tamper", ["network"] = "policy" }, false);
        Assert.Equal(["pua"], todo.Select(t => t.S.Key));
        Assert.Equal(["tamper", "policy", "missing", "missing"], said.Where(r => !r.Ok && r.Key != "scancpu").OrderBy(r => r.Key == "realtime" ? 0 : r.Key == "network" ? 1 : 2).Select(r => r.Why));
        Assert.True(said.Single(r => r.Key == "cloud").Had);
        Assert.False(said.Single(r => r.Key == "scancpu").Ok);
    }

    [Fact]
    public void Turns_values_into_calls()
    {
        Assert.Equal(new AntivirusActions.Step("realtime", "DisableRealtimeMonitoring", "bool", "1"), AntivirusActions.Steps(S("realtime"), "0", "1").Single());
        var list = DefenderSettings.All.First(s => s.Type == "list" && s.Key != "proxybypass");
        Assert.Equal([("drop", "A"), ("add", "C")], AntivirusActions.Steps(list, "B\nC", "A\nB").Select(s => (s.M, s.V)));
        var parts = AntivirusActions.Parts([.. Enumerable.Range(0, 60).Select(i => new AntivirusActions.Step("x", "y", "add", new string('ä', 500) + i))]).ToList();
        Assert.True(parts.Count > 1);
        Assert.Equal(60, parts.Sum(p => p.Count));
    }

    [Theory]
    [InlineData("quick", 0, "", true, "Ohne Fund beendet.")]
    [InlineData("quick", 2, "Scan finished.", true, "Beendet, Defender hat etwas gefunden. Es steht unter „Funde“.")]
    [InlineData("full", 2, "CmdTool: Failed with hr = 0x80508023", false, "Die Prüfung ist abgebrochen (Code 0x80508023).")]
    [InlineData("update", 0, "", true, "Definitionen aktualisiert.")]
    public void Explains_how_a_scan_ended(string kind, int code, string output, bool ok, string text) => Assert.Equal((ok, text), AntivirusActions.Ended(kind, code, output));
}
