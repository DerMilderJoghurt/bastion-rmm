using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Bastion.Sensors;
using Bastion.Server.Discovery;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks.Server;

/// <summary>Sammelt die Meldungen einer Messung. Der schlimmste Zustand gilt.</summary>
public sealed class Findings(ServerMeasure measure)
{
    private readonly List<(SensorStatus Level, string Text)> _bad = [];
    private readonly List<string> _good = [];
    public Dictionary<string, double> Values { get; } = [];
    public bool Any => Whole is { Status: not SensorStatus.NotAvailable } || _good.Count + _bad.Count > 0;
    /// <summary>Fertiges Ergebnis eines Sensors aus einem Paket. Dann zählt nur das.</summary>
    public SensorReading? Whole { get; set; }
    /// <summary>Längerer Text, der erst im Check selbst steht.</summary>
    public string? Detail { get; set; }

    public void Bad(SensorStatus level, string text) => _bad.Add((level, text));
    public void Good(string text) => _good.Add(text);
    /// <summary>Ein Messwert mit Grenzwert. Überschreitet er ihn, steht er vorne.</summary>
    public void Value(string key, double value, string text, int decimals = 1)
    {
        Values[key] = Math.Round(value, decimals);
        if (measure.Hits(key, value)) _bad.Add((SensorStatus.Ok, text)); else _good.Add(text);
    }
    public SensorReading Reading(string missing) => Whole ?? (_bad.Count > 0 ? new(Readings.Join([.. _bad.OrderByDescending(b => b.Level).Select(b => b.Text)]), Values, _bad.Max(b => b.Level))
        : _good.Count > 0 ? new(Readings.Join([.. _good.Take(3)]), Values) : Readings.Missing(missing)) with { Detail = Detail };
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    public static string N(double value, string format = "0.#") => value.ToString(format, De);
}

/// <summary>
/// Sensoren, die die gespeicherten SNMP-Werte auswerten. Ist der letzte Stand älter als der Abstand des Checks, liest Bastion das Gerät neu, sehr große Geräte nur so oft
/// wie unter „Automatisch aktualisieren“ eingestellt.
/// </summary>
public abstract class WalkSensor : IServerSensor
{
    private const int Large = 20_000;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _asked = new();
    public abstract string Id { get; }
    protected abstract string Missing { get; }
    /// <summary>Kommt auch mit dem aus, was SSH liefert.</summary>
    protected virtual bool OverSsh => false;

