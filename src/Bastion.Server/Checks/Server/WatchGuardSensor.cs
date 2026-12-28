using System.Globalization;
using Bastion.Sensors;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Snmp;

namespace Bastion.Server.Checks.Server;

/// <summary>WatchGuard Firebox auf einen Blick (ab 0.109.0): Auslastung, Verbindungen, VPN-Tunnel, FireCluster, Lizenz, Signaturen und Version.</summary>
public sealed class WatchGuardSensor(ILogger<WatchGuardSensor> logger) : WalkSensor
{
    public override string Id => "watchguard";
    protected override string Missing => NotOne;
    private const string NotOne = "Das Gerät ist keine WatchGuard Firebox, oder es nennt seine Werte über SNMP nicht.";
    protected override Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
        => Task.FromResult<SensorReading?>(measure.Manual || measure.Last is null ? Readings.Missing("Trage im Check die Adresse der Firebox und den Zugang für SNMP ein.") : null);
    /// <summary>Mehr Tunnel stehen nicht in der Liste, sonst wird sie zu lang zum Speichern.</summary>
    private const int MostTunnels = 100;
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public sealed class State
    {
        /// <summary>Adresse aus dem Check, leer = das Netzwerkgerät selbst.</summary>
        public string Host { get; set; } = "";
        public ConditionSensor.State Restart { get; set; } = new();
        public WatchGuardPeers Peers { get; set; } = new();
        /// <summary>Seriennummer der Firebox, die den FireCluster führt.</summary>
        public string? Leader { get; set; }
        public DateTimeOffset? Switched { get; set; }
    }

