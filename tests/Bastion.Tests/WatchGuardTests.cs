using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Sensors.WatchGuard;
using Bastion.Server.Checks;
using Bastion.Server.Checks.Server;
using Bastion.Server.Languages;
using Bastion.Server.Snmp;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;

// Dieselbe Datei steckt im Server und im Sensor-Paket.
using Facts = Bastion.Server.Checks.Server.WatchGuardFacts;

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

    private static readonly SensorManifest Manifest = Read(Path.Combine("Bastion.Sensors.WatchGuard", "sensor.json"));
    private static SensorManifest Load(string id) => Read(Path.Combine("Bastion.Server", "Checks", "Server", "sensors", id + ".json"));
    private static SensorManifest Read(string file)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        return JsonSerializer.Deserialize<SensorManifest>(File.ReadAllText(Path.Combine(folder.FullName, "src", file)), JsonSerializerOptions.Web)!;
    }

    private static readonly List<string> Said = [];
    private static SensorReading Measure(List<SnmpValueDto> box, WatchGuardSensor.State? state = null, DateTimeOffset? at = null, Dictionary<string, string>? settings = null, bool planned = false, IReadOnlyList<SnmpTrap>? traps = null, string? problem = null)
    {
        var all = Manifest.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (key, value) in settings ?? []) all[key] = value;
        var (limits, now) = (SensorRules.UsualLimits(Manifest), at ?? At);
        SnmpSensorInput input = new()
        {
            Values = Reading(box), Settings = new(all), Manifest = Manifest, Limits = limits, ReadUtc = now, NowUtc = now, Zone = Berlin, Maintained = _ => Task.FromResult(planned),
            Memory = state is null ? null : JsonSerializer.Serialize(state), Traps = traps ?? [], TrapProblem = problem,
        };
        var result = new WatchGuardSensor().EvaluateAsync(input, default).Result;
        // Der Check merkt sich seinen Stand als JSON.
        if (state is not null) Copy(JsonSerializer.Deserialize<WatchGuardSensor.State>(result.Memory!)!, state);
        var reading = result.Reading;
        lock (Said) Said.AddRange([reading.Message, .. reading.Detail!.Split('\n', '\t', '#')]);
        return reading with { Status = SensorRules.Rate(Manifest, limits, reading) };
    }
    private static void Copy(WatchGuardSensor.State from, WatchGuardSensor.State to)
        => (to.Host, to.Restart, to.Peers, to.Leader, to.Switched, to.Meter, to.Alarms) = (from.Host, from.Restart, from.Peers, from.Leader, from.Switched, from.Meter, from.Alarms);
    private static CheckParts.Row Row(SensorReading r, string name) => CheckParts.Read(r.Detail)!.Groups.SelectMany(g => g.Rows).Single(x => x.Label == name);

    [Fact]
    public void A_healthy_firebox()
    {
        var r = Measure(Box(peers: ["198.51.100.20"]));
        Assert.Equal((SensorStatus.Ok, "CPU 12 % · Arbeitsspeicher 41 % · 1318 Verbindungen"), (r.Status, r.Message));
        Assert.Equal((12.4, 41, 1318, 1, 693, 5, 6.83), (r.Values["cpu"], r.Values["memory"], r.Values["connections"], r.Values["tunnels"], r.Values["licence"], r.Values["signatures"], r.Values["uptime"]));
        var parts = CheckParts.Read(r.Detail)!;
        Assert.False(parts.Cut);
        Assert.Equal(["VPN-Tunnel", "System", "Lizenz und Signaturen"], parts.Groups.Select(g => g.Title));
        Assert.All(parts.Groups.SelectMany(g => g.Rows), x => Assert.Equal("ok", x.Status));
        Assert.Equal(("2026.5.2", "Firebox T45, Build 755029"), (Row(r, "Fireware").Text, Row(r, "Fireware").Hint));
        Assert.Equal(("gilt bis 20.11.2028", "noch 693 Tage"), (Row(r, "Support").Text, Row(r, "Support").Hint));
        Assert.Equal(("28.12.2026 19:44", "Version 2026122"), (Row(r, "Gateway AntiVirus").Text, Row(r, "Gateway AntiVirus").Hint));
        Assert.Equal("seit 28.12.2026 15:23 · 2 MB empfangen · 1 MB gesendet", Row(r, "198.51.100.20").Hint);
    }

    [Fact]
    public void Something_else_is_not_a_firebox()
    {
        Assert.False(Facts.Is(Reading([V("1.3.6.1.2.1.1.1.0", "Switch", SnmpTypes.Text)])));
        Assert.True(Facts.Is(Reading(Box())));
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
            VpnSensor.Firebox(Facts.Tunnels(Reading(Box(peers: peers))), At, new(), measure, found, _ => { });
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

    // ---- Durchsatz, Richtlinien, DHCP und PPPoE (ab 0.110.0) ----

    /// <summary>Firebox mit Zählern. Je Minute 60 MB empfangen und 15 MB gesendet.</summary>
    private static List<SnmpValueDto> Busy(double minutes, int errors = 0, long discarded = 0, string start = "07EA0C1C0F170F002B010000", long tunnel = -1)
    {
        var received = (long)(minutes * 60_000_000);
        var kb = tunnel >= 0 ? tunnel : received / 10 / 1024;
        return With(BoxAt(At.AddMinutes(minutes), "198.51.100.20"),
        [
            V(Root + "6.3.9.0", (5_000_000_000 + received).ToString(), SnmpTypes.Counter64), V(Root + "6.3.8.0", (1_000_000_000 + received / 4).ToString(), SnmpTypes.Counter64),
            V(Root + "4.2.2.1.2.0", "Internet", SnmpTypes.Text), V(Root + "4.2.2.1.3.0", received.ToString(), SnmpTypes.Counter64), V(Root + "4.2.2.1.14.0", "0"), V(Root + "4.2.2.1.18.0", "120"),
            V(Root + "4.2.2.1.2.1", "Webserver", SnmpTypes.Text), V(Root + "4.2.2.1.3.1", (received / 4).ToString(), SnmpTypes.Counter64), V(Root + "4.2.2.1.14.1", "0"), V(Root + "4.2.2.1.18.1", "1"),
            V(Root + "4.2.2.1.2.2", "Gastnetz", SnmpTypes.Text), V(Root + "4.2.2.1.3.2", "77", SnmpTypes.Counter64), V(Root + "4.2.2.1.14.2", "0"), V(Root + "4.2.2.1.18.2", "0"),
            V(Root + "4.2.2.1.2.3", "Unhandled External Packet", SnmpTypes.Text), V(Root + "4.2.2.1.3.3", "0", SnmpTypes.Counter64), V(Root + "4.2.2.1.14.3", (1000 + discarded).ToString()), V(Root + "4.2.2.1.18.3", "0"),
            V(Root + "6.5.1.2.1.6.0", start, SnmpTypes.Hex), V(Root + "6.5.1.2.1.28.0", kb.ToString()), V(Root + "6.5.1.2.1.29.0", (kb / 2).ToString()), V(Root + "6.5.1.2.1.33.0", (7 + errors).ToString()),
        ]);
    }
    private static SnmpValueDto[] Dhcp(int used, string to = "192.0.2.109") =>
    [
        V(Root + "6.2.1.1.0", "1"), V(Root + "6.2.1.2.0", "192.0.2.10", SnmpTypes.Address), V(Root + "6.2.1.3.0", to, SnmpTypes.Address), V(Root + "6.2.1.4.0", "2880000", SnmpTypes.Ticks), V(Root + "6.2.1.5.0", used.ToString()),
    ];

    [Fact]
    public void Counts_what_goes_through()
    {
        WatchGuardSensor.State state = new();
        var r = Measure(Busy(0), state, At);
        Assert.DoesNotContain("in", r.Values.Keys);
        Assert.Equal("ab der nächsten Messung", Row(r, "Empfangen").Text);
        r = Measure(Busy(5, errors: 2, discarded: 50), state, At.AddMinutes(5));
        Assert.Equal((SensorStatus.Ok, "CPU 12 % · Arbeitsspeicher 41 % · 1318 Verbindungen"), (r.Status, r.Message));
        Assert.Equal((8, 2, 0.8, 0.4, 2, 50), (r.Values["in"], r.Values["out"], r.Values["vpnIn"], r.Values["vpnOut"], r.Values["vpnErrors"], r.Values["dropped"]));
        Assert.Equal(["Durchsatz", "Richtlinien", "VPN-Tunnel", "System", "Lizenz und Signaturen"], CheckParts.Read(r.Detail)!.Groups.Select(g => g.Title));
        Assert.Equal(("8 Mbit/s", "seit 19:50 Uhr 286 MB"), (Row(r, "Empfangen").Text, Row(r, "Empfangen").Hint));
        Assert.Equal(("8 Mbit/s", "120 Verbindungen · seit 19:50 Uhr 286 MB · nichts verworfen"), (Row(r, "Internet").Text, Row(r, "Internet").Hint));
        Assert.StartsWith("1 Verbindung ·", Row(r, "Webserver").Hint);
        Assert.Equal(("info", "50 je Stunde verworfen"), (Row(r, "Unhandled External Packet").Status, Row(r, "Unhandled External Packet").Text));
        Assert.Equal("kein Verkehr", Row(r, "1 weitere Richtlinie").Text);
        Assert.Equal("1,2 Mbit/s", Row(r, "198.51.100.20").Text);
        Assert.EndsWith("2 Fehler je Stunde", Row(r, "198.51.100.20").Hint);
        // Gleich noch einmal gemessen bleiben die Werte stehen.
        r = Measure(Busy(5.1, errors: 2, discarded: 50), state, At.AddMinutes(5.1));
        Assert.Equal(8, r.Values["in"]);
        // Um Mitternacht beginnt der Tag neu, eine Stunde später zählen die alten Fehler nicht mehr.
        r = Measure(Busy(360, errors: 2, discarded: 50), state, At.AddMinutes(360));
        Assert.StartsWith("heute ", Row(r, "Gesendet").Hint);
        Assert.Equal((0, 0), (r.Values["vpnErrors"], r.Values["dropped"]));
    }

    [Fact]
    public void A_restart_or_a_new_key_does_not_look_like_traffic()
    {
        WatchGuardSensor.State state = new();
        Measure(Busy(60, tunnel: 90_000_000), state, At.AddMinutes(60));
        // Der Schlüssel wechselt, die Zähler beginnen von vorn.
        var r = Measure(Busy(65, tunnel: 6000, start: "07EA0C1C14360F002B010000"), state, At.AddMinutes(65));
        Assert.Equal(0.2, r.Values["vpnIn"]);
        // Ein alter Schlüssel, den Bastion noch nie gesehen hat, zählt erst ab jetzt.
        r = Measure(Busy(70, tunnel: 80_000_000, start: "07EA0C1C0A000F002B010000"), state, At.AddMinutes(70));
        Assert.Equal(0, r.Values["vpnIn"]);
        // Nach einem Neustart zählt die Firebox von null.
        r = Measure(With(Busy(75), [V(Root + "6.3.9.0", "3000000", SnmpTypes.Counter64), V(Root + "4.2.2.1.3.0", "3000000", SnmpTypes.Counter64)]), state, At.AddMinutes(75));
        Assert.Equal(0.1, r.Values["in"]);
        Assert.Equal("80 kbit/s", Row(r, "Internet").Text);
    }

    [Fact]
    public void Vpn_errors_and_drops_over_the_limit()
    {
        WatchGuardSensor.State state = new();
        Measure(Busy(0), state, At);
        var r = Measure(Busy(5, errors: 250), state, At.AddMinutes(5));
        Assert.Equal((SensorStatus.Warning, "250 VPN-Fehler je Stunde"), (r.Status, r.Message));
        Assert.Equal(("warn", "250 Fehler je Stunde"), (Row(r, "198.51.100.20").Status, Row(r, "198.51.100.20").State));
    }

    [Fact]
    public void Watches_the_addresses_it_hands_out()
    {
        var r = Measure(With(Box(), Dhcp(60)));
        Assert.Equal((SensorStatus.Ok, 60), (r.Status, r.Values["dhcp"]));
        Assert.Equal(("60 von 100 vergeben", "192.0.2.10 bis 192.0.2.109 · gilt 8 Std 0 Min"), (Row(r, "DHCP-Server").Text, Row(r, "DHCP-Server").Hint));
        r = Measure(With(Box(), Dhcp(95)));
        Assert.Equal((SensorStatus.Warning, "DHCP: 95 von 100 Adressen vergeben"), (r.Status, r.Message));
        // Mehr als hineinpassen: Dann gibt es weitere Netze, und die Firebox nennt nur eines.
        r = Measure(With(Box(), Dhcp(140)));
        Assert.Equal((SensorStatus.Ok, "140 vergeben", false), (r.Status, Row(r, "DHCP-Server").Text, r.Values.ContainsKey("dhcp")));
        r = Measure(With(Box(), [V(Root + "6.2.1.1.0", "2"), V(Root + "6.2.1.7.0", "192.0.2.5", SnmpTypes.Address)]));
        Assert.Equal(("leitet weiter", "192.0.2.5"), (Row(r, "DHCP").Text, Row(r, "DHCP").Hint));
        r = Measure(With(Box(), [V(Root + "6.2.1.1.0", "0")]));
        Assert.DoesNotContain("DHCP", r.Detail);
    }

    [Fact]
    public void Reports_pppoe_without_an_address()
    {
        SnmpValueDto[] Dial(string ip, int status) => [V(Root + "6.2.3.1.0", "1"), V(Root + "6.2.3.2.0", status.ToString()), V(Root + "6.2.3.3.0", ip, SnmpTypes.Address), V(Root + "6.2.3.9.0", "26640000", SnmpTypes.Ticks)];
        var r = Measure(With(Box(), Dial("203.0.113.9", 5)));
        Assert.Equal(("verbunden", "203.0.113.9 · Dauer 3 Tage, 2 Std"), (Row(r, "PPPoE").Text, Row(r, "PPPoE").Hint));
        r = Measure(With(Box(), Dial("0.0.0.0", 0)));
        Assert.Equal((SensorStatus.Error, "PPPoE ist getrennt"), (r.Status, r.Message));
        Assert.Equal("wird aufgebaut", Row(Measure(With(Box(), Dial("0.0.0.0", 2))), "PPPoE").Text);
        Assert.Equal(SensorStatus.Ok, Measure(With(Box(), Dial("0.0.0.0", 0)), settings: new() { ["pppoe"] = "false" }).Status);
    }

    // ---- Meldungen der Firebox ----

    private static SnmpTrap Alarm(long id, int level, string name, string text, DateTimeOffset? at = null) => new(id, at ?? At, Root + "2.3.0.1", new Dictionary<string, string>
        { [Root + "2.4.1.0"] = "17", [Root + "2.4.2.0"] = name, [Root + "2.4.4.0"] = level.ToString(), [Root + "2.4.5.0"] = "firebox", [Root + "2.4.6.0"] = text });

    [Fact]
    public void Shows_what_the_firebox_reports_itself()
    {
        WatchGuardSensor.State state = new();
        List<SnmpTrap> traps = [Alarm(1, 2, "IPS", "Angriff blockiert"), Alarm(2, 4, "Multi-WAN", "WAN2 ist wieder da"), Alarm(3, 2, "IPS", "Noch ein\tAngriff"), new(4, At, Root + "2.3.0.3", new Dictionary<string, string>())];
        Dictionary<string, string> error = new() { ["traps"] = "error", ["trapHours"] = "8" };
        // Ab Werk ist es aus.
        Assert.Equal(SensorStatus.Ok, Measure(Box(), traps: traps).Status);
        var r = Measure(Box(), state, settings: error, traps: traps);
        Assert.Equal((SensorStatus.Warning, "Meldung der Firebox: IPS, Noch ein Angriff"), (r.Status, r.Message));
        var rows = CheckParts.Read(r.Detail)!.Groups[0].Rows;
        Assert.Equal(["warn IPS Stufe Fehler · 2 mal", "info Multi-WAN WAN2 ist wieder da · Stufe normal", "info SNMP an der Firebox gestartet · Stufe normal"], rows.Select(x => $"{x.Status} {x.Text} {x.Hint}"));
        // Dieselben noch einmal zählen nicht doppelt.
        r = Measure(Box(), state, At.AddMinutes(5), error, traps: traps);
        Assert.Contains("2 mal", r.Detail);
        Assert.Equal(SensorStatus.Error, Measure(Box(), state, At.AddMinutes(10), error, traps: [Alarm(9, 1, "Fan", "stopped", At.AddMinutes(9))]).Status);
        r = Measure(BoxAt(At.AddHours(9)), state, At.AddHours(9), error);
        Assert.Equal((SensorStatus.Ok, "in den letzten 8 Stunden"), (r.Status, Row(r, "Keine Meldungen").Text));
        Assert.Equal(SensorStatus.Warning, Measure(Box(), settings: new() { ["traps"] = "all" }, traps: [traps[1]]).Status);
        Assert.Equal(SensorStatus.Ok, Measure(Box(), settings: new() { ["traps"] = "warning" }, traps: [traps[1]]).Status);
        SnmpTrap port = new(1, At, "1.3.6.1.6.3.1.1.5.3", new Dictionary<string, string> { ["1.3.6.1.2.1.2.2.1.2.4"] = "eth3" });
        Assert.Equal("Meldung der Firebox: Anschluss eth3, getrennt", Measure(Box(), settings: new() { ["traps"] = "warning" }, traps: [port]).Message);
    }

    [Fact]
    public void Says_why_nothing_arrives()
    {
        var r = Measure(Box(), settings: new() { ["traps"] = "all" }, problem: "UDP-Port 162 ist an diesem Gerät schon belegt.");
        Assert.Equal((SensorStatus.Ok, "skip", "UDP-Port 162 ist an diesem Gerät schon belegt."), (r.Status, Row(r, "Empfang").Status, Row(r, "Empfang").State));
    }

    [Fact]
    public void Remembers_what_the_check_knew_before_the_update()
    {
        // So stand es in der 0.109.0 in der Datenbank.
        const string old = """{"Host":"","Restart":{"Uptime":590000,"Restarted":null},"Peers":{"All":{"203.0.113.77":{"Since":"2026-12-20T10:00:00+00:00","Last":"2026-12-28T18:45:00+00:00","Known":true}}},"Leader":null,"Switched":null}""";
        var r = Measure(Box(), JsonSerializer.Deserialize<WatchGuardSensor.State>(old));
        Assert.Equal((SensorStatus.Error, "VPN-Tunnel zu 203.0.113.77 ist getrennt"), (r.Status, r.Message));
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
        Counts_what_goes_through(); A_restart_or_a_new_key_does_not_look_like_traffic(); Vpn_errors_and_drops_over_the_limit(); Watches_the_addresses_it_hands_out(); Reports_pppoe_without_an_address(); Shows_what_the_firebox_reports_itself(); A_healthy_firebox(); Named_peers_must_be_there_at_once(); Watches_a_firecluster(); A_failover_is_reported_for_an_hour_unless_planned(); Counts_from_the_start_of_the_box_and_not_of_snmp(); Old_signatures_and_high_load(); The_first_licence_to_end_counts();
        foreach (var ends in new[] { "Mon, Feb 08 2027 11:59:59 PM", "Wed, Dec 30 2026 11:59:59 AM", "Mon, Dec 28 2026 11:59:59 PM", "expired" }) Measure(Box(support: ends));
        var english = new Language("en", "English", "en-GB", new Dictionary<string, string>(Manifest.Texts!["en"]) { ["{0} Tage, {1} Std"] = "{0} days, {1} h", ["UDP-Port {0} ist an diesem Gerät schon belegt."] = "UDP port {0} is already in use on this device." });
        List<string> said;
        lock (Said) said = [.. Said.Distinct().Where(t => t is not ("[Liste]" or "[Ende]"))];
        Assert.Equal([], said.Select(t => (t, Now: english.Say(t))).Where(t => German().IsMatch(t.Now)).Select(t => $"{t.t} -> {t.Now}"));
    }
}
