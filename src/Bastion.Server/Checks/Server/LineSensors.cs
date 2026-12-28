using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Sensors;
using Bastion.Server.Discovery;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Server.Snmp;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks.Server;

/// <summary>Internetzugang eines Routers oder einer Firewall: getrennt, Umschalten auf den zweiten Anschluss, andere öffentliche Adresse.</summary>
public sealed partial class InternetSensor : IServerSensor
{
    public string Id => "internet";
    public sealed class State { public string? Ip { get; set; } public string? Before { get; set; } public DateTimeOffset? Changed { get; set; } public string? Way { get; set; } public string? UsualWay { get; set; } public DateTimeOffset? WaySince { get; set; } }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")] private static partial Regex Digits();

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        if (!measure.Manual && target.DataUtc is { } at && measure.Last >= at) return null;
        var (found, state) = (new Findings(measure), measure.Recall<State>());
        string? ip;
        if (await target.RouterAsync(ct) is { } mikrotik && RosFacts.HasRoutes(mikrotik))
        {
            if (!measure.Manual && measure.Last >= target.RouterUtc) return null;
            if (RosFacts.Ways(mikrotik) is { Count: > 0 } ways)
            {
                found.Good($"Weg ins Internet über {ways[0]}");
                Usual(ways[0], state, measure, found);
            }
            else found.Bad(SensorStatus.Error, "Das Internet ist getrennt");
            ip = mikrotik.One("cloud").Get("public-address") ?? target.Device?.Monitor?.PublicIp;
        }
        else if (target.Network)
        {
            var router = target.Data?.Tr064;
            if (router?.Connected == false) found.Bad(SensorStatus.Error, "Das Internet ist getrennt");
            if (router?.Connected == true) found.Good(router.ConnectedSeconds is { } s ? $"Verbunden seit {NetworkDeviceFormat.Duration(s)}" : "Verbunden");
            // Ohne TR-064 hilft die Adresse, mit der sich das überwachende Gerät im selben Netz meldet.
            ip = router?.ExternalIp ?? target.Device?.Monitor?.PublicIp;
        }
        else
        {
            ip = target.Agent?.PublicIp;
            var ways = (await target.RowsAsync("opn.gateways", ct)).Select(Gateway.From).ToList();
            foreach (var g in ways.Where(g => g.Down)) found.Bad(ways.Exists(o => o.Up) ? SensorStatus.Warning : SensorStatus.Error, $"Gateway {g.Name}: {g.State}");
            if (ways.Where(g => g.Up).ToList() is { Count: > 0 } up)
            {
                found.Good(up.Count == 1 ? $"Gateway {up[0].Name} erreichbar" : $"{up.Count} Gateways erreichbar");
                if (up.Where(g => g.Loss is not null).ToList() is { Count: > 0 } lossy) { var worst = lossy.MaxBy(g => g.Loss)!; found.Value("loss", worst.Loss!.Value, $"{Findings.N(worst.Loss.Value)} % Paketverlust über {worst.Name}"); }
                if (up.Where(g => g.Delay is not null).ToList() is { Count: > 0 } slow) { var worst = slow.MaxBy(g => g.Delay)!; found.Value("delay", worst.Delay!.Value, $"{Findings.N(worst.Delay.Value)} ms über {worst.Name}"); }
            }
            if (ways.Find(g => g.Default) is { } way) Usual(way.Name, state, measure, found);
        }
        if (ip is { Length: > 0 })
        {
            if (state.Ip is { } was && was != ip) (state.Before, state.Changed) = (was, measure.Now);
            state.Ip = ip;
            if (measure.Input.On("address") && state.Changed is { } then && measure.Now - then < TimeSpan.FromDays(1)) found.Bad(SensorStatus.Warning, $"Neue öffentliche Adresse {ip}, bisher {state.Before}");
            else found.Good($"öffentliche Adresse {ip}");
        }
        measure.Remember(state);
        return found.Reading("Das Gerät sagt nichts über seinen Internetzugang. Router brauchen dafür TR-064, Firewalls den Agent, MikroTik REST oder SSH.");
    }

    /// <summary>Meldet, wenn das Internet nicht über den üblichen Anschluss läuft. Üblich ist der, der einen Tag lang galt.</summary>
    private static void Usual(string way, State state, ServerMeasure measure, Findings found)
    {
        if (state.Way != way) (state.Way, state.WaySince) = (way, measure.Now);
        if (state.UsualWay is null || state.Way != state.UsualWay && measure.Now - state.WaySince > TimeSpan.FromDays(1)) state.UsualWay = state.Way;
        if (state.UsualWay != state.Way && measure.Input.On("failover")) found.Bad(SensorStatus.Warning, $"Das Internet läuft über {state.Way} statt über {state.UsualWay}");
    }

    private sealed record Gateway(string Name, string State, bool Down, bool Up, bool Default, double? Delay, double? Loss)
    {
        public static Gateway From(JsonElement row) => new(Rows.Text(row, "title"), Rows.Text(row, "state"), Rows.Text(row, "tone") == "bad", Rows.Text(row, "tone") is "ok" or "warn", Rows.Text(row, "default") is "Ja" or "true", Of(row, "delay"), Of(row, "loss"));
        private static double? Of(JsonElement row, string key) => Digits().Match(Rows.Text(row, key)) is { Success: true } m && double.TryParse(m.Value.Replace(',', '.'), CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}

internal static class Rows
{
    public static string Text(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Null => "", _ => v.ToString() } : "";
}

/// <summary>VPN-Tunnel einer Firewall. Ohne Namen zählen nur Verbindungen zwischen Standorten (IPsec), ein ausgeschaltetes Notebook ist kein Fehler.</summary>
public sealed class VpnSensor(ILogger<VpnSensor> logger) : WalkSensor
{
    public override string Id => "vpn";
    protected override string Missing => "Von diesem Gerät liegen keine VPN-Tunnel vor.";

    /// <summary>Eine Firebox nennt nur bestehende Tunnel, und statt eines Namens die Adresse der Gegenstelle (ab 0.109.0).</summary>
    protected override Task EvaluateAsync(SnmpReading r, ServerTarget target, ServerMeasure measure, Findings found, CancellationToken ct)
    {
        var peers = measure.Recall<WatchGuardPeers>();
        Firebox(WatchGuardFacts.Tunnels(r), measure.ReadUtc, peers, measure, found, line => logger.LogInformation("VPN {Device}: {Line}", target.Id, line));
        measure.Remember(peers);
        return Task.CompletedTask;
    }
    internal static void Firebox(IReadOnlyList<WatchGuardFacts.TunnelFact> tunnels, DateTimeOffset at, WatchGuardPeers peers, ServerMeasure measure, Findings found, Action<string> log)
    {
        peers.Note(tunnels, at, log);
        var lost = peers.Lost(tunnels, measure.Input.Text("names").Split([',', ';', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (tunnels.Count + lost.Count == 0) return;
        foreach (var (peer, _) in lost) found.Bad(SensorStatus.Error, $"{peer}: getrennt");
        (found.Values["down"], found.Values["up"]) = (lost.Count, tunnels.Count);
        found.Good(tunnels.Count == 1 ? $"{tunnels[0].Peer} verbunden" : $"{tunnels.Count} Tunnel verbunden");
    }

    public override async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var router = await target.RouterAsync(ct);
        if (router is null && target.Network && await target.WalkAsync(ct) is { } walk && WatchGuardFacts.Is(walk)) return await base.MeasureAsync(target, measure, ct);
        if (!measure.Manual && (router is null ? target.DataUtc : target.RouterUtc) is { } at && measure.Last >= at) return null;
        var all = router is not null ? [.. RosFacts.Tunnels(router).Select(t => (t.Name, t.Fixed, Tunnel: t.Other, t.State, t.Up))]
            : (await target.RowsAsync("opn.vpn", ct)).Select(r => (Name: Rows.Text(r, "title"), Fixed: Rows.Text(r, "kind").Contains("ipsec", StringComparison.OrdinalIgnoreCase), Tunnel: Rows.Text(r, "tunnel"), State: Rows.Text(r, "state"), Up: Rows.Text(r, "tone") == "ok")).ToList();
        if (all.Count == 0) return Readings.Missing(Missing);
        var names = measure.Input.Text("names").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var list = names.Length == 0 ? all.Where(v => v.Fixed).ToList() : [.. all.Where(v => names.Contains(v.Name, StringComparer.OrdinalIgnoreCase) || names.Contains(v.Tunnel, StringComparer.OrdinalIgnoreCase))];
        var found = new Findings(measure);
        foreach (var n in names.Where(n => !all.Exists(v => n.Equals(v.Name, StringComparison.OrdinalIgnoreCase) || n.Equals(v.Tunnel, StringComparison.OrdinalIgnoreCase)))) found.Bad(SensorStatus.Error, $"Den Tunnel {n} gibt es nicht");
        foreach (var v in list.Where(v => !v.Up)) found.Bad(SensorStatus.Error, $"{v.Name}: {(v.State.Length > 0 ? v.State : "getrennt")}");
        found.Values["down"] = list.Count(v => !v.Up);
        found.Values["up"] = all.Count(v => v.Up);
        if (list.Count > 0) found.Good(list.Count == 1 ? $"{list[0].Name} verbunden" : $"{list.Count} Tunnel verbunden");
        return found.Reading("Nenne im Check die Tunnel, die immer verbunden sein sollen. Von selbst zählen nur Verbindungen zwischen Standorten.");
    }
}

/// <summary>Dieselbe IP-Adresse bei zwei Geräten: Sie wechselt dann ständig die MAC-Adresse.</summary>
public sealed class AddressSensor : IServerSensor
{
    public string Id => "addresses";
    private const int Most = 4000;
    public sealed class Seen { public string Mac { get; set; } = ""; public List<string> Others { get; set; } = []; public List<long> Back { get; set; } = []; public long At { get; set; } }
    public sealed class State { public Dictionary<string, Seen> Ips { get; set; } = []; public DateTimeOffset? At { get; set; } }

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        List<(string Ip, string Mac)> list;
        DateTimeOffset? at;
        if (target.Network)
        {
            if (await target.RouterAsync(ct) is { } router && RosFacts.Hosts(router).Select(h => (h.Ip, h.Mac)).ToList() is { Count: > 0 } hosts) (at, list) = (target.RouterUtc, hosts);
            else (at, list) = (await target.WalkUtcAsync(ct), await target.WalkAsync(ct) is { } r ? [.. SnmpFacts.Neighbours(r)] : []);
        }
        else
        {
            var scan = await NetworkScans.LoadAsync(target.Db, target.Id, ct);
            at = scan?.Scan.FinishedUtc;
            list = [.. (scan?.Scan.Hosts ?? []).Where(h => h.Mac is not null).Select(h => (h.Ip, h.Mac!))];
        }
        if (at is null || list.Count == 0) return measure.Manual || measure.Last is null ? Readings.Missing(target.Network ? "Das Gerät nennt keine Nachbarn. Das können Router und Firewalls mit SNMP und MikroTik." : "Dafür braucht es einen Netzwerkscan auf diesem Gerät.") : null;
        var state = measure.Recall<State>();
        if (!measure.Manual && state.At >= at) return null;
        var now = measure.Now.ToUnixTimeSeconds();
        if (state.At != at)
            foreach (var (ip, mac) in list.Take(Most))
            {
                if (!state.Ips.TryGetValue(ip, out var s)) state.Ips[ip] = s = new() { Mac = mac };
                s.Back.RemoveAll(b => b < now - 86400);
                if (s.Mac != mac)
                {
                    // Neu vergeben ist eine Adresse, die einmal wechselt. Springt sie zurück, streiten sich zwei.
                    if (s.Others.Contains(mac)) s.Back.Add(now);
                    s.Others = [.. s.Others.Append(s.Mac).Where(m => m != mac).Distinct().TakeLast(3)];
                    s.Mac = mac;
                }
                s.At = now;
            }
        foreach (var old in state.Ips.Where(s => s.Value.At < now - 7 * 86400).Select(s => s.Key).ToList()) state.Ips.Remove(old);
        state.At = at;
        measure.Remember(state);
        var found = new Findings(measure);
        var fights = state.Ips.Where(s => s.Value.Back.Count > 0).ToList();
        foreach (var (ip, s) in fights) found.Bad(SensorStatus.Error, $"{ip} benutzen zwei Geräte: {s.Mac} und {s.Others.LastOrDefault()}");
        (found.Values["conflicts"], found.Values["known"]) = (fights.Count, list.Count);
        found.Good($"{list.Count} Adressen, keine doppelt");
        return found.Reading("");
    }
}

/// <summary>Sicherheit: fehlgeschlagene Anmeldungen, geänderte Einstellungen, unbekannte Geräte und unsichere Einstellungen.</summary>
public sealed class SecuritySensor : IServerSensor
{
    public string Id => "security";
    private static readonly TimeSpan Learns = TimeSpan.FromDays(7), Shows = TimeSpan.FromHours(24);
    public sealed class State { public string? Config { get; set; } public DateTimeOffset? ConfigAt { get; set; } public string? ConfigText { get; set; } public Dictionary<string, DateTimeOffset> Macs { get; set; } = []; public DateTimeOffset? Since { get; set; } }

    public async Task<SensorReading?> MeasureAsync(ServerTarget target, ServerMeasure measure, CancellationToken ct)
    {
        var (found, state) = (new Findings(measure), measure.Recall<State>());
        if (target.Data?.Load?.FailedLogins is { } failed) found.Value("logins", failed, failed == 1 ? "1 fehlgeschlagene Anmeldung in der letzten Stunde" : $"{failed} fehlgeschlagene Anmeldungen in der letzten Stunde", 0);

        if (!target.Network && (await target.RowsAsync(SystemAreas.FirewallHistory, ct)) is { Count: > 0 } history)
        {
            var newest = Rows.Text(history[0], "sha256");
            if (state.Config is { } was && was != newest) (state.ConfigAt, state.ConfigText) = (measure.Now, $"{Rows.Text(history[0], "title")} ({Rows.Text(history[0], "account")})");
            state.Config = newest;
            if (measure.Input.On("config") && measure.Now - state.ConfigAt < Shows) found.Bad(SensorStatus.Warning, $"Einstellungen geändert: {state.ConfigText}");
            else found.Good("Einstellungen unverändert");
        }

        if (target.Network && await target.Db.MikroTikBackups.Where(b => b.DeviceId == target.Id).OrderByDescending(b => b.AtUtc).Select(b => new { b.Sha256, b.AtUtc }).FirstOrDefaultAsync(ct) is { } backup)
        {
            if (state.Config is { } was && was != backup.Sha256) state.ConfigAt = backup.AtUtc;
            state.Config = backup.Sha256;
            if (measure.Input.On("config") && measure.Now - state.ConfigAt < Shows) found.Bad(SensorStatus.Warning, "Einstellungen geändert, die Unterschiede stehen beim MikroTik unter „Sicherungen“");
            else found.Good("Einstellungen unverändert");
        }

        var macs = await MacsAsync(target, ct);
        if (macs.Count > 0)
        {
            state.Since ??= measure.Now;
            var learned = measure.Now - state.Since >= Learns;
            foreach (var (mac, name) in macs)
            {
                if (!state.Macs.TryGetValue(mac, out var first)) state.Macs[mac] = first = learned ? measure.Now : DateTimeOffset.UnixEpoch;
                // Handys wechseln ihre Adresse von selbst, sie sind nicht zu erkennen.
                if (measure.Input.On("unknown") && measure.Now - first < Shows && !Random(mac)) found.Bad(SensorStatus.Warning, $"Neues Gerät im Netz: {name}");
            }
            if (state.Macs.Count > 5000) state.Macs = state.Macs.Where(m => macs.ContainsKey(m.Key)).ToDictionary();
            if (measure.Input.On("unknown")) found.Good(learned ? "keine neuen Geräte im Netz" : "lernt noch, welche Geräte ins Netz gehören");
        }
        measure.Remember(state);

        if (measure.Input.On("insecure"))
        {
            var (weak, asked) = await WeakAsync(target, ct);
            foreach (var text in weak) found.Bad(SensorStatus.Warning, text);
            found.Values["weak"] = weak.Count;
            if (weak.Count == 0 && asked) found.Good("keine unsichere Einstellung gefunden");
        }
        return found.Reading("Über dieses Gerät liegt noch nichts zur Sicherheit vor.");
    }

    private static bool Random(string mac) => byte.TryParse(mac.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b) && (b & 2) != 0;

    private static async Task<Dictionary<string, string>> MacsAsync(ServerTarget target, CancellationToken ct)
    {
        Dictionary<string, string> list = new(StringComparer.OrdinalIgnoreCase);
        void Add(string? mac, string? name, string? ip) { if (mac is { Length: 17 }) list.TryAdd(mac.ToUpperInvariant().Replace('-', ':'), string.Join(", ", new[] { name, ip, mac }.Where(t => !string.IsNullOrEmpty(t)))); }
        if (target.Network)
        {
            foreach (var h in target.Data?.Tr064?.Hosts ?? []) Add(h.Mac, h.Name, h.Ip);
            if (await target.RouterAsync(ct) is { } router) foreach (var (ip, mac, name) in RosFacts.Hosts(router)) Add(mac, name, ip);
            if (await target.WalkAsync(ct) is { } r) foreach (var (ip, mac) in SnmpFacts.Neighbours(r)) Add(mac, null, ip);
        }
        else foreach (var h in (await NetworkScans.LoadAsync(target.Db, target.Id, ct))?.Scan.Hosts ?? []) Add(h.Mac, h.Name, h.Ip);
        return list;
    }

    /// <summary>Was an der Einrichtung des Geräts leicht anzugreifen ist, soweit Bastion es von innen sieht.</summary>
    private static async Task<(List<string> Weak, bool Asked)> WeakAsync(ServerTarget target, CancellationToken ct)
    {
        List<string> weak = [];
        if (!target.Network)
        {
            if (await target.SnapshotAsync(AgentActions.SystemPorts, ct) is not { } json) return (weak, false);
            try { if (JsonSerializer.Deserialize<List<OpenPortDto>>(json, JsonSerializerOptions.Web)?.Exists(p => p is { Protocol: "tcp" or "TCP", Port: 23, Local: false }) == true) weak.Add("Telnet ist offen, Kennwörter gehen unverschlüsselt durchs Netz"); }
            catch (JsonException) { }
            return (weak, true);
        }
        if (target.Device is not { } device) return (weak, false);
        if (device is { Snmp: true, Monitor: not null } && target.Services.GetRequiredService<NetworkDeviceSecrets>().Target(device, true).Snmp is { Community: { } community } && community.ToLowerInvariant() is "public" or "private") weak.Add($"SNMP benutzt die Community „{community}“, die jeder kennt");
        if (device.MonitorId is { } monitor && (await NetworkScans.LoadAsync(target.Db, monitor, ct))?.Scan.Hosts.FirstOrDefault(h => h.Ip == (device.Ip ?? device.Host)) is { } host && host.Ports.Contains(23)) weak.Add("Telnet ist offen, Kennwörter gehen unverschlüsselt durchs Netz");
        if (await target.RouterAsync(ct) is { } router) weak.AddRange(RosFacts.Weak(router));
        foreach (var f in target.Data?.Tr064?.Features?.Forwards?.Where(f => f.Enabled && f.InternalPort is 22 or 23 or 80 or 443 or 445 or 3389 or 5900 or 8291) ?? [])
            if (f.Client == (device.Ip ?? device.Host) || f.InternalPort is 23 or 445 or 3389 or 5900 or 8291) weak.Add($"Port {f.ExternalPort} ist aus dem Internet offen und führt zu {f.Client}:{f.InternalPort}");
        return (weak, true);
    }
}
