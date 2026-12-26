using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Bastion.Sensors;
using Bastion.Server.Agents;
using Bastion.Server.Discovery;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Checks.Server;

/// <summary>Welches Gerät die Leitung gerade am meisten belegt. Firewalls und Router mit Agent zählen das je Gerät, ein Switch je Anschluss.</summary>
public sealed class ConsumersSensor : IServerSensor
{
    public string Id => "consumers";
    private const int Most = 200;
    public sealed class Seen { public List<double[]> Rates { get; set; } = []; public double Day { get; set; } }
    public sealed class State { public DateTimeOffset? At { get; set; } public string Date { get; set; } = ""; public Dictionary<string, Seen> Devices { get; set; } = []; }
    private sealed record Row(string Key, string Name, double Down, double Up);

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (target.Data is null || target.DataUtc is not { } at) return measure.Manual || measure.Last is null ? Readings.Missing(Nothing) : null;
        var state = measure.Recall<State>();
        if (!measure.Manual && state.At >= at) return null;
        if (await RowsAsync(target, ct) is not { } rows) return measure.Manual || measure.Last is null ? Readings.Missing(Nothing) : null;
        var skip = measure.Input.Text("skip").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        rows = [.. rows.Where(r => !skip.Contains(r.Key, StringComparer.OrdinalIgnoreCase) && !skip.Contains(r.Name, StringComparer.OrdinalIgnoreCase))];
        if (state.At != at) Learn(rows, at, state, measure);
        measure.Remember(state);

