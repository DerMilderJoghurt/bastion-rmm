using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Languages;
using Bastion.Server.Snmp;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bastion.Tests;

/// <summary>Check „WatchGuard“ (ab 0.109.0). Die Form der Werte stammt von einer echten Firebox mit Fireware 2026.5.2, Adressen und Nummern sind erfunden.</summary>
public partial class WatchGuardTests
{
    private const string Root = "1.3.6.1.4.1.3097.";
    private static readonly DateTimeOffset At = new(2026, 12, 28, 18, 50, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static SnmpValueDto V(string oid, string value, string type = SnmpTypes.Gauge) => new(oid, type, value);

    private static List<SnmpValueDto> Box(string support = "Mon, Nov 20 2028 11:59:59 PM", string ips = "Wed, Dec 23 2026 06:39:06 PM", int cpu = 1240, params string[] peers) =>
    [
        V("1.3.6.1.2.1.1.1.0", "T45", SnmpTypes.Text), V("1.3.6.1.2.1.1.3.0", "1986000", SnmpTypes.Ticks), V("1.3.6.1.2.1.25.1.1.0", "59040000", SnmpTypes.Ticks),
        V("1.3.6.1.4.1.2021.4.5.0", "4000000"), V("1.3.6.1.4.1.2021.4.6.0", "2000000"), V("1.3.6.1.4.1.2021.4.14.0", "100000"), V("1.3.6.1.4.1.2021.4.15.0", "260000"),
        V(Root + "6.1.1.0", "07EA0C1C13311A002B010000", SnmpTypes.Hex), V(Root + "6.1.3.0", "<gav_version:2026122>(Mon, Dec 28 2026 07:44:15 PM)", SnmpTypes.Text),
        V(Root + "6.1.4.0", $"<ips_version:18.454>({ips})", SnmpTypes.Text), V(Root + "6.1.5.0", $"<feature key>(SUPPORT: {support})", SnmpTypes.Text),
        V(Root + "6.3.1.0", "<sysa:2026.5.2.B755029>  <sysb:2025.1.1.B723057>", SnmpTypes.Text), V(Root + "6.3.78.0", cpu.ToString()), V(Root + "6.3.80.0", "1318"), V(Root + "6.6.1.0", "0"), V(Root + "6.6.2.0", "NULL", SnmpTypes.Text),
        .. peers.SelectMany((p, i) => new[]
        {
            V($"{Root}5.1.1.2.1.3.{i}", p, SnmpTypes.Address), V($"{Root}5.1.1.2.1.6.{i}", "2048"), V($"{Root}5.1.1.2.1.7.{i}", "1024"),
            V($"{Root}6.5.1.2.1.3.{i}", p, SnmpTypes.Address), V($"{Root}6.5.1.2.1.6.{i}", "07EA0C1C0F170F002B010000", SnmpTypes.Hex),
        }),
    ];
    private static SnmpValueDto[] Cluster(string first = "80DA1", int role1 = 3, string second = "80DA2", int role2 = 2, int health = 100, int ports = 100) =>
    [
        V(Root + "6.6.1.0", "1"), V(Root + "6.6.2.0", first, SnmpTypes.Text), V(Root + "6.6.3.0", role1.ToString()), V(Root + "6.6.4.0", "100"), V(Root + "6.6.5.0", "0"), V(Root + "6.6.6.0", "100"), V(Root + "6.6.7.0", "100"),
        V(Root + "6.6.8.0", second, SnmpTypes.Text), V(Root + "6.6.9.0", role2.ToString()), V(Root + "6.6.10.0", health.ToString()), V(Root + "6.6.11.0", "0"), V(Root + "6.6.12.0", ports.ToString()), V(Root + "6.6.13.0", "100"),
    ];
    private static List<SnmpValueDto> With(List<SnmpValueDto> box, SnmpValueDto[] more) => [.. box.Where(v => !more.Any(m => m.Oid == v.Oid)), .. more];
    /// <summary>Dieselbe Firebox zu einer anderen Zeit, mit aktuellen Signaturen. Ihre Tunnel stehen seit dem Morgen.</summary>
    private static List<SnmpValueDto> BoxAt(DateTimeOffset at, params string[] peers)
    {
        var date = at.ToString("ddd, MMM dd yyyy hh:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture);
        return With(Box(peers: peers), [V(Root + "6.1.3.0", $"<gav_version:1>({date})", SnmpTypes.Text), V(Root + "6.1.4.0", $"<ips_version:1>({date})", SnmpTypes.Text),
            .. peers.Select((_, i) => V($"{Root}6.5.1.2.1.6.{i}", $"{at.Year:X4}{at.Month:X2}{at.Day:X2}070000002B0000", SnmpTypes.Hex))]);
    }
    private static SnmpReading Reading(IEnumerable<SnmpValueDto> values) => new(values, new MibIndex([]));

    private static readonly SensorManifest Manifest = Load("watchguard");
    private static SensorManifest Load(string id)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        return JsonSerializer.Deserialize<SensorManifest>(File.ReadAllText(Path.Combine(folder.FullName, "src", "Bastion.Server", "Checks", "Server", "sensors", id + ".json")), JsonSerializerOptions.Web)!;
    }

    private static readonly List<string> Said = [];
    private static SensorReading Measure(List<SnmpValueDto> box, WatchGuardSensor.State? state = null, DateTimeOffset? at = null, Dictionary<string, string>? settings = null, bool planned = false)
    {
        var all = Manifest.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (key, value) in settings ?? []) all[key] = value;
        var (limits, now) = (SensorRules.UsualLimits(Manifest), at ?? At);
        var measure = new ServerMeasure(new(all), now, false, null, null, Manifest, limits, Berlin);
        var found = new Findings(measure);
        WatchGuardSensor.Evaluate(Reading(box), now, state ?? new(), planned, measure, found, NullLogger.Instance, Guid.Empty);
        var reading = found.Reading("nichts");
        lock (Said) Said.AddRange([reading.Message, .. reading.Detail!.Split('\n', '\t', '#')]);
        return reading with { Status = SensorRules.Rate(Manifest, limits, reading) };
    }
    private static CheckParts.Row Row(SensorReading r, string name) => CheckParts.Read(r.Detail)!.Groups.SelectMany(g => g.Rows).Single(x => x.Label == name);