    protected override async Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (!WatchGuardFacts.Is(r)) return;
        var (state, at, host) = (measure.Recall<State>(), measure.ReadUtc, measure.Input.Text("address").ToLowerInvariant());
        // Eine andere Adresse ist eine andere Firebox, mit eigenen Gegenstellen.
        if (state.Host != host) state = new() { Host = host };
        if (SnmpFacts.Uptime(r) is { } up) await ConditionSensor.NoteAsync(state.Restart, up, at, target, measure, ct);
        Evaluate(r, at, state, await target.MaintainedAsync(at, ct), measure, found, logger, target.Id);
        measure.Remember(state);
    }

    /// <param name="planned">Das Gerät ist gerade in Wartung.</param>
    internal static void Evaluate(SnmpReading r, DateTimeOffset at, State state, bool planned, ServerMeasure measure, Findings found, ILogger logger, Guid device)
    {
        List<string> list = [CheckParts.Start, "#System"];
        void Row(SensorStatus status, string name, string value, string wrong = "", string hint = "")
            => list.Add(string.Join('\t', new[] { status switch { SensorStatus.Error => "bad", SensorStatus.Warning => "warn", _ => "ok" }, name, value, wrong, hint }.Select(Cell)));

        // ---- System ----
        if (WatchGuardFacts.Version(r) is { } version) Row(SensorStatus.Ok, "Fireware", version.Number, hint: WatchGuardFacts.Model(r) + (version.Build is { } build ? $", Build {build}" : ""));
        var uptime = SnmpFacts.Uptime(r);
        if (uptime is { } up)
        {
            var fresh = ConditionSensor.Fresh(state.Restart, measure);
            Row(fresh ? SensorStatus.Warning : SensorStatus.Ok, "Laufzeit", NetworkDeviceFormat.Duration(up), fresh ? "Gerade neu gestartet" : "");
        }
        if (WatchGuardFacts.Cpu(r) is { } cpu) Value("cpu", "CPU", cpu, $"{Findings.N(cpu, "0")} %", $"CPU {Findings.N(cpu, "0")} %");
        if (SnmpFacts.Memory(r) is { } memory) Value("memory", "Arbeitsspeicher", memory, $"{Findings.N(memory, "0")} %", $"Arbeitsspeicher {Findings.N(memory, "0")} %");
        if (WatchGuardFacts.Connections(r) is { } connections) Value("connections", "Verbindungen", connections, $"{connections:0}", connections == 1 ? "1 Verbindung" : $"{connections:0} Verbindungen");
        void Value(string key, string name, double value, string shown, string text)
        {
            found.Value(key, value, text);
            Row(measure.Rate(key, value), name, shown, measure.Hits(key, value) ? "Über dem Grenzwert" : "");
        }

        // ---- Lizenz und Signaturen ----
        var (licences, signatures) = (WatchGuardFacts.Licences(r, measure.Zone), WatchGuardFacts.Signatures(r, measure.Zone));
        if (licences.Count + signatures.Count > 0) list.Add("#Lizenz und Signaturen");
        foreach (var l in licences)
        {
            var name = licences.Count > 1 ? $"Lizenz {l.Name}" : "Lizenz";
            var over = l.Gone || l.Ends < measure.Now;
            var days = l.Ends is { } ends ? Math.Floor((ends - measure.Now).TotalDays) : 0;
            // Sagt es die Firebox selbst, zählt das Datum nicht.
            if (l.Gone && days > 0) days = 0;
            found.Values["licence"] = Math.Min(days, found.Values.GetValueOrDefault("licence", double.MaxValue));
            var wrong = over ? "Abgelaufen" : days == 0 ? "Läuft heute ab" : days == 1 ? "Läuft morgen ab" : $"Läuft in {days} Tagen ab";
            var rate = measure.Rate("licence", days);
            if (rate != SensorStatus.Ok) found.Bad(SensorStatus.Ok, over ? $"{name} ist abgelaufen" : days == 0 ? $"{name} läuft heute ab" : days == 1 ? $"{name} läuft morgen ab" : $"{name} läuft in {days} Tagen ab");
            Row(rate, l.Name, l.Ends is { } end ? $"gilt bis {Day(end)}" : "abgelaufen", rate != SensorStatus.Ok ? wrong : "", rate != SensorStatus.Ok ? "" : over ? "abgelaufen" : days == 1 ? "noch 1 Tag" : $"noch {days} Tage");
        }
        foreach (var s in signatures)
        {
            // Die Uhr der Firebox darf vorgehen.
            var age = Math.Max(0, Math.Floor((measure.Now - s.At).TotalDays));
            found.Values["signatures"] = Math.Max(age, found.Values.GetValueOrDefault("signatures"));
            var rate = measure.Rate("signatures", age);
            if (rate != SensorStatus.Ok) found.Bad(SensorStatus.Ok, $"{s.Name} ist seit {age} Tagen nicht aktualisiert");
            Row(rate, s.Name, Time(s.At), rate != SensorStatus.Ok ? $"Seit {age} Tagen nicht aktualisiert" : "", $"Version {s.Version}");
        }

        // ---- VPN ----
        var tunnels = WatchGuardFacts.Tunnels(r);
        state.Peers.Note(tunnels, at, logger, device);
        found.Values["tunnels"] = tunnels.Count;
        var lost = measure.Input.On("vpn") ? state.Peers.Lost(tunnels, Split(measure.Input.Text("peers"))) : [];
        if (tunnels.Count + lost.Count > 0) list.Add("#VPN-Tunnel");
        foreach (var (peer, last) in lost)
        {
            found.Bad(SensorStatus.Error, $"VPN-Tunnel zu {peer} ist getrennt");
            Row(SensorStatus.Error, peer, "getrennt", last is { } was ? $"Kein Tunnel mehr seit {Time(was)}" : "Bisher nie verbunden");
        }
        foreach (var t in tunnels.Take(MostTunnels))
        {
            List<string> more = [];
            if (state.Peers.All.TryGetValue(t.Peer, out var known)) more.Add($"seit {Time(known.Since)}");
            if (t.Received + t.Sent > 0) more.AddRange([$"{NetworkDeviceFormat.Bytes(t.Received)} empfangen", $"{NetworkDeviceFormat.Bytes(t.Sent)} gesendet"]);
            Row(SensorStatus.Ok, t.Peer, "verbunden", hint: string.Join(", ", more));
        }
        if (tunnels.Count > MostTunnels) list.Add($"info\tWeitere Tunnel\t{tunnels.Count - MostTunnels}");

        // ---- FireCluster ----
        Members(WatchGuardFacts.Members(r));
        void Members(IReadOnlyList<WatchGuardFacts.MemberFact> members)
        {
            if (members.Count == 0) { (state.Leader, state.Switched) = (null, null); return; }
            list.Add("#FireCluster");
            var (wanted, leader) = (measure.Input.On("cluster"), members.FirstOrDefault(m => m.Leads));
            if (leader?.Id is { } id)
            {
                if (state.Leader is { } before && before != id)
                {
                    // Bei einem Update wechselt der Cluster von selbst.
                    state.Switched = planned ? null : at;
                    logger.LogInformation("WatchGuard {Device}: FireCluster hat auf Mitglied {Number} gewechselt", device, leader.Number);
                }
                state.Leader = id;
            }
            var switched = wanted && state.Switched is { } when && measure.Now - when < TimeSpan.FromHours(1);
            if (switched) found.Bad(SensorStatus.Warning, $"FireCluster hat auf Mitglied {leader?.Number} gewechselt");
            foreach (var m in members)
            {
                var wrong = m.Id is null ? "Das Mitglied fehlt" : m.Health is >= 0 and < 100 ? "Die Firebox ist nicht gesund" : m.Ports is >= 0 and < 100 ? "Ein überwachter Anschluss ist getrennt" : m.Role is 0 or 4 ? "Springt bei einem Ausfall nicht ein" : "";
                var level = !wanted || wrong.Length == 0 ? SensorStatus.Ok : m.Id is null ? SensorStatus.Error : SensorStatus.Warning;
                if (level != SensorStatus.Ok)
                    found.Bad(level, $"FireCluster: Mitglied {m.Number} {(m.Id is null ? "fehlt" : m.Health is < 100 ? "ist nicht gesund" : m.Ports is < 100 ? "meldet einen getrennten Anschluss" : "springt bei einem Ausfall nicht ein")}");
                List<string> more = [];
                if (m.Id is not null) more.Add($"Seriennummer {m.Id}");
                if (m.Health is { } health) more.Add($"Zustand {health}");
                if (m.Ports is { } ports) more.Add($"überwachte Anschlüsse {ports}");
                if (switched && m == leader && level == SensorStatus.Ok) (level, wrong) = (SensorStatus.Warning, $"Hat {Time(state.Switched!.Value)} übernommen");
                Row(level, $"Mitglied {m.Number}", m.Id is null ? "" : m.Does, wrong, string.Join(", ", more));
            }
        }

        if (uptime is { } running) ConditionSensor.Restart(state.Restart, running, measure, found);
        list.Add(CheckParts.End);
        found.Detail = string.Join('\n', list);
        string Time(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, measure.Zone).ToString("dd.MM.yyyy HH:mm", De);
        string Day(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, measure.Zone).ToString("dd.MM.yyyy", De);
    }

    internal static IReadOnlyList<string> Split(string text) => text.Split([',', ';', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    /// <summary>Tabulatoren und Zeilen trennen in der Liste die Spalten, vom Gerät dürfen sie nicht kommen.</summary>
    private static string Cell(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
}