    public virtual async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (measure.Input.Text(Address) is { Length: > 0 } host && !IsSelf(host, target.Device?.Host, measure.Input)) return await RemoteAsync(host, target, measure, ct);
        if (!target.Network)
        {
            if (!measure.Manual && target.DataUtc is { } at && measure.Last >= at) return null;
            return await AgentAsync(target, measure, ct);
        }
        // Ein MikroTik verrät über REST und SSH mehr als über SNMP.
        if (await target.RouterAsync(ct) is { } router && (measure.Manual || !(measure.Last >= target.RouterUtc)))
        {
            var own = new Findings(measure);
            if (await RouterAsync(router, target, measure, own, ct)) return own.Reading(Missing);
        }
        var walk = await target.Db.SnmpWalks.Where(w => w.DeviceId == target.Id).Select(w => new { w.AtUtc, w.Count }).FirstOrDefaultAsync(ct);
        if (target.Device is { Snmp: true, Online: not false } && (walk is null || walk.Count < Large && measure.Last >= walk.AtUtc))
            if (!_asked.TryGetValue(target.Id, out var asked) || measure.Now - asked > TimeSpan.FromMinutes(measure.Urgent ? 0.5 : 4.5))
            {
                _asked[target.Id] = measure.Now;
                target.Services.GetRequiredService<SnmpWalks>().Want(target.Id);
            }
        var overSsh = OverSsh && target.Device is { Ssh: true } or { Rest: true };
        // Hat das Gerät beides, zählt der neuere Stand.
        if (!measure.Manual && walk is not null && measure.Last >= walk.AtUtc && !(overSsh && target.DataUtc > measure.Last)) return null;
        var reading = await target.WalkAsync(ct);
        if (reading is null && await WithoutWalkAsync(target, measure, ct) is { } other) return other;
        if (reading is null && overSsh && target.Data?.Ssh is not null) return measure.Manual || !(measure.Last >= target.DataUtc) ? await SshAsync(target, measure, ct) : null;
        if (reading is null) return measure.Manual || measure.Last is null ? Readings.Missing(target.Device?.Snmp != true && target.RouterUtc is not null ? Missing : target.Device?.Snmp == true ? "Die SNMP-Werte des Geräts werden gerade zum ersten Mal gelesen."
            : overSsh ? "Über SSH wurde noch nichts gelesen." : OverSsh ? "Dafür muss SNMP oder SSH am Gerät eingeschaltet sein." : "Dafür muss SNMP am Gerät eingeschaltet sein.") : null;
        var found = new Findings(measure);
        if (walk is not null) measure.ReadUtc = walk.AtUtc;
        await EvaluateAsync(reading, target, measure, found, ct);
        return found.Reading(Missing);
    }

    /// <summary>Feld eines Sensors, der auch Geräte liest, die nicht als Netzwerkgerät angelegt sind (ab 0.109.0). Dazu gehören die Felder aus <see cref="Access"/>.</summary>
    private const string Address = "address";

    /// <summary>Steht im Check nur die Adresse des Netzwerkgeräts und kein Zugang, gilt der Zugang, der am Netzwerkgerät eingetragen ist.</summary>
    internal static bool IsSelf(string address, string? own, SensorInput input) => own is not null && address.Equals(own, StringComparison.OrdinalIgnoreCase) && Access(input) is null;

    /// <summary>Adresse und Zugangsdaten stehen im Check. Gelesen wird über das Gerät selbst, bei einem Netzwerkgerät über das, das es überwacht.</summary>
    private async Task<SensorReading?> RemoteAsync(string host, ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if ((target.Agent ?? target.Device?.Monitor) is not { } agent) return measure.Manual || measure.Last is null ? Readings.Missing("Es ist kein Gerät ausgewählt, das dieses hier überwacht.") : null;
        if (Access(measure.Input) is not { } access) return Readings.Unclear(measure.Input.Text("snmp") == SnmpOptions.V3 ? "Für SNMP v3 fehlt der Benutzer." : "Für SNMP fehlt die Community.");
        var remotes = target.Services.GetRequiredService<SnmpRemotes>();
        var answer = measure.Manual ? await remotes.ReadAsync(agent, host, access, ct) : remotes.Take(measure.Check, agent, target.Id, host, access);
        if (answer is null) return measure.Manual ? Readings.Unclear("Das Gerät, das misst, liest gerade schon andere aus. Bitte gleich noch einmal versuchen.") : null;
        if (answer.Reading is null) return Readings.Unclear(answer.Error ?? "Das Gerät liefert keine Werte.");
        var found = new Findings(measure);
        measure.ReadUtc = answer.AtUtc;
        await EvaluateAsync(answer.Reading, target, measure, found, ct);
        // Bricht das Lesen ab, fehlt vielleicht genau das, worum es geht.
        return found.Any || answer.Error is null ? found.Reading(Missing) : Readings.Unclear(answer.Error);
    }

    /// <summary>Zugang aus den Feldern snmp, port, community, user, auth, password, cipher und privacy. null = es fehlt etwas.</summary>
    internal static SnmpAccess? Access(SensorInput input)
    {
        var port = (int)input.Number("port", 0) is > 0 and <= 65535 and var own ? own : SnmpOptions.DefaultPort;
        if (input.Text("snmp") is not SnmpOptions.V3 and var version) return input.Text("community") is { Length: > 0 } community ? new(version == SnmpOptions.V1 ? version : SnmpOptions.V2, port, community) : null;
        if (input.Text("user") is not { Length: > 0 } user) return null;
        var (password, privacy) = (input.Text("password"), input.Text("privacy"));
        var level = password.Length == 0 ? SnmpOptions.NoAuth : privacy.Length == 0 ? SnmpOptions.AuthOnly : SnmpOptions.AuthPriv;
        return new(SnmpOptions.V3, port, null, user, level, level == SnmpOptions.NoAuth ? null : input.Text("auth"), level == SnmpOptions.NoAuth ? null : password, level == SnmpOptions.AuthPriv ? input.Text("cipher") : null, level == SnmpOptions.AuthPriv ? privacy : null);
    }

    protected abstract Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct);
    /// <summary>Dasselbe für einen MikroTik. false = darüber sagt sein Stand nichts, dann zählen die SNMP-Werte.</summary>
    protected virtual Task<bool> RouterAsync(MikroTikState router, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct) => Task.FromResult(false);
    protected virtual Task<SensorReading?> WithoutWalkAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct) => Task.FromResult<SensorReading?>(null);
    /// <summary>Dasselbe für ein Gerät, das Bastion über SSH liest. Seine Werte haben dieselbe Form wie die eines Geräts mit Agent.</summary>
    protected virtual Task<SensorReading?> SshAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct) => AgentAsync(target, measure, ct);
    /// <summary>Dasselbe für ein Gerät mit Agent.</summary>
    protected virtual async Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        await Task.CompletedTask;
        return measure.Manual || measure.Last is null ? Readings.Missing(Missing) : null;
    }
}