    [Fact]
    public void A_healthy_firebox()
    {
        var r = Measure(Box(peers: ["198.51.100.20"]));
        Assert.Equal((SensorStatus.Ok, "CPU 12 % · Arbeitsspeicher 41 % · 1318 Verbindungen"), (r.Status, r.Message));
        Assert.Equal((12.4, 41, 1318, 1, 693, 5, 6.83), (r.Values["cpu"], r.Values["memory"], r.Values["connections"], r.Values["tunnels"], r.Values["licence"], r.Values["signatures"], r.Values["uptime"]));
        var parts = CheckParts.Read(r.Detail)!;
        Assert.False(parts.Cut);
        Assert.Equal(["System", "Lizenz und Signaturen", "VPN-Tunnel"], parts.Groups.Select(g => g.Title));
        Assert.All(parts.Groups.SelectMany(g => g.Rows), x => Assert.Equal("ok", x.Status));
        Assert.Equal(("2026.5.2", "Firebox T45, Build 755029"), (Row(r, "Fireware").Text, Row(r, "Fireware").Hint));
        Assert.Equal(("gilt bis 20.11.2028", "noch 693 Tage"), (Row(r, "Support").Text, Row(r, "Support").Hint));
        Assert.Equal(("28.12.2026 19:44", "Version 2026122"), (Row(r, "Gateway AntiVirus").Text, Row(r, "Gateway AntiVirus").Hint));
        Assert.Equal("seit 28.12.2026 15:23, 2 MB empfangen, 1 MB gesendet", Row(r, "198.51.100.20").Hint);
    }

