using System.Text.Json;

namespace Bastion.Sensors.WatchGuard;

/// <summary>
/// WatchGuard Firebox auf einen Blick: Auslastung, Durchsatz, Richtlinien, VPN-Tunnel, FireCluster, DHCP, Lizenz, Signaturen, Version und Meldungen, die sie selbst schickt.
/// Seit der 0.110.0 ein eigenes Paket, das der Server lädt.
/// </summary>
public sealed class WatchGuardSensor : ISnmpSensor
{
    private const string NotOne = "Das Gerät ist keine WatchGuard Firebox, oder es nennt seine Werte über SNMP nicht.";
    /// <summary>Mehr stehen nicht in der Liste, sonst wird sie zu lang zum Speichern.</summary>
    private const int MostTunnels = 70, MostPolicies = 25, MostAlarms = 15;
    /// <summary>Hier landet alles aus dem Internet, wofür es keine Regel gibt.</summary>
    private const string Unhandled = "Unhandled External Packet";
    /// <summary>sysUpTime springt nach 497 Tagen von selbst auf 0.</summary>
    private const long Wraps = 42_900_000;

    public sealed class RestartState { public long? Uptime { get; set; } public DateTimeOffset? Restarted { get; set; } }
    /// <summary>Was sich der Check merkt. Die Namen der Felder bleiben, sonst wäre nach einem Update alles vergessen.</summary>
    public sealed class State
    {
        /// <summary>Adresse aus dem Check, leer = das Netzwerkgerät selbst.</summary>
        public string Host { get; set; } = "";
        public RestartState Restart { get; set; } = new();
        public WatchGuardPeers Peers { get; set; } = new();
        /// <summary>Seriennummer der Firebox, die den FireCluster führt.</summary>
        public string? Leader { get; set; }
        public DateTimeOffset? Switched { get; set; }
        public Meter Meter { get; set; } = new();
        public WatchGuardAlarms Alarms { get; set; } = new();
    }

    public async Task<SnmpSensorResult> EvaluateAsync(SnmpSensorInput input, CancellationToken ct)
    {
        var r = input.Values;
        if (!WatchGuardFacts.Is(r)) return new() { Reading = new(NotOne, new Dictionary<string, double>(), SensorStatus.NotAvailable) };
        var (state, log, host) = (Recall(input.Memory), new List<string>(), input.Settings.Text("address").ToLowerInvariant());
        // Eine andere Adresse ist eine andere Firebox, mit eigenen Gegenstellen.
        if (state.Host != host) state = new() { Host = host };
        var uptime = r.Number("1.3.6.1.2.1.25.1.1.0") is > 0 and var ticks ? (long)(ticks / 100) : (long?)null;
        if (uptime is { } up)
        {
            if (state.Restart.Uptime is { } was && up < was && was < Wraps)
            {
                var then = input.ReadUtc.AddSeconds(-up);
                // Ein Neustart im Wartungsfenster war geplant. Eine Minute Spielraum, denn die Zeiten sind gerundet.
                state.Restart.Restarted = await input.Maintained(then) || await input.Maintained(then.AddMinutes(-1)) ? null : then;
            }
            state.Restart.Uptime = up;
        }
        var reading = Evaluate(input, state, uptime, await input.Maintained(input.ReadUtc), log.Add);
        return new() { Reading = reading, Memory = JsonSerializer.Serialize(state), Log = log };
    }

    private static State Recall(string? memory)
    {
        try { return memory is null ? new() : JsonSerializer.Deserialize<State>(memory) ?? new(); }
        catch (JsonException) { return new(); }
    }