        var minutes = measure.Input.Number("minutes", 15);
        var from = at.AddMinutes(-minutes - 1).ToUnixTimeSeconds();
        var names = rows.ToDictionary(r => r.Key, r => r.Name);
        // Der Mittelwert teilt durch alle Abfragen: Wer nur in einer auftaucht, hat die Leitung nicht die ganze Zeit belegt.
        var polls = Math.Max(1, state.Devices.Values.SelectMany(d => d.Rates).Where(r => r[0] > from).Select(r => r[0]).Distinct().Count());
        var list = state.Devices.Select(d => (d.Key, Name: names.GetValueOrDefault(d.Key) ?? d.Key, Down: d.Value.Rates.Where(r => r[0] > from).Sum(r => r[1]) / polls, Up: d.Value.Rates.Where(r => r[0] > from).Sum(r => r[2]) / polls, d.Value.Day))
            .OrderByDescending(d => Math.Max(d.Down, d.Up)).ToList();
        var found = new Findings(measure);
        if (list.Count == 0) { (found.Values["mbit"], found.Values["day"]) = (0, 0); found.Good("Gerade kein nennenswerter Verkehr"); return found.Reading(""); }
        var top = list[0];
        var peak = Math.Max(top.Down, top.Up);
        found.Value("mbit", peak / 1e6, $"{top.Name}: {NetworkDeviceFormat.Rate((long)top.Down)} herunter, {NetworkDeviceFormat.Rate((long)top.Up)} hoch");
        var (down, up) = (measure.Input.Number("line", 0) * 1e6, measure.Input.Number("lineup", 0) * 1e6);
        var share = Math.Max(down > 0 ? top.Down / down : 0, up > 0 ? top.Up / up : 0) * 100;
        if (down > 0 || up > 0) found.Value("share", Math.Min(100, share), $"{top.Name} belegt {Findings.N(Math.Min(100, share), "0")} % der Leitung", 0);
        var heavy = list.MaxBy(d => d.Day);
        found.Value("day", heavy.Day / 1e9, $"heute am meisten: {heavy.Name} mit {InterfaceSensor.Volume(heavy.Day)}", 2);
        return found.Reading("") with
        {
            Detail = string.Join('\n', list.Take(15).Select(d => $"{d.Name}: {NetworkDeviceFormat.Rate((long)d.Down)} herunter, {NetworkDeviceFormat.Rate((long)d.Up)} hoch, heute {InterfaceSensor.Volume(d.Day)}")),
        };
    }
    private const string Nothing = "Das Gerät verrät nicht, wer wie viel überträgt. Das können Firewalls und Router mit Agent, MikroTik-Router und Switches mit SNMP.";

    private static async Task<List<Row>?> RowsAsync(ServerTarget target, CancellationToken ct)
    {
        var known = await target.KnownAsync(ct);
        if (target.Data!.Talkers is { } talkers)
            return [.. talkers.Select(t => new Row(t.Ip, known.ByIp(t.Ip, target.Site)?.Name is { } name ? $"{name} ({t.Ip})" : t.Ip, t.Down, t.Up))];
        // Ein Switch weiß nur, was über einen Anschluss geht. Hängt dort genau ein Gerät, ist es dessen Verkehr.
        if (!target.Network || await target.MacsAsync(ct) is not { Count: > 0 } ports || (await target.TrafficAsync(target.DataUtc!.Value.AddMinutes(-20), ct)).LastOrDefault().Rates is not { } rates) return null;
        return [.. ports.Where(p => p.Count == 1).Join(rates, p => p.Index, r => r.Index, (p, r) => (p, r)).Select(x => new Row(x.p.Macs[0],
            $"{known.ByMac(x.p.Macs[0])?.Name ?? x.p.Macs[0]} ({PortName(target, x.p.Index)})", x.r.Out, x.r.In))];
    }
    internal static string PortName(ServerTarget target, int index) => target.Data?.Interfaces.FirstOrDefault(i => i.Index == index) is { } i ? InterfaceSensor.NameOf(i) : $"Anschluss {index}";

    private static void Learn(List<Row> rows, DateTimeOffset at, State state, ServerMeasure measure)
    {
        var date = TimeZoneInfo.ConvertTime(at, measure.Zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (date != state.Date) foreach (var d in state.Devices.Values) d.Day = 0;
        state.Date = date;
        var seconds = state.At is { } last && at - last is var gap && gap > TimeSpan.Zero && gap < TimeSpan.FromMinutes(30) ? gap.TotalSeconds : 300;
        var (now, old) = (at.ToUnixTimeSeconds(), at.AddDays(-1).ToUnixTimeSeconds());
        foreach (var r in rows.Where(r => r.Down + r.Up >= 1000).OrderByDescending(r => r.Down + r.Up).Take(Most))
        {
            if (!state.Devices.TryGetValue(r.Key, out var d)) state.Devices[r.Key] = d = new();
            d.Rates.Add([now, Math.Round(r.Down), Math.Round(r.Up)]);
            d.Day += (r.Down + r.Up) / 8 * seconds;
        }
        var keep = at.AddMinutes(-measure.Input.Number("minutes", 15) - 1).ToUnixTimeSeconds();
        foreach (var (key, d) in state.Devices.ToList())
        {
            d.Rates.RemoveAll(r => r.Length != 3 || r[0] <= keep || r[0] <= old);
            if (d.Rates.Count == 0 && d.Day < 1e6) state.Devices.Remove(key);
        }
        if (state.Devices.Count > Most * 2) state.Devices = state.Devices.OrderByDescending(d => d.Value.Day).Take(Most * 2).ToDictionary();
        state.At = at;
    }
}

/// <summary>Switch: neue Geräte an einem Anschluss und solche, die umgesteckt wurden.</summary>
public sealed class PortDevicesSensor : WalkSensor
{
    public override string Id => "portdevices";
    protected override string Missing => "Das Gerät verrät nicht, was an seinen Anschlüssen hängt. Das können Switches mit SNMP und MikroTik.";
    private static readonly TimeSpan Learns = TimeSpan.FromDays(7), Shows = TimeSpan.FromHours(24);
    private const int Most = 3000;
    public sealed class Seen { public int Port { get; set; } public int Before { get; set; } public DateTimeOffset First { get; set; } public DateTimeOffset? Moved { get; set; } public DateTimeOffset At { get; set; } }
    public sealed class State { public DateTimeOffset? Since { get; set; } public Dictionary<string, Seen> Macs { get; set; } = []; }

