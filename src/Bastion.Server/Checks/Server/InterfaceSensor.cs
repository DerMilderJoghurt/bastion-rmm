using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Checks.Server;

/// <summary>
/// Schnittstellen eines Netzwerkgeräts, mit und ohne Agent: Fehler, verworfene Pakete, Ausfall, Wackelkontakt, Geschwindigkeit, Auslastung, Datenmenge und ungewöhnlicher
/// Verkehr. Ein Check gilt für alle benutzten Schnittstellen oder für die genannten.
/// </summary>
public sealed partial class InterfaceSensor : IServerSensor
{
    public const string Key = "interface";
    public string Id => Key;

    private const int Loopback = 24, Hours = 24;
    /// <summary>So lange gilt eine neue Geschwindigkeit als Änderung, danach als üblich.</summary>
    private static readonly TimeSpan Settles = TimeSpan.FromDays(7);
    /// <summary>So lange lernt der Check, was zu jeder Stunde üblich ist.</summary>
    private static readonly TimeSpan Learns = TimeSpan.FromDays(7);
    /// <summary>Ältere Werte sagen nichts mehr über jetzt.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(30);
    private const int LearnedAtMost = 170;

    /// <summary>Schnittstellen, die es nur im Gerät gibt. Sie zählen nur, wenn man sie nennt.</summary>
    [GeneratedRegex(@"^(lo\d*|veth.*|docker\d*|br-[0-9a-f]{8,}|virbr.*|vnet\d+|tap\d.*|ifb\d*|dummy\d*|sit\d*|ip6tnl\d*|tunl\d*|gretap\d*|gre\d*|erspan\d*|ip_vti\d*|ip6_vti\d*|pflog\d*|pfsync\d*|enc\d*|null\d*|teql\d*|imq\d*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Inner();

    public sealed class Port
    {
        public long Errors { get; set; }
        public long Discards { get; set; }
        /// <summary>Zuwachs: Zeit in Sekunden, Fehler, verworfen. Nur die letzte Stunde.</summary>
        public List<long[]> Grown { get; set; } = [];
        public bool? Up { get; set; }
        public bool Used { get; set; }
        /// <summary>Wechsel zwischen verbunden und getrennt in der letzten Stunde.</summary>
        public List<long> Changes { get; set; } = [];
        /// <summary>Übliche Geschwindigkeit und seit wann eine andere gilt.</summary>
        public long Speed { get; set; }
        public DateTimeOffset? SpeedSince { get; set; }
        public long SpeedNow { get; set; }
        /// <summary>Üblicher Verkehr je Stunde des Tages in bit/s und aus wie vielen Abfragen.</summary>
        public double[] Usual { get; set; } = new double[Hours];
        public int[] Seen { get; set; } = new int[Hours];
        /// <summary>Bytes heute und in diesem Monat.</summary>
        public double Day { get; set; }
        public double Month { get; set; }
        /// <summary>Stunde, die gerade läuft: Nummer, Summe in bit/s und Zahl der Abfragen. Gezählt wird die stärkere Richtung.</summary>
        public double[] Now { get; set; } = [0, 0, 0];
        /// <summary>Stärkste Stunde je Tag in bit/s, für die Prognose.</summary>
        public List<long[]> Peaks { get; set; } = [];
    }

    public sealed class State
    {
        public DateTimeOffset? At { get; set; }
        public DateTimeOffset? Since { get; set; }
        public long? Uptime { get; set; }
        public string Date { get; set; } = "";
        public Dictionary<string, Port> Ports { get; set; } = [];
    }

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Data is not { Interfaces.Count: > 0 } data || target.DataUtc is not { } at)
            return measure.Manual || measure.Last is null ? Readings.Missing(target.Network ? "Das Gerät nennt keine Schnittstellen. Dafür braucht es SNMP oder SSH." : "Von diesem Gerät liegen keine Schnittstellen vor.") : null;
        var state = measure.Recall<State>();
        if (!measure.Manual && (state.At >= at || measure.Now - at > Fresh)) return null;
        if (measure.Now - at > Fresh) return Readings.Unclear("Seit über einer halben Stunde kamen keine neuen Werte.");
        // Beim ersten Mal hilft der gespeicherte Verlauf, dann muss der Check nicht erst eine Woche lernen.
        var from = state.At ?? measure.Now.AddDays(-14);
        var minutes = measure.Input.Number("minutes", 15);
        var recent = at.AddMinutes(-minutes - 1);
        var samples = await target.TrafficAsync(from < recent ? from : recent, ct);
        var reading = Evaluate(data, at, samples, state, measure, target.Network);
        measure.Remember(state);
        return reading;
    }