/// <summary>Zustand eines Geräts: Neustart, CPU, Arbeitsspeicher, Temperatur, Lüfter und Netzteile.</summary>
public sealed class ConditionSensor : WalkSensor
{
    public override string Id => "condition";
    protected override string Missing => "Das Gerät nennt weder Laufzeit noch Auslastung oder Temperatur.";
    protected override bool OverSsh => true;
    /// <summary>sysUpTime springt nach 497 Tagen von selbst auf 0.</summary>
    private const long Wraps = 42_900_000;

    public sealed class State { public long? Uptime { get; set; } public DateTimeOffset? Restarted { get; set; } }

    protected override async Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        // Die Laufzeit in den Systemangaben zählt oft erst ab dem Start von SNMP. Nennt das Gerät seine eigene, gilt die.
        if (SnmpFacts.Uptime(r) is { } running) await RestartAsync(running, measure.ReadUtc, target, measure, found, ct);
        else await RestartAsync(target.Data?.System?.UptimeSeconds ?? target.Data?.Tr064?.UptimeSeconds, target.DataUtc, target, measure, found, ct);
        var load = target.Data?.Load;
        Load(load?.Cpu ?? SnmpFacts.Cpu(r), Memory(load) ?? SnmpFacts.Memory(r), load?.Temperature is { } own ? ("Gerät", own) : SnmpFacts.Temperatures(r) is { Count: > 0 } all ? all.MaxBy(t => t.Value) : null, found);
        Parts(load?.Parts?.Where(p => p.Kind is "fan" or "power").ToList() is { Count: > 0 } parts ? parts : SnmpFacts.Parts(r), found);
    }

    protected override async Task<SensorReading?> WithoutWalkAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Data?.Tr064?.UptimeSeconds is not { } uptime || !measure.Manual && measure.Last >= target.DataUtc) return null;
        var found = new Findings(measure);
        await RestartAsync(uptime, target.DataUtc, target, measure, found, ct);
        return found.Reading(Missing);
    }

    protected override async Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Data is null) return await base.AgentAsync(target, measure, ct);
        var found = new Findings(measure);
        await RestartAsync(target.Data.System?.UptimeSeconds, target.DataUtc, target, measure, found, ct);
        if (target.Data.Load is { } load)
        {
            Load(load.Cpu, Memory(load), load.Temperature is { } t ? ("Gerät", t) : null, found);
            Parts(load.Parts?.Where(p => p.Kind is "fan" or "power") ?? [], found);
        }
        return found.Reading(Missing);
    }

    private static double? Memory(DeviceLoadDto? load) => load is { MemoryTotal: > 0, MemoryUsed: { } used } ? 100.0 * used / load.MemoryTotal : null;

    internal static async Task RestartAsync(long? uptime, DateTimeOffset? at, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (uptime is not { } up) return;
        var state = measure.Recall<State>();
        await NoteAsync(state, up, at, target, measure, ct);
        measure.Remember(state);
        Restart(state, up, measure, found);
    }

    /// <summary>Merkt sich die Betriebszeit und ob das Gerät seit dem letzten Mal neu gestartet ist.</summary>
    internal static async Task NoteAsync(State state, long up, DateTimeOffset? at, ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (state.Uptime is { } was && up < was && was < Wraps)
        {
            var then = (at ?? measure.Now).AddSeconds(-up);
            // Ein Neustart im Wartungsfenster war geplant. Eine Minute Spielraum, denn die Zeiten sind gerundet.
            state.Restarted = await target.MaintainedAsync(then, ct) || await target.MaintainedAsync(then.AddMinutes(-1), ct) ? null : then;
        }
        state.Uptime = up;
    }

    /// <summary>Die Meldung bleibt eine Stunde stehen, sonst sähe sie niemand.</summary>
    internal static bool Fresh(State state, ServerMeasure measure) => measure.Input.On("restart") && state.Restarted is { } since && measure.Now - since < TimeSpan.FromHours(1);

    internal static void Restart(State state, long up, ServerMeasure measure, Findings found)
    {
        found.Values["uptime"] = Math.Round(up / 86400.0, 2);
        if (Fresh(state, measure)) found.Bad(SensorStatus.Warning, $"Vor {NetworkDeviceFormat.Duration((long)(measure.Now - state.Restarted!.Value).TotalSeconds)} neu gestartet");
        else found.Good($"Betriebszeit {NetworkDeviceFormat.Duration(up)}");
    }

    private static void Load(double? cpu, double? memory, (string Name, double Value)? hottest, Findings found)
    {
        if (cpu is { } c) found.Value("cpu", c, $"CPU {Findings.N(c, "0")} %");
        if (memory is { } m) found.Value("memory", m, $"Arbeitsspeicher {Findings.N(m, "0")} %");
        if (hottest is { } t) found.Value("temperature", t.Value, t.Name == "Gerät" ? $"{Findings.N(t.Value)} °C" : $"{Findings.N(t.Value)} °C ({t.Name})");
    }

    internal static void Parts(IEnumerable<DevicePartDto> parts, Findings found)
    {
        foreach (var p in parts.Where(p => p.Level != "ok")) found.Bad(p.Level == "bad" ? SensorStatus.Error : SensorStatus.Warning, $"{p.Name}: {p.State}");
    }
}