    protected override Task EvaluateAsync(Snmp.SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct) => PortsAsync(target, measure, found, ct);
    protected override async Task<bool> RouterAsync(MikroTikState router, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (router.Many("hosts").Count == 0) return false;
        await PortsAsync(target, measure, found, ct);
        return true;
    }

    private static async Task PortsAsync(ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        if (await target.MacsAsync(ct) is not { Count: > 0 } ports) return;
        var state = measure.Recall<State>();
        state.Since ??= measure.Now;
        var learned = measure.Now - state.Since >= Learns;
        var most = measure.Input.Number("most", 4);
        var (only, skip) = (Names(measure.Input.Text("ports")), Names(measure.Input.Text("skip")));
        bool Named(int index, string[] list) => target.Data?.Interfaces.FirstOrDefault(i => i.Index == index) is { } i && (list.Contains(i.Name, StringComparer.OrdinalIgnoreCase) || i.Alias is not null && list.Contains(i.Alias, StringComparer.OrdinalIgnoreCase));
        // Hinter einer Verbindung zu einem anderen Switch wechseln die Geräte ständig.
        var edge = ports.Where(p => p.Count <= most && !Named(p.Index, skip) && (only.Length == 0 || Named(p.Index, only))).ToList();
        var uplink = ports.Where(p => p.Count > most).SelectMany(p => p.Macs).ToHashSet();
        var known = await target.KnownAsync(ct);
        string Name(string mac) => known.ByMac(mac)?.Name is { } name ? $"{name} ({mac})" : MacVendors.Find(mac) is { } vendor ? $"{mac} ({vendor})" : mac;
        foreach (var p in edge)
            foreach (var mac in p.Macs)
            {
                if (SwitchPorts.IsRandom(mac)) continue;
                if (!state.Macs.TryGetValue(mac, out var s)) state.Macs[mac] = s = new() { Port = p.Index, First = learned ? measure.Now : DateTimeOffset.UnixEpoch };
                else if (s.Port != p.Index) (s.Before, s.Port, s.Moved) = (s.Port, p.Index, measure.Now);
                s.At = measure.Now;
            }
        foreach (var (mac, s) in state.Macs.Where(m => edge.Exists(p => p.Index == m.Value.Port)))
        {
            if (measure.Input.On("new") && measure.Now - s.First < Shows) found.Bad(SensorStatus.Warning, $"Neues Gerät an {ConsumersSensor.PortName(target, s.Port)}: {Name(mac)}");
            else if (measure.Input.On("moved") && learned && measure.Now - s.Moved < Shows) found.Bad(SensorStatus.Warning, $"{Name(mac)} steckt jetzt an {ConsumersSensor.PortName(target, s.Port)}, vorher an {ConsumersSensor.PortName(target, s.Before)}");
        }
        foreach (var old in state.Macs.Where(m => measure.Now - m.Value.At > TimeSpan.FromDays(60) || uplink.Contains(m.Key) && !edge.Exists(p => p.Macs.Contains(m.Key))).Select(m => m.Key).ToList()) state.Macs.Remove(old);
        if (state.Macs.Count > Most) state.Macs = state.Macs.OrderByDescending(m => m.Value.At).Take(Most).ToDictionary();
        measure.Remember(state);
        (found.Values["used"], found.Values["devices"]) = (ports.Count, edge.Sum(p => p.Count));
        found.Good(edge.Sum(p => p.Count) == 1 ? "1 Gerät an 1 Anschluss" : $"{edge.Sum(p => p.Count)} Geräte an {edge.Count} Anschlüssen");
        found.Good(learned ? "keine neuen" : "lernt noch, was dazugehört");
        found.Detail = string.Join('\n', ports.Select(p => $"{ConsumersSensor.PortName(target, p.Index)}: {(p.Count > most ? $"{p.Count} Geräte dahinter" : string.Join(", ", p.Macs.Select(Name)))}"));
    }
    private static string[] Names(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>
/// Offene Ports aus Sicht des Internets. Bastion verbindet sich dafür mit der öffentlichen Adresse, die es für dieses Gerät selbst festgestellt hat, nie mit einer
/// eingegebenen. Steht der Server im selben Netz, sähe er den Anschluss von innen, dann misst der Check nicht.
/// </summary>
public sealed class OutsideSensor(IOptions<BastionOptions> options, AgentConnectionTracker tracker) : IServerSensor
{
    public string Id => "outside";
    private const int Parallel = 20;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3), Forgets = TimeSpan.FromDays(30);
    /// <summary>Hier probieren es Angreifer zuerst.</summary>
    private static readonly Dictionary<int, string> Risky = new()
    {
        [21] = "FTP", [23] = "Telnet", [135] = "RPC (Windows)", [139] = "NetBIOS", [445] = "Dateifreigabe (SMB)", [1433] = "SQL Server", [2375] = "Docker", [3306] = "MySQL", [3389] = "RDP", [5432] = "PostgreSQL", [5900] = "VNC", [5985] = "WinRM", [6379] = "Redis",
        [8291] = "WinBox", [8728] = "RouterOS-API", [9200] = "Elasticsearch", [11211] = "Memcached", [27017] = "MongoDB",
    };
    internal static readonly int[] Default = [.. ScanPorts.Default, .. Risky.Keys, 81, 110, 143, 465, 995, 1723, 2222, 3000, 4443, 5060, 7547, 8000, 8081, 8088, 8123, 8888, 9000, 9090, 10000, 10443];

    public sealed class State { public string? Ip { get; set; } public bool Started { get; set; } public Dictionary<int, DateTimeOffset> Usual { get; set; } = []; public Dictionary<int, DateTimeOffset> New { get; set; } = []; }

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var (address, why) = await AddressAsync(target, ct);
        if (address is null) return measure.Manual || measure.Last is null || measure.Now - measure.Last > TimeSpan.FromHours(1) ? Readings.Missing(why) : null;
        if (ScanPorts.Parse(measure.Input.Text("ports"), 200) is null && measure.Input.Text("ports").Trim().Length > 0) return Readings.Unclear("Unter „Weitere Ports“ steht etwas, das kein Port ist.");
        var allowed = Ports(measure.Input.Text("allowed"));
        var expected = Ports(measure.Input.Text("expected"));
        var open = await OpenAsync(address, [.. Default.Concat(Ports(measure.Input.Text("ports"))).Concat(allowed).Concat(expected).Distinct()], ct);
        var state = measure.Recall<State>();
        var reading = Evaluate(open, address.ToString(), allowed, expected, state, measure);
        measure.Remember(state);
        return reading;
    }