    /// <param name="planned">Das Gerät ist gerade in Wartung.</param>
    private static SensorReading Evaluate(SnmpSensorInput input, State state, long? uptime, bool planned, Action<string> log)
    {
        var (r, settings, at, now) = (input.Values, input.Settings, input.ReadUtc, input.NowUtc);
        var report = new Report(input);
        var (policies, keys, traffic) = (WatchGuardMore.Policies(r), WatchGuardMore.Keys(r), WatchGuardMore.Traffic(r));
        var meter = state.Meter;
        List<Meter.Counter> counters = [];
        if (traffic is ({ } received, { } sent)) counters.AddRange([new("in", "in", received), new("out", "out", sent)]);
        foreach (var p in policies) counters.AddRange([new("p/" + p.Name, "p/" + p.Name, p.Bytes), new("d/" + p.Name, "d/" + p.Name, p.Discarded, Hourly: true)]);
        foreach (var k in keys)
        {
            var (key, born) = ($"{k.Peer}|{k.Start}|", WatchGuardFacts.Clock(k.Start));
            counters.AddRange([new(key + "i", "vi/" + k.Peer, k.Received, Born: born), new(key + "o", "vo/" + k.Peer, k.Sent, Born: born), new(key + "e", "ve/" + k.Peer, k.Errors, Hourly: true, born)]);
        }
        meter.Read(counters, at, input.Zone);
        double? Sum(string prefix) => meter.PerSecond.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(p => (double?)p.Value).DefaultIfEmpty(null).Sum();
        var today = meter.From is { } from && report.Local(from).TimeOfDay > TimeSpan.FromMinutes(30) ? $"seit {report.Local(from):HH:mm} Uhr" : "heute";
        string Today(string name) => $"{today} {Report.Bytes(meter.Today.GetValueOrDefault(name))}";

        // Diese drei stehen in der Meldung, wenn nichts anderes anliegt.
        List<Action> system = [];
        void Load(string key, string name, double value, string shown, string text)
        {
            var rate = report.Value(key, value, text);
            system.Add(() => report.Row(rate, name, shown, rate != SensorStatus.Ok ? "Über dem Grenzwert" : ""));
        }
        if (Cpu(r) is { } cpu) Load("cpu", "CPU", cpu, $"{Report.N(cpu, "0")} %", $"CPU {Report.N(cpu, "0")} %");
        if (Memory(r) is { } memory) Load("memory", "Arbeitsspeicher", memory, $"{Report.N(memory, "0")} %", $"Arbeitsspeicher {Report.N(memory, "0")} %");
        if (WatchGuardFacts.Connections(r) is { } connections) Load("connections", "Verbindungen", connections, $"{connections:0}", connections == 1 ? "1 Verbindung" : $"{connections:0} Verbindungen");

        // ---- Meldungen der Firebox ----
        var wanted = settings.Text("traps") switch { "error" => 2, "warning" => 3, "all" => 4, _ => 0 };
        if (wanted > 0)
        {
            var hours = settings.Number("trapHours", 24);
            state.Alarms.Note(input.Traps, log);
            state.Alarms.Forget(now.AddHours(-hours));
            report.Group("Meldungen der Firebox");
            if (input.TrapProblem is { } problem) report.Skip("Empfang", problem);
            foreach (var a in state.Alarms.All.Take(MostAlarms))
            {
                var name = a.Text.Length > 0 ? $"{a.Name}, {a.Text}" : a.Name;
                var level = a.Level == 1 ? SensorStatus.Error : SensorStatus.Warning;
                List<string> more = [a.Level switch { 1 => "Stufe kritisch", 2 => "Stufe Fehler", 3 => "Stufe Warnung", _ => "Stufe normal" }];
                if (a.Count > 1) more.Add($"{a.Count} mal");
                if (a.Level > wanted) { report.Info(report.Time(a.At), a.Name, string.Join(Report.Joint, more.Prepend(a.Text).Where(t => t.Length > 0))); continue; }
                report.Bad(level, $"Meldung der Firebox: {name}");
                report.Row(level, report.Time(a.At), a.Name, a.Text, string.Join(Report.Joint, more));
            }
            if (state.Alarms.All.Count > MostAlarms) report.Info("Weitere Meldungen", $"{state.Alarms.All.Count - MostAlarms}");
            if (state.Alarms.All.Count == 0 && input.TrapProblem is null) report.Info("Keine Meldungen", hours == 1 ? "in der letzten Stunde" : $"in den letzten {hours:0} Stunden");
        }

        // ---- Durchsatz ----
        if (traffic is ({ }, { }))
        {
            report.Group("Durchsatz");
            foreach (var (key, name) in new[] { ("in", "Empfangen"), ("out", "Gesendet") })
                if (meter.Rate(key) is { } speed)
                {
                    var rate = report.Value(key, speed * 8 / 1e6, $"{name} {Report.Speed(speed)}");
                    report.Row(rate, name, Report.Speed(speed), rate != SensorStatus.Ok ? "Über dem Grenzwert" : "", Today(key));
                }
                else report.Info(name, "ab der nächsten Messung");
        }

        // ---- Richtlinien ----
        if (policies.Count > 0)
        {
            report.Group("Richtlinien");
            if (meter.Ready)
            {
                var dropped = policies.Sum(p => meter.LastHour("d/" + p.Name));
                var rate = report.Value("dropped", dropped, $"{dropped:0} verworfene Pakete je Stunde", 0);
                if (rate != SensorStatus.Ok) report.Row(rate, "Verworfene Pakete", $"{dropped:0} je Stunde", "Über dem Grenzwert");
            }
            bool Used(WatchGuardMore.PolicyFact p) => p.Active > 0 || meter.Rate("p/" + p.Name) > 0 || meter.Today.GetValueOrDefault("p/" + p.Name) > 0;
            var busy = policies.Where(p => p.Name != Unhandled && Used(p)).OrderByDescending(p => meter.Rate("p/" + p.Name)).ThenByDescending(p => p.Active).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var p in busy.Take(MostPolicies))
            {
                List<string> more = [p.Active == 1 ? "1 Verbindung" : $"{p.Active:0} Verbindungen"];
                if (meter.Ready)
                {
                    more.Add(Today("p/" + p.Name));
                    var dropped = meter.Today.GetValueOrDefault("d/" + p.Name);
                    more.Add(dropped < 1 ? "nichts verworfen" : dropped < 2 ? "1 Paket verworfen" : $"{dropped:0} Pakete verworfen");
                }
                report.Row(SensorStatus.Ok, p.Name, meter.Rate("p/" + p.Name) is { } speed ? Report.Speed(speed) : "", hint: string.Join(Report.Joint, more));
            }
            if (policies.Any(p => p.Name == Unhandled) && meter.Ready)
                report.Info(Unhandled, $"{meter.LastHour("d/" + Unhandled):0} je Stunde verworfen", "Das ist bei dieser Richtlinie normal. Hier landet, wofür es keine Regel gibt.");
            if (busy.Count > MostPolicies) report.Info("Weitere Richtlinien", $"{busy.Count - MostPolicies}");
            if (policies.Count(p => p.Name != Unhandled) - busy.Count is > 0 and var quiet) report.Info(quiet == 1 ? "1 weitere Richtlinie" : $"{quiet} weitere Richtlinien", "kein Verkehr");
        }