/// <summary>NAS und Server: Festplatten, Speicherverbund, Temperatur der Platten und freier Platz mit Prognose.</summary>
public sealed class StorageSensor : WalkSensor
{
    public override string Id => "storage";
    protected override string Missing => "Das Gerät nennt weder Festplatten noch Speicherplatz.";
    protected override bool OverSsh => true;

    public sealed class State
    {
        /// <summary>Je Laufwerk ein Wert am Tag: Tag und belegte Bytes. Daraus entsteht die Prognose.</summary>
        public Dictionary<string, List<long[]>> Used { get; set; } = [];
    }

    protected override Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        var load = target.Data?.Load;
        Evaluate(load?.Volumes is { Count: > 0 } own ? own : SnmpFacts.Volumes(r), Disks(load) is { Count: > 0 } disks ? disks : SnmpFacts.Disks(r), measure, found);
        return Task.CompletedTask;
    }

    protected override Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Data?.Load is not { } load) return base.AgentAsync(target, measure, ct);
        var found = new Findings(measure);
        Evaluate(load.Volumes ?? [], Disks(load), measure, found);
        return Task.FromResult<SensorReading?>(found.Reading(Missing));
    }

    private static List<DevicePartDto> Disks(DeviceLoadDto? load) => [.. (load?.Parts ?? []).Where(p => p.Kind is "raid" or "disk")];

    private static void Evaluate(IReadOnlyList<VolumeDto> volumes, IReadOnlyList<DevicePartDto> disks, ServerMeasure measure, Findings found)
    {
        ConditionSensor.Parts(disks, found);
        found.Values["broken"] = disks.Count(d => d.Level == "bad");
        var skip = measure.Input.Text("skip").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        // Kleine Laufwerke wie /boot sind immer fast voll.
        var list = volumes.Where(v => v.Total >= 1L << 30 && !skip.Contains(v.Name, StringComparer.OrdinalIgnoreCase)).DistinctBy(v => v.Name).ToList();
        if (list.Count > 0)
        {
            var state = measure.Recall<State>();
            var day = (long)(measure.Now - DateTimeOffset.UnixEpoch).TotalDays;
            double? soonest = null;
            string? which = null;
            foreach (var v in list)
            {
                var past = state.Used.TryGetValue(v.Name, out var known) ? known : state.Used[v.Name] = [];
                past.RemoveAll(p => p.Length != 2 || p[0] == day || p[0] < day - 60);
                past.Add([day, v.Total - v.Free]);
                if (DaysLeft(past, v.Free) is { } days && !(days >= soonest)) (soonest, which) = (days, v.Name);
            }
            foreach (var gone in state.Used.Keys.Where(k => list.TrueForAll(v => v.Name != k)).ToList()) state.Used.Remove(gone);
            measure.Remember(state);
            var fullest = list.MaxBy(v => (double)(v.Total - v.Free) / v.Total)!;
            foreach (var v in list.Where(v => v != fullest))
                if (measure.Hits("used", Percent(v))) found.Bad(SensorStatus.Ok, $"{v.Name} ist zu {Findings.N(Percent(v), "0")} % voll");
            found.Value("used", Percent(fullest), $"{fullest.Name} ist zu {Findings.N(Percent(fullest), "0")} % voll");
            if (soonest is { } left)
            {
                found.Values["days"] = Math.Round(left);
                if (measure.Hits("days", left)) found.Bad(SensorStatus.Ok, $"{which} ist in etwa {Findings.N(left, "0")} Tagen voll");
            }
        }
        if (disks.Count > 0 && disks.All(d => d.Level == "ok")) found.Good(disks.Count == 1 ? "Speicherverbund in Ordnung" : $"{disks.Count} Festplatten und Speicherverbünde in Ordnung");
    }

    private static double Percent(VolumeDto v) => Math.Clamp(100.0 * (v.Total - v.Free) / v.Total, 0, 100);

    /// <summary>Gerade durch die letzten Tage (kleinste Quadrate). Erst ab einer Woche, sonst rät sie nur.</summary>
    /// <param name="least">Weniger Zuwachs am Tag ist kein Wachstum, das jemanden kümmert.</param>
    internal static double? DaysLeft(IReadOnlyList<long[]> past, long free, double least = 10e6)
    {
        if (past.Count < 7 || past[^1][0] - past[0][0] < 7) return null;
        double n = past.Count, x0 = past[0][0], sx = 0, sy = 0, sxx = 0, sxy = 0;
        foreach (var p in past) { double x = p[0] - x0, y = p[1]; (sx, sy, sxx, sxy) = (sx + x, sy + y, sxx + x * x, sxy + x * y); }
        var slope = (n * sxy - sx * sy) / (n * sxx - sx * sx);
        return slope < least ? null : Math.Min(3650, free / slope);
    }
}