    [Fact]
    public void Something_else_is_not_a_firebox()
    {
        Assert.False(WatchGuardFacts.Is(Reading([V("1.3.6.1.2.1.1.1.0", "Switch", SnmpTypes.Text)])));
        Assert.True(WatchGuardFacts.Is(Reading(Box())));
        // Unlesbares macht nichts kaputt.
        var r = Measure([V(Root + "6.3.1.0", "?", SnmpTypes.Text), V(Root + "6.1.1.0", "zz", SnmpTypes.Text), V(Root + "6.1.5.0", "<feature key>(N/A)", SnmpTypes.Text), V(Root + "6.6.1.0", "1"), V(Root + "6.5.1.2.1.3.0", "198.51.100.9", SnmpTypes.Address)]);
        Assert.Equal(1, r.Values["tunnels"]);
        Assert.DoesNotContain("licence", r.Values.Keys);
    }

    [Theory]
    [InlineData("Mon, Feb 08 2027 11:59:59 PM", SensorStatus.Warning, "Lizenz läuft in 42 Tagen ab")]
    [InlineData("Wed, Dec 30 2026 11:59:59 AM", SensorStatus.Error, "Lizenz läuft morgen ab")]
    [InlineData("Mon, Dec 28 2026 11:59:59 PM", SensorStatus.Error, "Lizenz läuft heute ab")]
    [InlineData("Tue, Dec 01 2026 11:59:59 PM", SensorStatus.Error, "Lizenz ist abgelaufen")]
    [InlineData("expired", SensorStatus.Error, "Lizenz ist abgelaufen")]
    public void Reports_a_licence_in_time(string ends, SensorStatus status, string message)
    {
        var r = Measure(Box(support: ends));
        Assert.Equal((status, message), (r.Status, r.Message));
        Assert.Equal(status == SensorStatus.Error ? "bad" : "warn", Row(r, "Support").Status);
    }

    [Fact]
    public void The_first_licence_to_end_counts()
    {
        var r = Measure(Box(support: "Mon, Nov 20 2028 11:59:59 PM, GAV: Mon, Feb 08 2027 11:59:59 PM"));
        Assert.Equal((SensorStatus.Warning, "Lizenz GAV läuft in 42 Tagen ab", 42), (r.Status, r.Message, r.Values["licence"]));
        Assert.Equal("ok", Row(r, "Support").Status);
    }

    [Fact]
    public void Old_signatures_and_high_load()
    {
        var r = Measure(Box(ips: "Tue, Dec 01 2026 06:39:06 PM", cpu: 9500));
        Assert.Equal((SensorStatus.Warning, "CPU 95 % · Intrusion Prevention ist seit 27 Tagen nicht aktualisiert"), (r.Status, r.Message));
        Assert.Equal(("warn", "Über dem Grenzwert"), (Row(r, "CPU").Status, Row(r, "CPU").State));
    }

    // ---- VPN ----

    [Fact]
    public void Learns_a_peer_after_a_day_and_reports_it_missing()
    {
        WatchGuardSensor.State state = new();
        var t = At;
        for (; t <= At.AddHours(25); t = t.AddMinutes(5))
        {
            // Der Check merkt sich seinen Stand als JSON.
            state = JsonSerializer.Deserialize<WatchGuardSensor.State>(JsonSerializer.Serialize(state))!;
            Assert.Equal(SensorStatus.Ok, Measure(BoxAt(t, ["198.51.100.20", "203.0.113.77"]), state, t).Status);
        }
        var r = Measure(BoxAt(t, ["203.0.113.77"]), state, t);
        Assert.Equal((SensorStatus.Error, "VPN-Tunnel zu 198.51.100.20 ist getrennt", 1), (r.Status, r.Message, r.Values["tunnels"]));
        Assert.Equal(("bad", "Kein Tunnel mehr seit 29.12.2026 20:50"), (Row(r, "198.51.100.20").Status, Row(r, "198.51.100.20").State));
        Assert.Equal(SensorStatus.Ok, Measure(BoxAt(t, ["203.0.113.77"]), state, t, new() { ["vpn"] = "false" }).Status);
        Assert.Equal(SensorStatus.Ok, Measure(BoxAt(t, ["203.0.113.77"]), state, t, new() { ["peers"] = "203.0.113.77" }).Status);
        Assert.Equal(SensorStatus.Ok, Measure(BoxAt(t.AddMinutes(5), ["198.51.100.20", "203.0.113.77"]), state, t.AddMinutes(5)).Status);
        // Einen Monat weg heißt: Es gibt ihn nicht mehr.
        for (; t < At.AddDays(33); t = t.AddMinutes(15)) r = Measure(BoxAt(t, ["203.0.113.77"]), state, t);
        Assert.Equal(SensorStatus.Ok, SensorRules.Rate(Manifest, new Dictionary<string, double>(), r));
        Assert.DoesNotContain("198.51.100.20", r.Detail);
    }