        // ---- VPN ----
        var tunnels = WatchGuardFacts.Tunnels(r);
        state.Peers.Note(tunnels, at, log);
        report.Values["tunnels"] = tunnels.Count;
        var lost = settings.On("vpn") ? state.Peers.Lost(tunnels, Split(settings.Text("peers"))) : [];
        if (tunnels.Count + lost.Count > 0) report.Group("VPN-Tunnel");
        foreach (var (peer, last) in lost)
        {
            report.Bad(SensorStatus.Error, $"VPN-Tunnel zu {peer} ist getrennt");
            report.Row(SensorStatus.Error, peer, "getrennt", last is { } was ? $"Kein Tunnel mehr seit {report.Time(was)}" : "Bisher nie verbunden");
        }
        var failing = SensorStatus.Ok;
        if (tunnels.Count > 0 && meter.Ready)
        {
            foreach (var (key, prefix, name) in new[] { ("vpnIn", "vi/", "VPN empfangen"), ("vpnOut", "vo/", "VPN gesendet") })
                if (Sum(prefix) is { } speed) report.Value(key, speed * 8 / 1e6, $"{name} {Report.Speed(speed)}");
            var errors = tunnels.Sum(t => meter.LastHour("ve/" + t.Peer));
            failing = report.Value("vpnErrors", errors, $"{errors:0} VPN-Fehler je Stunde", 0);
        }
        foreach (var t in tunnels.OrderByDescending(t => failing != SensorStatus.Ok ? meter.LastHour("ve/" + t.Peer) : 0).Take(MostTunnels))
        {
            List<string> more = [];
            if (state.Peers.All.TryGetValue(t.Peer, out var known)) more.Add($"seit {report.Time(known.Since)}");
            if (t.Received + t.Sent > 0) more.AddRange([$"{Report.Bytes(t.Received)} empfangen", $"{Report.Bytes(t.Sent)} gesendet"]);
            var errors = meter.LastHour("ve/" + t.Peer);
            var wrong = errors >= 1 && failing != SensorStatus.Ok;
            if (meter.Ready && !wrong) more.Add(errors < 1 ? "keine Fehler" : Errors(errors));
            report.Row(wrong ? failing : SensorStatus.Ok, t.Peer, meter.Rate("vi/" + t.Peer) + meter.Rate("vo/" + t.Peer) is { } speed ? Report.Speed(speed) : "verbunden", wrong ? Errors(errors) : "", string.Join(Report.Joint, more));
        }
        if (tunnels.Count > MostTunnels) report.Info("Weitere Tunnel", $"{tunnels.Count - MostTunnels}");
        static string Errors(double n) => n < 2 ? "1 Fehler je Stunde" : $"{n:0} Fehler je Stunde";