/// <summary>USV: Stromausfall, Ladung, Restlaufzeit, Last und Batterie.</summary>
public sealed class UpsSensor : WalkSensor
{
    public override string Id => "ups";
    protected override string Missing => "Das Gerät meldet keine Werte einer USV.";
    protected override Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (SnmpFacts.Power(r) is not { } ups) return Task.CompletedTask;
        if (ups.Battery) found.Bad(SensorStatus.Error, "Stromausfall, die USV läuft auf Batterie"); else found.Good("Netzbetrieb");
        if (ups.Low) found.Bad(SensorStatus.Error, "Die Batterie ist fast leer");
        if (ups.Replace) found.Bad(SensorStatus.Warning, "Die Batterie muss getauscht werden");
        if (ups.Bypass) found.Bad(SensorStatus.Warning, "Die USV leitet den Strom ungeschützt durch");
        if (ups.Charge is { } charge) found.Value("charge", charge, $"Ladung {Findings.N(charge, "0")} %", 0);
        if (ups.Minutes is { } minutes) found.Value("minutes", minutes, $"reicht noch {Findings.N(minutes, "0")} Minuten", 0);
        if (ups.Load is { } load) found.Value("load", load, $"Last {Findings.N(load, "0")} %", 0);
        if (ups.Temperature is > 0 and var t) found.Value("temperature", t, $"{Findings.N(t)} °C");
        return Task.CompletedTask;
    }
}