    internal static SensorReading Evaluate(IReadOnlySet<int> open, string address, IReadOnlySet<int> allowed, IReadOnlySet<int> expected, State state, ServerMeasure measure)
    {
        var found = new Findings(measure);
        // Was beim ersten Mal offen ist, gilt als gewollt. Alles Spätere bleibt neu, bis es zu ist oder erlaubt wird.
        foreach (var p in open)
            if (!state.Started || state.Usual.ContainsKey(p)) state.Usual[p] = measure.Now;
            else state.New.TryAdd(p, measure.Now);
        foreach (var p in state.New.Keys.Where(p => !open.Contains(p) || allowed.Contains(p)).ToList()) state.New.Remove(p);
        // Ein Dienst, der kurz aus war, ist danach nicht neu.
        foreach (var p in state.Usual.Where(p => measure.Now - p.Value > Forgets).Select(p => p.Key).ToList()) state.Usual.Remove(p);
        (state.Started, state.Ip) = (true, address);

        foreach (var p in expected.Where(p => !open.Contains(p)).Order()) found.Bad(SensorStatus.Error, $"Port {Name(p)} ist von außen nicht erreichbar");
        foreach (var p in open.Where(p => !allowed.Contains(p) && !expected.Contains(p)).Order())
        {
            if (measure.Input.On("risky") && Risky.ContainsKey(p)) found.Bad(SensorStatus.Error, $"Port {Name(p)} ist aus dem Internet erreichbar, das ist gefährlich");
            else if (state.New.ContainsKey(p)) found.Bad(SensorStatus.Warning, $"Port {Name(p)} ist neu von außen offen");
        }
        (found.Values["open"], found.Values["new"]) = (open.Count, state.New.Count);
        found.Good(open.Count == 0 ? "Von außen ist kein Port offen" : $"Von außen offen: {string.Join(", ", open.Order().Take(8).Select(Name))}{(open.Count > 8 ? " …" : "")}");
        return found.Reading("") with { Detail = $"Geprüfte Adresse: {address}{(open.Count == 0 ? "" : "\n" + string.Join('\n', open.Order().Select(Name)))}" };
    }