        // ---- DHCP und PPPoE ----
        var (dhcp, dial) = (WatchGuardMore.Addresses(r), WatchGuardMore.Dial(r));
        if (dhcp is not null || dial is not null) report.Group("DHCP und PPPoE");
        if (dhcp?.Relay is { } relay) report.Row(SensorStatus.Ok, "DHCP", "leitet weiter", hint: relay);
        else if (dhcp is not null)
        {
            List<string> more = [];
            if (dhcp.Size > 0) more.Add($"{dhcp.From} bis {dhcp.To}");
            if (dhcp.Lease > 0) more.Add($"gilt {Report.Duration(dhcp.Lease)}");
            var rate = SensorStatus.Ok;
            // Mehr vergeben als vorhanden heißt: Der Bereich ist nicht der einzige.
            var known = dhcp.Size > 0 && dhcp.Used <= dhcp.Size;
            if (known) rate = report.Value("dhcp", 100.0 * dhcp.Used / dhcp.Size, $"DHCP: {dhcp.Used} von {dhcp.Size} Adressen vergeben", 0);
            report.Row(rate, "DHCP-Server", known ? $"{dhcp.Used} von {dhcp.Size} vergeben" : $"{dhcp.Used} vergeben", rate != SensorStatus.Ok ? "Über dem Grenzwert" : "", string.Join(Report.Joint, more));
        }
        if (dial is { Ip: { } own }) report.Row(SensorStatus.Ok, "PPPoE", "verbunden", hint: string.Join(Report.Joint, dial.Seconds > 0 ? [own, $"Dauer {Report.Duration(dial.Seconds)}"] : new[] { own }));
        else if (dial is not null)
        {
            var level = settings.On("pppoe") ? SensorStatus.Error : SensorStatus.Ok;
            if (level != SensorStatus.Ok) report.Bad(level, "PPPoE ist getrennt");
            report.Row(level, "PPPoE", dial.Trying ? "wird aufgebaut" : "getrennt", level != SensorStatus.Ok ? "Keine Verbindung zum Anbieter" : "");
        }

        Cluster(input, state, WatchGuardFacts.Members(r), planned, report, log);

        // ---- System ----
        report.Group("System");
        if (WatchGuardFacts.Version(r) is { } version) report.Row(SensorStatus.Ok, "Fireware", version.Number, hint: WatchGuardFacts.Model(r) + (version.Build is { } build ? $", Build {build}" : ""));
        if (uptime is { } up)
        {
            // Die Meldung bleibt eine Stunde stehen, sonst sähe sie niemand.
            var fresh = settings.On("restart") && state.Restart.Restarted is { } since && now - since < TimeSpan.FromHours(1);
            report.Row(fresh ? SensorStatus.Warning : SensorStatus.Ok, "Laufzeit", Report.Duration(up), fresh ? "Gerade neu gestartet" : "");
            report.Values["uptime"] = Math.Round(up / 86400.0, 2);
            if (fresh) report.Bad(SensorStatus.Warning, $"Vor {Report.Duration((now - state.Restart.Restarted!.Value).TotalSeconds)} neu gestartet");
            else report.Good($"Betriebszeit {Report.Duration(up)}");
        }
        foreach (var row in system) row();