/// <summary>Drucker: Toner, Papier, Stau und andere Störungen.</summary>
public sealed class PrinterSensor : WalkSensor
{
    public override string Id => "printer";
    protected override string Missing => "Das Gerät meldet keine Werte eines Druckers.";
    protected override Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        foreach (var (text, stops) in SnmpFacts.PrinterFaults(r)) found.Bad(stops ? SensorStatus.Error : SensorStatus.Warning, text);
        double? lowest = null;
        foreach (var s in SnmpFacts.Supplies(r))
        {
            if (s.Waste) { if (s.Empty) found.Bad(SensorStatus.Warning, $"{s.Name} ist voll"); continue; }
            if (s.Percent is not { } left) { if (s.Empty) found.Bad(SensorStatus.Warning, $"{s.Name} ist leer"); continue; }
            lowest = Math.Min(lowest ?? 100, left);
            if (measure.Hits("supply", left)) found.Bad(SensorStatus.Ok, $"{s.Name}: noch {Findings.N(left, "0")} %");
        }
        if (lowest is { } l) { found.Values["supply"] = Math.Round(l); found.Good($"Verbrauchsmaterial mindestens {Findings.N(l, "0")} %"); }
        if (r.Number("1.3.6.1.2.1.43.10.2.1.4.1.1") is { } pages) { found.Values["pages"] = pages; found.Good($"{pages.ToString("#,0", CultureInfo.GetCultureInfo("de-DE"))} Seiten gedruckt"); }
        return Task.CompletedTask;
    }
}

/// <summary>Switch: Schleifen, Spanning Tree, PoE, Lüfter und Netzteile.</summary>
public sealed class SwitchSensor : WalkSensor
{
    public override string Id => "switch";
    protected override string Missing => "Das Gerät meldet keine Werte eines Switches.";
    protected override async Task<bool> RouterAsync(MikroTikState router, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        // Mit SNMP kommen Schleifen und Netzteile dazu, dann sagt der eigene Stand nur noch etwas zu PoE.
        if (target.Device?.Snmp == true || router.Many("ethernet-monitor").Count == 0) return false;
        Power(router, found);
        await FloodAsync(target, measure, found, ct);
        return true;
    }
    private static void Power(MikroTikState router, Findings found)
    {
        var faults = RosFacts.PoeFaults(router);
        if (faults.Count > 0) found.Bad(SensorStatus.Warning, $"PoE-Störung an Anschluss {string.Join(", ", faults.Take(5))}");
        else found.Good(router.Many("ethernet-monitor").Exists(p => p.Get("poe-out-status") is not null) ? "PoE in Ordnung" : "Anschlüsse in Ordnung");
    }
    public sealed class State { public double? Changes { get; set; } public DateTimeOffset? At { get; set; } }

    protected override async Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        var parts = SnmpFacts.Parts(r);
        ConditionSensor.Parts(parts, found);
        if (parts.Count > 0 && parts.All(p => p.Level == "ok")) found.Good("Lüfter und Netzteile in Ordnung");
        foreach (var poe in SnmpFacts.Poe(r))
        {
            if (poe.Faulty) found.Bad(SensorStatus.Error, $"{poe.Name}: das Netzteil meldet eine Störung");
            var used = 100 * poe.Used / poe.Limit;
            found.Values["poe"] = Math.Max(found.Values.GetValueOrDefault("poe"), Math.Round(used));
            var text = $"PoE gibt {Findings.N(poe.Used, "0")} von {Findings.N(poe.Limit, "0")} W ab";
            if (measure.Hits("poe", used)) found.Bad(SensorStatus.Ok, text); else found.Good(text);
        }
        if (SnmpFacts.PoeFaults(r) is { Count: > 0 } ports) found.Bad(SensorStatus.Warning, $"PoE-Störung an Anschluss {string.Join(", ", ports.Take(5))}");
        if (SnmpFacts.TopologyChanges(r) is { } changes)
        {
            var state = measure.Recall<State>();
            if (state is { Changes: { } was, At: { } at } && changes >= was && measure.Now - at is var gap && gap > TimeSpan.FromMinutes(1) && gap < TimeSpan.FromDays(1))
            {
                // Eine Schleife ohne Schutz oder ein wackelnder Anschluss baut das Netz ständig um.
                var perHour = (changes - was) / Math.Max(gap.TotalHours, 1);
                found.Values["changes"] = Math.Round(perHour, 1);
                if (measure.Hits("changes", perHour)) found.Bad(SensorStatus.Ok, $"Das Netz baut sich ständig um ({Findings.N(perHour, "0")}-mal je Stunde), womöglich eine Schleife"); else found.Good("Netzaufbau stabil");
            }
            else found.Good("Netzaufbau wird beobachtet");
            measure.Remember(new State { Changes = changes, At = measure.Now });
        }
        if (await target.RouterAsync(ct) is { } router && RosFacts.PoeFaults(router).Count > 0) Power(router, found);
        await FloodAsync(target, measure, found, ct);
    }

    private static async Task FloodAsync(ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        // Eine Schleife zeigt sich auch als Flut auf zwei Anschlüssen zugleich.
        if (target.Data is { Interfaces.Count: > 3 } data && (await target.TrafficAsync(measure.Now.AddMinutes(-20), ct)).LastOrDefault().Rates is { } rates)
        {
            var flooded = data.Interfaces.Where(i => i is { Type: 6, Speed: > 0 }).Join(rates, i => i.Index, x => x.Index, (i, x) => (i, x)).Where(p => p.x.In > p.i.Speed * 0.8 && p.x.Out > p.i.Speed * 0.8).Select(p => InterfaceSensor.NameOf(p.i)).ToList();
            if (flooded.Count >= 2) found.Bad(SensorStatus.Error, $"Mögliche Schleife zwischen {string.Join(" und ", flooded.Take(2))}: beide sind in beide Richtungen voll ausgelastet");
        }
    }
}