    private static HashSet<int> Ports(string text) => [.. ScanPorts.Parse(text, 200) ?? []];
    private static string Name(int port) => Risky.TryGetValue(port, out var name) || ScanPorts.Names.TryGetValue(port, out name) ? $"{port} ({name})" : port.ToString(CultureInfo.InvariantCulture);

    /// <summary>Nur eine Adresse, die sicher zu diesem Standort gehört: PCs und Notebooks sind oft in fremden Netzen, und wer offline ist, hat seine vielleicht schon verloren.</summary>
    private async Task<(IPAddress? Address, string Why)> AddressAsync(ServerTarget target, CancellationToken ct)
    {
        var agent = target.Agent ?? target.Device?.Monitor;
        if (!target.Network && agent is { ServerLike: false }) return (null, "Das geht nur bei Servern, Firewalls und Routern. PCs und Notebooks sind manchmal in fremden Netzen.");
        if (agent is null || !tracker.IsConnected(agent.Id)) return (null, "Das Gerät ist offline. Seine Adresse kann inzwischen jemand anderem gehören.");
        // Sieht Bastion eine interne Adresse, steht es im selben Netz.
        const string inside = "Bastion steht im selben Netz und sieht den Anschluss nur von innen. Von dort sagt die Prüfung nichts aus.";
        if (agent.LastRemoteIp is { Length: > 0 } remote && DeviceOverview.PublicIpOf(remote) is null) return (null, inside);
        var text = target.Data?.Tr064?.ExternalIp is { Length: > 0 } external ? DeviceOverview.PublicIpOf(external) : DeviceOverview.PublicIpOf(agent);
        if (!IPAddress.TryParse(text, out var ip)) return (null, target.Data?.Tr064?.ExternalIp is { Length: > 0 } ? "Der Anschluss hat keine eigene öffentliche Adresse, von außen kommt niemand hinein." : "Die öffentliche Adresse des Geräts ist nicht bekannt.");
        if (Uri.TryCreate(options.Value.PublicUrl, UriKind.Absolute, out var own))
            try { if ((await Dns.GetHostAddressesAsync(own.DnsSafeHost, ct)).Contains(ip)) return (null, inside); }
            catch (SocketException) { }
        return (ip, "");
    }

    private static async Task<IReadOnlySet<int>> OpenAsync(IPAddress address, IReadOnlyList<int> ports, CancellationToken ct)
    {
        var open = new System.Collections.Concurrent.ConcurrentBag<int>();
        await System.Threading.Tasks.Parallel.ForEachAsync(ports, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct }, async (port, token) =>
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Wait);
            try { await socket.ConnectAsync(new IPEndPoint(address, port), limit.Token); open.Add(port); }
            catch (SocketException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        });
        return open.ToHashSet();
    }
}