    [Fact]
    public void A_laptop_at_work_is_no_site()
    {
        WatchGuardSensor.State state = new();
        for (var t = At; t < At.AddDays(5); t = t.AddMinutes(5))
            Assert.Equal(SensorStatus.Ok, Measure(BoxAt(t, t.Hour is >= 7 and < 17 ? ["203.0.113.5"] : []), state, t).Status);
        Assert.DoesNotContain(state.Peers.All, p => p.Value.Known);
    }

    [Fact]
    public void Named_peers_must_be_there_at_once()
    {
        var r = Measure(Box(), settings: new() { ["peers"] = "198.51.100.41, 198.51.100.42" });
        Assert.Equal((SensorStatus.Error, "VPN-Tunnel zu 198.51.100.41 ist getrennt · VPN-Tunnel zu 198.51.100.42 ist getrennt"), (r.Status, r.Message));
        Assert.Equal("Bisher nie verbunden", Row(r, "198.51.100.41").State);
    }

    [Fact]
    public void The_vpn_check_reads_a_firebox_too()
    {
        var sensor = Load("vpn");
        SensorReading Vpn(string names, params string[] peers)
        {
            var measure = new ServerMeasure(new(new Dictionary<string, string> { ["names"] = names }), At, false, null, null, sensor, new Dictionary<string, double>(), Berlin);
            var found = new Findings(measure);
            VpnSensor.Firebox(WatchGuardFacts.Tunnels(Reading(Box(peers: peers))), At, new(), measure, found, NullLogger.Instance, Guid.Empty);
            return found.Reading("keine");
        }
        Assert.Equal("198.51.100.20 verbunden", Vpn("", "198.51.100.20").Message);
        Assert.Equal((SensorStatus.Error, "203.0.113.77: getrennt"), Vpn("203.0.113.77", "198.51.100.20") is var r ? (r.Status, r.Message) : default);
        Assert.Equal((SensorStatus.NotAvailable, "keine"), Vpn("") is var n ? (n.Status, n.Message) : default);
    }

    // ---- FireCluster ----

    [Fact]
    public void Watches_a_firecluster()
    {
        WatchGuardSensor.State state = new();
        var r = Measure(With(Box(), Cluster()), state);
        Assert.Equal((SensorStatus.Ok, "aktiv", "Reserve"), (r.Status, Row(r, "Mitglied 1").Text, Row(r, "Mitglied 2").Text));
        Assert.Equal("Seriennummer 80DA1, Zustand 100, überwachte Anschlüsse 100", Row(r, "Mitglied 1").Hint);
        // Den Wert für die Hardware liefert die Firebox ab Werk nicht, 0 ist dort kein Fehler.
        r = Measure(With(Box(), Cluster(ports: 50)), state);
        Assert.Equal((SensorStatus.Warning, "FireCluster: Mitglied 2 meldet einen getrennten Anschluss"), (r.Status, r.Message));
        Assert.Equal(SensorStatus.Ok, Measure(With(Box(), Cluster(ports: 50)), state, settings: new() { ["cluster"] = "false" }).Status);
        r = Measure(With(Box(), Cluster(second: "NULL", role2: 0, health: 0, ports: 0)), state);
        Assert.Equal((SensorStatus.Error, "FireCluster: Mitglied 2 fehlt"), (r.Status, r.Message));
        r = Measure(With(Box(), Cluster(health: 40)), state);
        Assert.Equal((SensorStatus.Warning, "FireCluster: Mitglied 2 ist nicht gesund"), (r.Status, r.Message));
        r = Measure(With(Box(), Cluster(role2: 4)), state);
        Assert.Equal((SensorStatus.Warning, "FireCluster: Mitglied 2 springt bei einem Ausfall nicht ein"), (r.Status, r.Message));
    }