/// <summary>WLAN-Access-Point: verbundene Geräte und getrennte Access-Points eines Controllers.</summary>
public sealed class WlanSensor : WalkSensor
{
    public override string Id => "wlan";
    protected override string Missing => "Das Gerät nennt keine verbundenen WLAN-Geräte.";
    protected override Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        Clients(SnmpFacts.WlanClients(r) ?? Router(target), found);
        if (SnmpFacts.LostAccessPoints(r) is { } lost)
        {
            found.Values["lost"] = lost.Count;
            foreach (var name in lost) found.Bad(SensorStatus.Error, $"Access-Point {name} ist getrennt");
            if (lost.Count == 0) found.Good("alle Access-Points verbunden");
        }
        return Task.CompletedTask;
    }
    protected override Task<bool> RouterAsync(MikroTikState router, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        Clients(RosFacts.WlanClients(router), found);
        return Task.FromResult(found.Any);
    }
    private static double? Router(ServerTarget target) => target.Data?.Tr064?.Hosts is { } hosts && target.Data.Tr064.Features?.Wlans is { Count: > 0 } ? hosts.Count(h => h.Active && h.Link?.Contains("802.11", StringComparison.Ordinal) == true) : null;
    private static void Clients(double? count, Findings found) { if (count is { } n) found.Value("clients", n, n == 1 ? "1 WLAN-Gerät verbunden" : $"{Findings.N(n, "0")} WLAN-Geräte verbunden", 0); }

    protected override Task<SensorReading?> WithoutWalkAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (Router(target) is not { } count || !measure.Manual && measure.Last >= target.DataUtc) return Task.FromResult<SensorReading?>(null);
        var found = new Findings(measure);
        Clients(count, found);
        return Task.FromResult<SensorReading?>(found.Reading(Missing));
    }
}

/// <summary>Firmware: Es gibt eine neue, oder sie hat sich geändert.</summary>
public sealed class FirmwareSensor : WalkSensor
{
    public override string Id => "firmware";
    protected override string Missing => "Das Gerät nennt keine Version seiner Firmware.";
    protected override bool OverSsh => true;
    public sealed class State { public string? Version { get; set; } public string? Before { get; set; } public DateTimeOffset? Changed { get; set; } }