        Licences(input, report);
        return report.Reading();
    }

    private static void Cluster(SnmpSensorInput input, State state, IReadOnlyList<WatchGuardFacts.MemberFact> members, bool planned, Report report, Action<string> log)
    {
        if (members.Count == 0) { (state.Leader, state.Switched) = (null, null); return; }
        report.Group("FireCluster");
        var (wanted, leader) = (input.Settings.On("cluster"), members.FirstOrDefault(m => m.Leads));
        if (leader?.Id is { } id)
        {
            if (state.Leader is { } before && before != id)
            {
                // Bei einem Update wechselt der Cluster von selbst.
                state.Switched = planned ? null : input.ReadUtc;
                log($"FireCluster hat auf Mitglied {leader.Number} gewechselt");
            }
            state.Leader = id;
        }
        var switched = wanted && state.Switched is { } when && input.NowUtc - when < TimeSpan.FromHours(1);
        if (switched) report.Bad(SensorStatus.Warning, $"FireCluster hat auf Mitglied {leader?.Number} gewechselt");
        foreach (var m in members)
        {
            var wrong = m.Id is null ? "Das Mitglied fehlt" : m.Health is >= 0 and < 100 ? "Die Firebox ist nicht gesund" : m.Ports is >= 0 and < 100 ? "Ein überwachter Anschluss ist getrennt" : m.Role is 0 or 4 ? "Springt bei einem Ausfall nicht ein" : "";
            var level = !wanted || wrong.Length == 0 ? SensorStatus.Ok : m.Id is null ? SensorStatus.Error : SensorStatus.Warning;
            if (level != SensorStatus.Ok)
                report.Bad(level, $"FireCluster: Mitglied {m.Number} {(m.Id is null ? "fehlt" : m.Health is < 100 ? "ist nicht gesund" : m.Ports is < 100 ? "meldet einen getrennten Anschluss" : "springt bei einem Ausfall nicht ein")}");
            List<string> more = [];
            if (m.Id is not null) more.Add($"Seriennummer {m.Id}");
            if (m.Health is { } health) more.Add($"Zustand {health}");
            if (m.Ports is { } ports) more.Add($"überwachte Anschlüsse {ports}");
            if (switched && m == leader && level == SensorStatus.Ok) (level, wrong) = (SensorStatus.Warning, $"Hat {report.Time(state.Switched!.Value)} übernommen");
            report.Row(level, $"Mitglied {m.Number}", m.Id is null ? "" : m.Does, wrong, string.Join(", ", more));
        }
    }

    private static void Licences(SnmpSensorInput input, Report report)
    {
        var r = input.Values;
        var (licences, signatures) = (WatchGuardFacts.Licences(r, input.Zone), WatchGuardFacts.Signatures(r, input.Zone));
        if (licences.Count + signatures.Count > 0) report.Group("Lizenz und Signaturen");
        foreach (var l in licences)
        {
            var name = licences.Count > 1 ? $"Lizenz {l.Name}" : "Lizenz";
            var over = l.Gone || l.Ends < input.NowUtc;
            var days = l.Ends is { } ends ? Math.Floor((ends - input.NowUtc).TotalDays) : 0;
            // Sagt es die Firebox selbst, zählt das Datum nicht.
            if (l.Gone && days > 0) days = 0;
            report.Values["licence"] = Math.Min(days, report.Values.GetValueOrDefault("licence", double.MaxValue));
            var wrong = over ? "Abgelaufen" : days == 0 ? "Läuft heute ab" : days == 1 ? "Läuft morgen ab" : $"Läuft in {days} Tagen ab";
            var rate = input.Rate("licence", days);
            if (rate != SensorStatus.Ok) report.Bad(SensorStatus.Ok, over ? $"{name} ist abgelaufen" : days == 0 ? $"{name} läuft heute ab" : days == 1 ? $"{name} läuft morgen ab" : $"{name} läuft in {days} Tagen ab");
            report.Row(rate, l.Name, l.Ends is { } end ? $"gilt bis {report.Day(end)}" : "abgelaufen", rate != SensorStatus.Ok ? wrong : "", rate != SensorStatus.Ok ? "" : over ? "abgelaufen" : days == 1 ? "noch 1 Tag" : $"noch {days} Tage");
        }
        foreach (var s in signatures)
        {
            // Die Uhr der Firebox darf vorgehen.
            var age = Math.Max(0, Math.Floor((input.NowUtc - s.At).TotalDays));
            report.Values["signatures"] = Math.Max(age, report.Values.GetValueOrDefault("signatures"));
            var rate = input.Rate("signatures", age);
            if (rate != SensorStatus.Ok) report.Bad(SensorStatus.Ok, $"{s.Name} ist seit {age} Tagen nicht aktualisiert");
            report.Row(rate, s.Name, report.Time(s.At), rate != SensorStatus.Ok ? $"Seit {age} Tagen nicht aktualisiert" : "", $"Version {s.Version}");
        }
    }

    private static double? Cpu(ISnmpValues r) => WatchGuardFacts.Cpu(r) ?? (r.NumbersOf("1.3.6.1.2.1.25.3.3.1.2") is { Count: > 0 } cores && cores.Values.Average() is >= 0 and <= 100 and var load ? load : null);

    /// <summary>Belegter Arbeitsspeicher in Prozent. Zwischenspeicher zählt nicht als belegt.</summary>
    private static double? Memory(ISnmpValues r)
    {
        const string memory = "1.3.6.1.4.1.2021.4.";
        if (r.Number(memory + "5.0") is not (> 0 and var total) || r.Number(memory + "6.0") is not { } free) return null;
        return 100 * (1 - (free + (r.Number(memory + "14.0") ?? 0) + (r.Number(memory + "15.0") ?? 0)) / total) is >= 0 and <= 100 and var used ? used : null;
    }

    private static IReadOnlyList<string> Split(string text) => text.Split([',', ';', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