    /// <summary>Schnittstellen, die der Check beobachtet. Genannte immer, sonst alle benutzten.</summary>
    internal static List<SnmpInterfaceDto> Chosen(IReadOnlyList<SnmpInterfaceDto> all, string names, string skip, IReadOnlyDictionary<string, Port> known)
    {
        var (wanted, without) = (Patterns(names), Patterns(skip));
        bool Is(SnmpInterfaceDto i, List<Regex> list) => list.Exists(p => p.IsMatch(i.Name) || i.Alias is { Length: > 0 } alias && p.IsMatch(alias));
        return [.. all.Where(i => !Is(i, without) && (wanted.Count > 0 ? Is(i, wanted) : i.Enabled && i.Type != Loopback && !Inner().IsMatch(i.Name) && (IsUp(i) || known.GetValueOrDefault(i.Name)?.Used == true)))];
    }

    private static List<Regex> Patterns(string list) => [.. list.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(p => new Regex("^" + Regex.Escape(p).Replace("\\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))];

    private static bool IsUp(SnmpInterfaceDto i) => i.Enabled && i.Status is ("up" or "dormant");
    internal static string NameOf(SnmpInterfaceDto i) => i.Alias is { Length: > 0 } alias && !alias.Equals(i.Name, StringComparison.OrdinalIgnoreCase) ? $"{i.Name} ({alias})" : i.Name;

    internal static SensorReading Evaluate(NetworkDeviceData data, DateTimeOffset at, IReadOnlyList<(DateTimeOffset AtUtc, IReadOnlyList<TrafficRate> Rates)> samples, State state, ServerMeasure measure, bool network)
    {
        var input = measure.Input;
        var named = input.Text("ports").Trim().Length > 0;
        var restarted = state.Uptime is { } was && data.System?.UptimeSeconds is { } up && up < was;
        Learn(data, at, samples, state, measure.Zone, restarted);
        var ports = Chosen(data.Interfaces, input.Text("ports"), input.Text("skip"), state.Ports);
        if (ports.Count == 0) return named ? Readings.Unclear("Keine Schnittstelle passt zu den genannten Namen.") : Readings.Missing("Keine benutzte Schnittstelle gefunden.");

        List<(SensorStatus Level, string Text)> found = [];
        double errors = 0, discards = 0, flaps = 0, util = 0, mbit = 0, day = 0, month = 0, factor = 0;
        int down = 0;
        double? full = null;
        var line = input.Number("line", 0) * 1e6;
        string? busiest = null;
        var minutes = input.Number("minutes", 15);
        var recent = samples.Where(s => s.AtUtc > at.AddMinutes(-minutes - 1)).ToList();
        var hour = TimeZoneInfo.ConvertTime(at, measure.Zone).Hour;
        var learned = state.Since is { } since && at - since >= Learns;
        foreach (var i in ports)
        {
            var (port, name) = (state.Ports[i.Name], NameOf(i));
            void Note(bool say, SensorStatus level, string text) { if (say) found.Add((level, text)); }

            var watch = input.Text("down") switch { "all" => true, "off" => false, _ => named };
            if (!IsUp(i) && watch)
            {
                down++;
                Note(true, SensorStatus.Error, i.Enabled ? $"{name} ist getrennt" : $"{name} ist abgeschaltet");
            }
            double Grown(int column) => port.Grown.Sum(g => (double)g[column]);
            var (failed, dropped) = (Grown(1), Grown(2));
            (errors, discards, flaps) = (Math.Max(errors, failed), Math.Max(discards, dropped), Math.Max(flaps, port.Changes.Count));
            Note(measure.Hits("errors", failed), SensorStatus.Ok, $"{name}: {Count(failed)} Fehler in der letzten Stunde");
            Note(measure.Hits("discards", dropped), SensorStatus.Ok, $"{name}: {Count(dropped)} verworfene Pakete in der letzten Stunde");
            Note(measure.Hits("flaps", port.Changes.Count), SensorStatus.Ok, $"{name} wechselt ständig zwischen verbunden und getrennt");

            if (IsUp(i))
            {
                var fixedSpeed = input.Text("speed") switch { "all" => true, "off" => false, _ => named || !network };
                if (fixedSpeed && port is { SpeedSince: not null, Speed: > 0 } && i.Speed > 0 && i.Speed != port.Speed) Note(true, SensorStatus.Warning, $"{name} läuft mit {NetworkDeviceFormat.Rate(i.Speed)} statt {NetworkDeviceFormat.Rate(port.Speed)}");
                Note(fixedSpeed && i.FullDuplex == false, SensorStatus.Warning, $"{name} läuft nur mit Halbduplex");
                if (input.Number("minspeed", 0) is > 0 and var least && i.Speed > 0 && i.Speed < least * 1e6) Note(true, SensorStatus.Warning, $"{name} läuft nur mit {NetworkDeviceFormat.Rate(i.Speed)}");
            }

            var rates = recent.SelectMany(s => s.Rates.Where(r => r.Index == i.Index)).ToList();
            if (rates.Count > 0)
            {
                // Bei Vollduplex hat jede Richtung die ganze Leitung für sich.
                var (into, outOf) = (rates.Average(r => (double)r.In), rates.Average(r => (double)r.Out));
                var (peak, sum) = (Math.Max(into, outOf), into + outOf);
                if (peak / 1e6 >= mbit) (mbit, busiest) = (peak / 1e6, name);
                // Der Anschluss kann oft mehr als die Leitung dahinter.
                var speed = line > 0 && (i.Speed <= 0 || line < i.Speed) ? line : i.Speed;
                if (speed > 0)
                {
                    var used = Math.Min(100, peak * 100 / speed);
                    util = Math.Max(util, used);
                    Note(measure.Hits("util", used), SensorStatus.Ok, $"{name} ist zu {Count(used)} % ausgelastet");
                }
                // Ist die Leitung in der stärksten Stunde noch halb leer, wäre jede Prognose geraten.
                if (speed > 0 && port.Peaks.Count > 0 && port.Peaks[^1][1] is var top && top > speed / 2 && StorageSensor.DaysLeft(port.Peaks, (long)Math.Max(0, speed - top), speed / 1000) is { } days)
                {
                    full = Math.Min(full ?? days, days);
                    Note(measure.Hits("full", days), SensorStatus.Ok, $"{name} ist in etwa {Count(days)} Tagen zu Stoßzeiten voll");
                }
                Note(measure.Hits("mbit", peak / 1e6), SensorStatus.Ok, $"{name}: {NetworkDeviceFormat.Rate((long)peak)}");
                var floor = input.Number("min", 50) * 1e6;
                if (learned && port.Seen[hour] >= 12)
                {
                    var usual = port.Usual[hour];
                    if (sum >= floor)
                    {
                        var times = Math.Min(1000, sum / Math.Max(usual, floor / 10));
                        factor = Math.Max(factor, times);
                        Note(measure.Hits("factor", times), SensorStatus.Ok, $"{name}: {NetworkDeviceFormat.Rate((long)sum)}, um diese Zeit üblich sind {NetworkDeviceFormat.Rate((long)usual)}");
                    }
                    if (input.On("idle") && IsUp(i) && usual > 100_000 && sum < usual * 0.01) Note(true, SensorStatus.Warning, $"{name}: kaum Verkehr, um diese Zeit üblich sind {NetworkDeviceFormat.Rate((long)usual)}");
                }
            }
            (day, month) = (Math.Max(day, port.Day / 1e9), Math.Max(month, port.Month / 1e9));
            Note(measure.Hits("day", port.Day / 1e9), SensorStatus.Ok, $"{name}: {Volume(port.Day)} heute");
            Note(measure.Hits("month", port.Month / 1e9), SensorStatus.Ok, $"{name}: {Volume(port.Month)} in diesem Monat");
        }

        var values = new Dictionary<string, double> { ["mbit"] = Math.Round(mbit, 3), ["util"] = Math.Round(util, 1), ["errors"] = errors, ["discards"] = discards, ["flaps"] = flaps, ["day"] = Math.Round(day, 2), ["month"] = Math.Round(month, 2), ["down"] = down };
        if (full is { } left) values["full"] = Math.Round(left);
        if (learned) values["factor"] = Math.Round(factor, 1);
        if (found.Count > 0) return new(Readings.Join([.. found.OrderByDescending(f => f.Level).Select(f => f.Text)]), values, found.Max(f => f.Level));
        var fine = ports.Count(IsUp);
        List<string> text = [fine == 1 ? "1 Schnittstelle verbunden" : $"{fine} Schnittstellen verbunden"];
        if (busiest is not null) text.Add($"am meisten Verkehr auf {busiest}: {NetworkDeviceFormat.Rate((long)(mbit * 1e6))}");
        return new(Readings.Join(text), values);
    }

    /// <summary>Merkt sich Zähler, Wechsel, Geschwindigkeit, Mengen und den üblichen Verkehr. Für alle Schnittstellen, damit eine später genannte nicht von vorn anfängt.</summary>
    private static void Learn(NetworkDeviceData data, DateTimeOffset at, IReadOnlyList<(DateTimeOffset AtUtc, IReadOnlyList<TrafficRate> Rates)> samples, State state, TimeZoneInfo zone, bool restarted)
    {
        var last = state.At;
        if (last >= at) return;
        var hourAgo = at.AddHours(-1).ToUnixTimeSeconds();
        var (names, indexes) = (new HashSet<string>(StringComparer.Ordinal), new Dictionary<int, Port>());
        foreach (var i in data.Interfaces)
        {
            if (!names.Add(i.Name)) continue;
            var fresh = !state.Ports.TryGetValue(i.Name, out var port);
            if (fresh) state.Ports[i.Name] = port = new();
            indexes[i.Index] = port!;
            var (errors, discards, up) = (i.InErrors + i.OutErrors, i.InDiscards + i.OutDiscards, IsUp(i));
            port!.Grown.RemoveAll(g => g.Length != 3 || g[0] <= hourAgo);
            port.Changes.RemoveAll(c => c <= hourAgo);
            // Nach einem Neustart zählt das Gerät von vorn. War es lange weg, gehört der Zuwachs nicht zur letzten Stunde.
            if (!fresh && !restarted && at - last < TimeSpan.FromHours(1) && errors >= port.Errors && discards >= port.Discards && (errors > port.Errors || discards > port.Discards))
                port.Grown.Add([at.ToUnixTimeSeconds(), errors - port.Errors, discards - port.Discards]);
            if (!fresh && !restarted && port.Up is { } before && before != up) port.Changes.Add(at.ToUnixTimeSeconds());
            (port.Errors, port.Discards, port.Up, port.Used) = (errors, discards, up, port.Used || up);
            if (!up || i.Speed <= 0) continue;
            if (port.Speed == 0 || i.Speed == port.Speed) (port.Speed, port.SpeedSince, port.SpeedNow) = (i.Speed, null, i.Speed);
            else if (port.SpeedNow != i.Speed || port.SpeedSince is null) (port.SpeedSince, port.SpeedNow) = (at, i.Speed);
            else if (at - port.SpeedSince >= Settles) (port.Speed, port.SpeedSince) = (i.Speed, null);
        }
        foreach (var gone in state.Ports.Keys.Where(n => !names.Contains(n)).ToList()) state.Ports.Remove(gone);

        DateTimeOffset? previous = last;
        foreach (var (time, rates) in samples.Where(s => (last is null || s.AtUtc > last) && s.AtUtc <= at))
        {
            var local = TimeZoneInfo.ConvertTime(time, zone);
            var date = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (date != state.Date)
            {
                foreach (var p in state.Ports.Values) (p.Day, p.Month) = (0, state.Date.Length >= 7 && date.StartsWith(state.Date[..7], StringComparison.Ordinal) ? p.Month : 0);
                state.Date = date;
            }
            // Fehlen Abfragen dazwischen, ist die Menge der Lücke unbekannt.
            var seconds = previous is { } p0 && time - p0 is var gap && gap > TimeSpan.Zero && gap < TimeSpan.FromHours(2) ? gap.TotalSeconds : 0;
            previous = time;
            state.Since ??= time;
            foreach (var r in rates)
            {
                if (!indexes.TryGetValue(r.Index, out var port)) continue;
                double sum = (double)r.In + r.Out;
                (port.Day, port.Month) = (port.Day + sum / 8 * seconds, port.Month + sum / 8 * seconds);
                var n = port.Seen[local.Hour] = Math.Min(LearnedAtMost, port.Seen[local.Hour] + 1);
                Peak(port, time, Math.Max(r.In, r.Out));
                port.Usual[local.Hour] = Math.Round(port.Usual[local.Hour] + (sum - port.Usual[local.Hour]) / n);
            }
        }
        (state.At, state.Uptime) = (at, data.System?.UptimeSeconds);
        state.Since ??= at;
    }

    private static void Peak(Port port, DateTimeOffset time, long rate)
    {
        var hour = Math.Floor((time - DateTimeOffset.UnixEpoch).TotalHours);
        if (port.Now is not [var current, _, _] || current != hour)
        {
            if (port.Now is [var before, var sum, >= 3 and var n])
            {
                var (day, mean) = ((long)before / 24, (long)(sum / n));
                if (port.Peaks.Count > 0 && port.Peaks[^1][0] == day) port.Peaks[^1][1] = Math.Max(port.Peaks[^1][1], mean); else port.Peaks.Add([day, mean]);
                port.Peaks.RemoveAll(p => p[0] < day - 60);
            }
            port.Now = [hour, 0, 0];
        }
        (port.Now[1], port.Now[2]) = (port.Now[1] + rate, port.Now[2] + 1);
    }

    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
    private static string Count(double n) => n.ToString("#,0", De);
    internal static string Volume(double bytes) => bytes >= 1e12 ? (bytes / 1e12).ToString("0.##", De) + " TB" : bytes >= 1e9 ? (bytes / 1e9).ToString("0.#", De) + " GB" : (bytes / 1e6).ToString("0", De) + " MB";
}