    protected override async Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        var fact = Router(target) ?? Ssh(target) ?? SnmpFacts.Firmware(r);
        Evaluate(fact, measure, found);
        await HolesAsync(target, $"{(r.Text(SnmpFacts.Synology + ".1.5.3.0") is not null ? "Synology " : WatchGuardFacts.Is(r) ? "WatchGuard " : "")}{target.Data?.System?.Description} {Model(target)}", fact?.Version, measure, found, ct);
    }
    protected override async Task<bool> RouterAsync(MikroTikState router, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (router.Version is not { } version) return false;
        Evaluate(new(version, router.Outdated, router.Latest), measure, found);
        if (router.FirmwareBehind && measure.Input.On("update")) found.Bad(SensorStatus.Warning, $"RouterBOOT {router.One("routerboard").Get("current-firmware")} ist älter als RouterOS, ein Neustart nach dem Aktualisieren holt das nach");
        await HolesAsync(target, "MikroTik RouterOS", version, measure, found, ct);
        return true;
    }
    private static string Model(ServerTarget target) => target.Data?.Tr064 is { } t ? $"{t.Manufacturer} {t.Model} {t.Name}" : "";

    /// <summary>Bekannte Schwachstellen dieser Version. Kennt die Datenbank die Firmware nicht, steht nichts da.</summary>
    private static async Task HolesAsync(ServerTarget target, string device, string? version, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (!measure.Input.On("holes") || version is not { Length: > 0 } || await Vulnerabilities.FirmwareVulns.FindAsync(target.Db, device, version, ct) is not { } list) return;
        var serious = list.Where(f => f.Severity >= 3).ToList();
        (found.Values["holes"], found.Values["score"]) = (serious.Count, Math.Round(list.Max(f => f.Score) ?? 0, 1));
        if (serious.Count == 0) { found.Good(list.Count == 0 ? "keine bekannte Schwachstelle" : "keine schwere Schwachstelle bekannt"); return; }
        var worst = serious[0];
        var text = $"{(serious.Count == 1 ? "1 schwere Schwachstelle bekannt" : $"{serious.Count} schwere Schwachstellen bekannt")}, darunter {worst.Cve} ({Findings.N(worst.Score ?? 0, "0.0")})";
        if (measure.Hits("holes", serious.Count) || measure.Hits("score", worst.Score ?? 0)) found.Bad(SensorStatus.Ok, text); else found.Good(text);
        found.Detail = string.Join('\n', list.Take(40).Select(f => $"{f.Cve}: {(f.Score is { } s ? Findings.N(s, "0.0") : "ohne Bewertung")}{(f.Fixed is null ? "" : $", behoben ab {f.Fixed}")}"));
    }
    private static SnmpFacts.FirmwareFact? Router(ServerTarget target) => target.Data?.Tr064 is { Firmware: not null } t ? new(NetworkDeviceFormat.Firmware(t), t.Features?.Update?.Available, t.Features?.Update?.Version) : null;

    /// <summary>Ob es eine neue gibt, sagt über SSH kaum ein Gerät.</summary>
    private static SnmpFacts.FirmwareFact? Ssh(ServerTarget target) => target.Data?.Ssh?.Version is { } version ? new(version, null) : null;

    protected override async Task<SensorReading?> SshAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var found = new Findings(measure);
        Evaluate(Ssh(target), measure, found);
        await HolesAsync(target, target.Data?.System?.Description ?? "", Ssh(target)?.Version, measure, found, ct);
        return found.Reading(Missing);
    }

    protected override async Task<SensorReading?> WithoutWalkAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (Router(target) is not { } fact || !measure.Manual && measure.Last >= target.DataUtc) return null;
        var found = new Findings(measure);
        Evaluate(fact, measure, found);
        await HolesAsync(target, Model(target), fact.Version, measure, found, ct);
        return found.Reading(Missing);
    }

    protected override async Task<SensorReading?> AgentAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Agent is not { } agent || !measure.Manual && measure.Last >= agent.LastInventoryUtc) return null;
        var updates = await target.SnapshotAsync(AgentActions.Updates, ct) is { } json && Parse(json) is { } state ? (int?)state.Available.Count : null;
        var found = new Findings(measure);
        Evaluate(new(agent.OsVersion is { Length: > 0 } v && !agent.OsDescription.Contains(v, StringComparison.OrdinalIgnoreCase) ? $"{agent.OsDescription} {v}" : agent.OsDescription, updates is null ? null : updates > 0), measure, found, updates);
        await HolesAsync(target, agent.OsDescription, Release(agent), measure, found, ct);
        return found.Reading(Missing);
    }
    private static string Release(Data.AgentEntity a) => a.OsDisplayVersion is not { Length: > 0 } v ? a.OsDescription
        : a.OsDescription.Contains("Synology", StringComparison.OrdinalIgnoreCase) && a.OsBuild is { Length: > 0 } build ? $"{v}-{build}{(a.OsDescription.IndexOf(" Update ", StringComparison.Ordinal) is > 0 and var at ? a.OsDescription[at..] : "")}" : v;
    private static UpdateStateDto? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<UpdateStateDto>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    private static void Evaluate(SnmpFacts.FirmwareFact? fact, ServerMeasure measure, Findings found, int? updates = null)
    {
        if (fact?.Version is not { Length: > 0 } version) return;
        var state = measure.Recall<State>();
        if (state.Version is { } was && was != version) (state.Before, state.Changed) = (was, measure.Now);
        state.Version = version;
        measure.Remember(state);
        found.Values["newer"] = fact.Newer == true ? 1 : 0;
        if (fact.Newer == true && measure.Input.On("update")) found.Bad(SensorStatus.Warning, updates is > 0 ? updates == 1 ? "1 Update verfügbar" : $"{updates} Updates verfügbar" : fact.NewVersion is { } next ? $"Neue Firmware {next} verfügbar" : "Neue Firmware verfügbar");
        if (measure.Input.On("changed") && state.Changed is { } at && measure.Now - at < TimeSpan.FromDays(1)) found.Bad(SensorStatus.Warning, $"Firmware geändert: {state.Before} zu {version}");
        found.Good($"Version {version}");
        if (fact.Newer is null) found.Good("ob es eine neue gibt, sagt das Gerät nicht");
    }
}