    [Fact]
    public void A_failover_is_reported_for_an_hour_unless_planned()
    {
        var after = With(Box(), Cluster(role1: 2, role2: 3));
        WatchGuardSensor.State state = new(), quiet = new();
        Measure(With(Box(), Cluster()), state);
        var r = Measure(after, state, At.AddMinutes(5));
        Assert.Equal((SensorStatus.Warning, "FireCluster hat auf Mitglied 2 gewechselt"), (r.Status, r.Message));
        Assert.Equal(("warn", "Hat 28.12.2026 19:55 übernommen"), (Row(r, "Mitglied 2").Status, Row(r, "Mitglied 2").State));
        Assert.Equal(SensorStatus.Warning, Measure(after, state, At.AddMinutes(50)).Status);
        Assert.Equal(SensorStatus.Ok, Measure(after, state, At.AddMinutes(70)).Status);
        Measure(With(Box(), Cluster()), quiet);
        Assert.Equal(SensorStatus.Ok, Measure(after, quiet, At.AddMinutes(5), planned: true).Status);
    }

    // ---- Neustart, Firmware, Zugang ----

    [Fact]
    public void Counts_from_the_start_of_the_box_and_not_of_snmp()
    {
        Assert.Equal(590_400, SnmpFacts.Uptime(Reading(Box())));
        var r = Measure(Box(), new() { Restart = new() { Restarted = At.AddMinutes(-20) } });
        Assert.Equal((SensorStatus.Warning, "Vor 20 Min neu gestartet"), (r.Status, r.Message));
        Assert.Equal("Gerade neu gestartet", Row(r, "Laufzeit").State);
        Assert.Equal(SensorStatus.Ok, Measure(Box(), new() { Restart = new() { Restarted = At.AddMinutes(-20) } }, settings: new() { ["restart"] = "false" }).Status);
    }

    [Theory]
    // Für alle erst mit 12.11.4 behoben, für T15 und T35 schon mit 12.5.13.
    [InlineData("12.5.12", false)]
    [InlineData("12.5.13", true)]
    [InlineData("12.11.3", false)]
    [InlineData("12.11.4", true)]
    [InlineData("12.10.4", false)]
    public void Old_boxes_have_their_own_updates(string version, bool closed)
    {
        VulnMatcher.Range To(string to) => new(1, 1, "watchguard", "fireware_os", "12.0", false, to, false, null, 0);
        Assert.Equal(closed, FirmwareVulns.FixedInTrain([To("12.11.4"), To("12.5.13"), To("12.3.1+722811")], version));
    }

    [Fact]
    public void Names_its_firmware()
    {
        Assert.Equal("2026.5.2", SnmpFacts.Firmware(Reading(Box()))!.Version);
        Assert.Equal("fireware_os", FirmwareVulns.Identify("WatchGuard T45", "2026.5.2")!.Value.Names[0].Product);
        Assert.Equal("fireware_os", VulnNames.Key("Fireware OS"));
        Assert.Equal("watchguard", VulnNames.Key("WatchGuard"));
    }

