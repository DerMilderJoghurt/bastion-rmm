using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Checks.Server;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Templates;
using Bastion.Server.Topology;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Node = Bastion.Server.Topology.Dependencies.Node;
using Contact = Bastion.Server.Topology.Dependencies.Contact;

namespace Bastion.Tests;

/// <summary>Überwachung von Netzwerkgeräten: Schnittstellen, Abhängigkeiten, Wartungsfenster, Ausfallbericht (ab 0.83.0).</summary>
public class NetworkMonitoringTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static SensorManifest Sensor(string id)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        return JsonSerializer.Deserialize<SensorManifest>(File.ReadAllText(Path.Combine(folder.FullName, "src", "Bastion.Server", "Checks", "Server", "sensors", id + ".json")), JsonSerializerOptions.Web)!;
    }

    // ---- Schnittstellen ----

    private static SnmpInterfaceDto Port(int index, string name, string status = "up", long speed = 1_000_000_000, ulong into = 0, ulong outOf = 0, long errors = 0, int type = 6, string? alias = null) =>
        new(index, name, alias, type, speed, null, true, status, into, outOf, true, errors, 0, 0, 0);
    private static NetworkDeviceData Data(long uptime, params SnmpInterfaceDto[] ports) => new(new(null, null, uptime, null, null, null, At), ports, null);

    /// <summary>Misst alle fünf Minuten einmal und gibt das letzte Ergebnis zurück.</summary>
    private static SensorReading Run(Dictionary<string, string> settings, Dictionary<string, double>? limits, int polls, Func<int, SnmpInterfaceDto[]> ports, Func<int, TrafficRate[]>? rates = null, bool network = true, InterfaceSensor.State? state = null)
    {
        var sensor = Sensor("interface");
        var all = sensor.Fields.Where(f => f.Default is not null).ToDictionary(f => f.Key, f => f.Default!);
        foreach (var (key, value) in settings) all[key] = value;
        limits ??= SensorRules.UsualLimits(sensor);
        state ??= new();
        SensorReading reading = null!;
        List<(DateTimeOffset, IReadOnlyList<TrafficRate>)> samples = [];
        for (var i = 0; i < polls; i++)
        {
            var now = At.AddMinutes(5 * i);
            if (rates?.Invoke(i) is { } r) samples.Add((now, r));
            reading = InterfaceSensor.Evaluate(Data(1000 + 300 * i, ports(i)), now, samples, state, new(new(all), now, false, null, null, sensor, limits, Berlin), network);
        }
        return reading with { Status = (SensorStatus)Math.Max((int)reading.Status, (int)SensorRules.Rate(sensor, limits, reading)) };
    }

    [Fact]
    public void An_unused_port_is_no_fault()
    {
        var reading = Run([], null, 3, _ => [Port(1, "ge1"), Port(2, "ge2", "down"), Port(3, "lo", type: 24)]);
        Assert.Equal(SensorStatus.Ok, reading.Status);
        Assert.StartsWith("1 Schnittstelle verbunden", reading.Message);
    }

    [Fact]
    public void A_named_port_must_be_connected()
    {
        var reading = Run(new() { ["ports"] = "Uplink*" }, null, 2, i => [Port(1, "ge1", i == 0 ? "up" : "down", alias: "Uplink Büro"), Port(2, "ge2", "down")]);
        Assert.Equal(SensorStatus.Error, reading.Status);
        Assert.Equal("ge1 (Uplink Büro) ist getrennt", reading.Message);
        Assert.Equal(1, reading.Values["down"]);
    }

    [Fact]
    public void A_slower_port_is_reported()
    {
        var reading = Run(new() { ["speed"] = "all" }, null, 400, i => [Port(1, "ge1", speed: i < 399 ? 1_000_000_000 : 100_000_000)]);
        Assert.Equal(SensorStatus.Warning, reading.Status);
        Assert.Contains("100 Mbit/s statt 1 Gbit/s", reading.Message);
    }

    [Fact]
    public void Old_errors_do_not_count()
    {
        // Der Zähler stand schon vorher auf 5000.
        Assert.Equal(0, Run([], null, 3, _ => [Port(1, "ge1", errors: 5000)]).Values["errors"]);
        Assert.Equal(700, Run([], null, 3, i => [Port(1, "ge1", errors: 5000 + 350 * i)]).Values["errors"]);
    }

    [Fact]
    public void Load_uses_the_stronger_direction()
    {
        var reading = Run([], null, 4, _ => [Port(1, "ge1", speed: 100_000_000)], _ => [new(1, 96_000_000, 1_000_000)]);
        Assert.Equal(96, reading.Values["util"]);
        Assert.Contains("ge1 ist zu 96 % ausgelastet", reading.Message);
        Assert.NotEqual(SensorStatus.Ok, reading.Status);
    }

    [Fact]
    public void Unusual_traffic_needs_time_to_learn()
    {
        SnmpInterfaceDto[] ports(int i) => [Port(1, "ge1")];
        // Der erste Tag sagt nichts, nach zwei Wochen fällt das Zwanzigfache auf.
        Assert.DoesNotContain("factor", Run([], null, 12, ports, i => [new(1, i < 8 ? 10_000_000 : 400_000_000, 0)]).Values.Keys);
        const int days = 14 * 288;
        var reading = Run([], null, days, ports, i => [new(1, i < days - 4 ? 10_000_000 : 400_000_000, 0)]);
        Assert.InRange(reading.Values["factor"], 20, 45);
        Assert.Contains("um diese Zeit üblich sind", reading.Message);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(10, true)]
    public void A_forecast_needs_a_week(int days, bool expected)
    {
        var past = Enumerable.Range(0, days).Select(d => new long[] { d, 500_000_000_000 + d * 10_000_000_000L }).ToList();
        var left = StorageSensor.DaysLeft(past, 100_000_000_000);
        Assert.Equal(expected ? 10 : null, left is { } l ? Math.Round(l) : (double?)null);
        Assert.Null(StorageSensor.DaysLeft([.. past.Select(p => new[] { p[0], 5L })], 100));
    }

    // ---- Switch ----

    [Fact]
    public void Finds_which_device_is_on_which_port()
    {
        static SnmpValueDto V(string oid, string value) => new("1.3.6.1.2.1.17." + oid, "INTEGER", value);
        var ports = SwitchPorts.Read([V("1.4.1.2.5", "105"), V("4.3.1.2.2.0.94.0.83.1", "5"), V("4.3.1.2.2.0.94.0.83.2", "5"), V("4.3.1.2.2.0.94.0.83.3", "7"), V("4.3.1.2.2.0.94.0.83.4", "5"), V("4.3.1.3.2.0.94.0.83.4", "4"), V("7.1.2.2.1.2.10.2.0.94.0.83.1", "5")]);
        Assert.Equal([105, 7], ports.OrderByDescending(p => p.Index).Select(p => p.Index));
        // Die eigene Adresse des Switches fehlt, und dieselbe aus dem VLAN zählt nur einmal.
        Assert.Equal(["02:00:5E:00:53:01", "02:00:5E:00:53:02"], ports.Single(p => p.Index == 105).Macs);
        Assert.Equal(ports.Select(p => p.Index), SwitchPorts.Parse(SwitchPorts.Json([V("4.3.1.2.2.0.94.0.83.3", "7"), V("4.3.1.2.2.0.94.0.83.1", "105")])).Select(p => p.Index));
        Assert.True(SwitchPorts.IsRandom("DA:A1:19:00:00:01"));
        Assert.False(SwitchPorts.IsRandom("00:00:5E:00:53:01"));
    }

    // ---- Abhängigkeiten ----

    private static readonly Guid Agent = Guid.NewGuid(), Router = Guid.NewGuid(), Switch = Guid.NewGuid(), Pc = Guid.NewGuid(), Pc2 = Guid.NewGuid();
    private static Dictionary<Guid, Node> Map => new[]
    {
        new Node(Agent, "Server", false, null, null, null, Switch, Switch, true), new Node(Router, "Router", true, null, null, Agent, null, null, true),
        new Node(Switch, "Switch", true, null, null, Agent, Router, Router, true), new Node(Pc, "PC", false, null, null, null, Switch, Switch, true), new Node(Pc2, "Laptop", false, null, null, null, Router, Router, true),
    }.ToDictionary(n => n.Id);

    [Fact]
    public void Only_the_failed_switch_raises_an_alarm()
    {
        // Das Notebook hängt direkt am Router und überwacht den Switch.
        var map = Map;
        map[Switch] = map[Switch] with { Monitor = Pc2 };
        map[Router] = map[Router] with { Monitor = Pc2 };
        var contacts = new Dictionary<Guid, Contact> { [Router] = new(true, At), [Pc2] = new(true, At), [Switch] = new(false, At, Measured: true), [Pc] = new(false, At), [Agent] = new(false, At) };
        var s = Dependencies.Judge(map, contacts.GetValueOrDefault, new HashSet<Guid>());
        Assert.Equal(new[] { Agent, Pc }.Order(), s.Behind.Keys.Order());
        Assert.All(s.Behind.Values, b => Assert.Equal("Switch", b.By.Name));
        Assert.Empty(s.Lost);
    }

    [Fact]
    public void A_pc_that_still_answers_proves_the_switch_works()
    {
        var map = Map;
        map[Switch] = map[Switch] with { Monitor = Pc2 };
        var contacts = new Dictionary<Guid, Contact> { [Router] = new(true, At), [Pc2] = new(true, At), [Switch] = new(false, At, Measured: true), [Pc] = new(true, At), [Agent] = new(false, At) };
        Assert.Empty(Dependencies.Judge(map, contacts.GetValueOrDefault, new HashSet<Guid>()).Behind);
    }

    [Fact]
    public void When_everything_is_gone_the_outermost_device_speaks()
    {
        var contacts = new Dictionary<Guid, Contact> { [Router] = new(false, At), [Switch] = new(false, At), [Pc] = new(false, At.AddSeconds(30)), [Pc2] = new(false, At.AddSeconds(40)), [Agent] = new(false, At.AddSeconds(20)) };
        var s = Dependencies.Judge(Map, contacts.GetValueOrDefault, new HashSet<Guid>());
        Assert.Equal([Router], s.Lost.Keys);
        Assert.Equal(new[] { Agent, Pc, Pc2, Switch }.Order(), s.Behind.Keys.Order());
        // Ein einzelner PC, der ausgeht, ist nur ein PC.
        contacts[Pc2] = new(true, At); contacts[Agent] = new(true, At); contacts[Router] = contacts[Switch] = new(true, At);
        Assert.Empty(Dependencies.Judge(Map, contacts.GetValueOrDefault, new HashSet<Guid>()).Behind);
    }

    // ---- Wartungsfenster ----

    private static MaintenanceWindowEntity Window(int days, int start, int minutes) => new() { Name = "Neustart", Days = days, StartMinute = start, Minutes = minutes };

    [Fact]
    public void A_window_goes_past_midnight()
    {
        // Dienstag, 23 Uhr bis Mittwoch 1 Uhr in Berlin
        var w = Window(1 << 1, 23 * 60, 120);
        var start = new DateTimeOffset(2026, 12, 15, 22, 0, 0, TimeSpan.Zero);
        Assert.Null(MaintenanceWindows.Running(w, Berlin, start.AddMinutes(-1)));
        Assert.Equal((start, start.AddHours(2)), MaintenanceWindows.Running(w, Berlin, start.AddMinutes(110)));
        Assert.Null(MaintenanceWindows.Running(w, Berlin, start.AddHours(2)));
        Assert.Equal(start.AddDays(7), MaintenanceWindows.Next(w, Berlin, start.AddMinutes(1)));
        Assert.Equal("Di 23:00 bis 01:00", MaintenanceWindows.Text(w));
    }

    [Fact]
    public void The_time_stays_the_same_in_summer()
    {
        var w = Window(127, 180, 60);
        Assert.Equal(new DateTimeOffset(2026, 7, 2, 1, 0, 0, TimeSpan.Zero), MaintenanceWindows.Next(w, Berlin, new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero)));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 2, 0, 0, TimeSpan.Zero), MaintenanceWindows.Next(w, Berlin, new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void A_window_turns_maintenance_on_only_once_and_never_shortens_it()
    {
        var w = Window(127, 11 * 60, 60);
        var site = new SiteEntity { Name = "Büro" };
        Assert.NotNull(MaintenanceWindows.Apply(w, site, Berlin, At, TimeSpan.Zero));
        Assert.Equal(At.AddHours(1), site.MaintenanceUntilUtc);
        // Von Hand beendet, bleibt es aus.
        site.MaintenanceUntilUtc = null;
        Assert.Null(MaintenanceWindows.Apply(w, site, Berlin, At.AddMinutes(5), TimeSpan.Zero));
        w.LastStartUtc = null;
        (site.MaintenanceUntilUtc, site.MaintenanceSetUtc) = (At.AddDays(1), At);
        Assert.Null(MaintenanceWindows.Apply(w, site, Berlin, At, TimeSpan.Zero));
        Assert.Equal(At.AddDays(1), site.MaintenanceUntilUtc);
    }

    // ---- Ausfallbericht ----

    private static readonly Guid Here = Guid.NewGuid(), There = Guid.NewGuid();
    private static OutageReport.Device Device(Guid site, bool watched, params (double From, double? To, string? Kind)[] online) =>
        new(Guid.NewGuid(), site, watched, At.AddDays(-9), [.. online.Select(o => (At.AddMinutes(o.From), o.To is { } to ? At.AddMinutes(to) : (DateTimeOffset?)null, o.Kind))]);

    private static List<OutageReport.Row> Find(params OutageReport.Device[] all) => OutageReport.Find(all, Here, At, At.AddHours(10), TimeSpan.FromMinutes(5), []);

    [Fact]
    public void An_outage_needs_every_device_of_the_site()
    {
        var gone = Find(Device(Here, true, (-60, 100, null), (130, null, null)), Device(Here, true, (-60, 101, null), (131, null, null)), Device(There, true, (-60, null, null)));
        var row = Assert.Single(gone);
        Assert.Equal((At.AddMinutes(101), At.AddMinutes(130), 2, false), (row.Start, row.End!.Value, row.Devices, row.Elsewhere));
        Assert.Empty(Find(Device(Here, true, (-60, 100, null), (130, null, null)), Device(Here, false, (-60, null, null))));
    }

    [Fact]
    public void A_shutdown_or_a_short_gap_is_no_outage()
    {
        Assert.Empty(Find(Device(Here, true, (-60, 100, ShutdownKind.Shutdown), (300, null, null))));
        Assert.Empty(Find(Device(Here, true, (-60, 100, null), (103, null, null))));
    }

    [Fact]
    public void If_every_site_is_gone_it_was_bastion()
    {
        var row = Assert.Single(Find(Device(Here, true, (-60, 100, null), (130, null, null)), Device(There, true, (-60, 100, null), (130, null, null))));
        Assert.True(row.Elsewhere);
        var report = new OutageReport(At, At.AddHours(10), [row], [], 1);
        Assert.Equal(100, report.Percent);
        Assert.Equal(95, new OutageReport(At, At.AddHours(10), [row with { Elsewhere = false }], [], 1).Percent);
        Assert.Null(new OutageReport(At, At.AddHours(10), [], [], 0).Percent);
    }

    [Fact]
    public void Bad_measurements_in_a_row_are_one_fault()
    {
        var every = TimeSpan.FromMinutes(5);
        var runs = OutageReport.Runs([(At, 1, "10 % Verlust"), (At.AddMinutes(5), 2, "100 % Verlust"), (At.AddMinutes(30), 1, "langsam")], every);
        Assert.Equal([(At, At.AddMinutes(10), "100 % Verlust", true), (At.AddMinutes(30), At.AddMinutes(35), "langsam", false)], runs);
    }

    // ---- Firmware ----

    [Theory]
    [InlineData("MikroTik RB5009", "RouterOS 7.20.4 (stable)", "mikrotik:routeros", "7.20.4")]
    [InlineData("Synology DS920+", "DSM 7.2.1-69057 Update 5", "synology:diskstation_manager", "7.2.1-69057-5")]
    [InlineData("QNAP TS-464", "5.2.3.3006", "qnap:qts", "5.2.3.3006")]
    [InlineData("QNAP TS-464", "5.2", null, null)]
    [InlineData("FRITZ!Box 7590", "154.08.02", "avm:fritz_os", "154.08.02")]
    [InlineData("DrayTek Vigor 2865", "4.4.5", "draytek:vigor2865_firmware", "4.4.5")]
    [InlineData("Irgendein Switch", "1.2.3", null, null)]
    public void Knows_the_names_of_firmware(string device, string version, string? name, string? number)
    {
        var found = FirmwareVulns.Identify(device, version);
        Assert.Equal((name, number), (found is { } f ? $"{f.Names[0].Vendor}:{f.Names[0].Product}" : null, found?.Version));
    }

    // ---- Vorlagen ----

    [Fact]
    public void Package_templates_use_sensors_that_exist()
    {
        Assert.Equal(PackageTemplate.List.Count, PackageTemplate.List.Select(t => t.Key).Distinct().Count());
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        foreach (var check in PackageTemplate.List.SelectMany(t => t.Checks))
        {
            var file = new[] { "Bastion.Server/Checks/Server/sensors", "Bastion.Sensors.Network/sensors" }.Select(f => Path.Combine(folder.FullName, "src", f, check.Sensor + ".json")).Append(Path.Combine(folder.FullName, "src/Bastion.Sensors.Hardware/sensor.json")).FirstOrDefault(File.Exists);
            Assert.True(file is not null, check.Sensor);
            var sensor = JsonSerializer.Deserialize<SensorManifest>(File.ReadAllText(file!), JsonSerializerOptions.Web)!;
            Assert.Equal(check.Sensor, sensor.Id);
            Assert.All(check.Settings?.Keys.ToList() ?? [], k => Assert.Contains(sensor.Fields, f => f.Key == k));
            Assert.All(check.Limits?.Keys.ToList() ?? [], k => Assert.Contains(sensor.Limits, l => l.Key == k));
            // Sonst lässt sich das Paket gar nicht erst anlegen.
            Assert.Null(SensorRules.Settings(sensor, check.Settings ?? []).Problem);
        }
    }

    [Fact]
    public void Every_sensor_has_english_texts()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BastionRmm.slnx"))) folder = folder.Parent;
        foreach (var file in new[] { "Bastion.Server/Checks/Server/sensors", "Bastion.Sensors.Network/sensors", "Bastion.Sensors.Hardware" }.SelectMany(f => Directory.GetFiles(Path.Combine(folder.FullName, "src", f), "*.json")).Where(f => Path.GetFileName(f) != "snmp.json"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var root = json.RootElement;
            var english = root.GetProperty("texts").GetProperty("en").EnumerateObject().Select(p => p.Name).ToHashSet();
            var texts = new List<string> { root.GetProperty("name").GetString()!, root.GetProperty("description").GetString()! };
            foreach (var list in new[] { "fields", "limits", "values" }) if (root.TryGetProperty(list, out var items)) foreach (var i in items.EnumerateArray()) foreach (var key in new[] { "label", "hint" }) if (i.TryGetProperty(key, out var t) && t.GetString() is { Length: > 0 } text) texts.Add(text);
            var missing = texts.Where(t => t is not ("CPU" or "Switch" or "PoE" or "SSH") && !english.Contains(t) && !Bastion.Server.Languages.LanguageStore.Known.Contains(t)).ToList();
            Assert.True(missing.Count == 0, Path.GetFileName(file) + ": " + string.Join(" | ", missing));
        }
    }
}