    [Fact]
    public void Access_comes_from_the_check()
    {
        static SnmpAccess? Of(params (string, string)[] s) => WalkSensor.Access(new(s.ToDictionary(x => x.Item1, x => x.Item2)));
        Assert.Null(Of(("snmp", "2c")));
        Assert.Equal(new("2c", 161, "beispiel"), Of(("snmp", "2c"), ("community", "beispiel")));
        Assert.Equal(new("1", 1161, "beispiel"), Of(("snmp", "1"), ("community", "beispiel"), ("port", "1161")));
        Assert.Null(Of(("snmp", "3"), ("password", "x")));
        Assert.Equal(new("3", 161, null, "monitor"), Of(("snmp", "3"), ("user", "monitor"), ("auth", "SHA-256"), ("cipher", "AES-128")));
        Assert.Equal(new("3", 161, null, "monitor", SnmpOptions.AuthOnly, "SHA-256", "geheim"), Of(("snmp", "3"), ("user", "monitor"), ("auth", "SHA-256"), ("password", "geheim"), ("cipher", "AES-128")));
        Assert.Equal(new("3", 161, null, "monitor", SnmpOptions.AuthPriv, "SHA-256", "geheim", "AES-256", "auch"), Of(("snmp", "3"), ("user", "monitor"), ("auth", "SHA-256"), ("password", "geheim"), ("cipher", "AES-256"), ("privacy", "auch")));
        Assert.All(Manifest.Fields.Single(f => f.Key == "auth").Choices!, c => Assert.Contains(c.Value, SnmpOptions.AuthMethods));
        Assert.All(Manifest.Fields.Single(f => f.Key == "cipher").Choices!, c => Assert.Contains(c.Value, SnmpOptions.PrivacyMethods));
        Assert.All(Manifest.Fields.Single(f => f.Key == "snmp").Choices!, c => Assert.Contains(c.Value, SnmpOptions.Versions));
        Assert.Equal(["community", "password", "privacy"], Manifest.Fields.Where(f => f.Secret).Select(f => f.Key));
        SensorPackage.Validate(Manifest);
    }

    [Fact]
    public void Its_own_address_needs_no_access()
    {
        SensorInput none = new(new Dictionary<string, string> { ["snmp"] = "2c" }), own = new(new Dictionary<string, string> { ["snmp"] = "2c", ["community"] = "beispiel" });
        Assert.True(WalkSensor.IsSelf("Firebox.example", "firebox.example", none));
        Assert.False(WalkSensor.IsSelf("192.0.2.1", "192.0.2.2", none));
        Assert.False(WalkSensor.IsSelf("192.0.2.1", "192.0.2.1", own));
        Assert.False(WalkSensor.IsSelf("192.0.2.1", null, none)); // Gerät mit Agent
    }

    [GeneratedRegex(@"[äöüßÄÖÜ]|\b(Lizenz|Arbeitsspeicher|Verbindung(en)?|Mitglied|seit|Seit|noch|Tage?|gilt|bis|abgelaufen|getrennt|verbunden|aktiv|Reserve|wartet|nicht|Zustand|Seriennummer|Laufzeit|empfangen|gesendet|Kein|Neustart|neu|Hat|heute|morgen)\b")]
    private static partial Regex German();

    [Fact]
    public void In_english_nothing_stays_german()
    {
        A_healthy_firebox(); Named_peers_must_be_there_at_once(); Watches_a_firecluster(); A_failover_is_reported_for_an_hour_unless_planned(); Counts_from_the_start_of_the_box_and_not_of_snmp(); Old_signatures_and_high_load(); The_first_licence_to_end_counts();
        foreach (var ends in new[] { "Mon, Feb 08 2027 11:59:59 PM", "Wed, Dec 30 2026 11:59:59 AM", "Mon, Dec 28 2026 11:59:59 PM", "expired" }) Measure(Box(support: ends));
        var english = new Language("en", "English", "en-GB", new Dictionary<string, string>(Manifest.Texts!["en"]) { ["{0} Tage, {1} Std"] = "{0} days, {1} h" });
        List<string> said;
        lock (Said) said = [.. Said.Distinct().Where(t => t is not ("[Liste]" or "[Ende]"))];
        Assert.Equal([], said.Select(t => (t, Now: english.Say(t))).Where(t => German().IsMatch(t.Now)).Select(t => $"{t.t} -> {t.Now}"));
    }
}
