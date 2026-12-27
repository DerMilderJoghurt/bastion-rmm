using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.NetworkDevices.MikroTik;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

using Rows = List<Dictionary<string, string>>;

/// <summary>
/// Zwei nachgespielte MikroTik-Router (ab 0.83.0). Sie beantworten Abfragen und führen die gängigen Befehle aus, deshalb lassen sich Regeln anlegen, ändern und löschen wie an einem echten.
/// Was sie nicht kennen, nehmen sie an, ohne dass etwas passiert.
/// </summary>
internal static partial class DemoMikroTik
{
    public const string Certificate = "SHA256:DEMODEMODEMODEMODEMODEMODEMODEMODEMODEMODEM", HostKey = "ssh-rsa SHA256:DemoRouterDemoRouterDemoRouterDemoRouterDem", User = "bastion", Password = "beispiel-router";
    private const string Software = "SSH-2.0-ROSSSH";

    /// <summary>Ein Router mit seinen Einstellungen. Alles, was sich darin ändert, hält bis zum Zurücksetzen der Demo.</summary>
    private sealed class Box(string host, int site, Dictionary<string, Rows> areas, (string Name, long Mean)[] traffic)
    {
        public string Host => host;
        public int Site => site;
        public Dictionary<string, Rows> Areas => areas;
        public (string Name, long Mean)[] Traffic => traffic;
        public DateTimeOffset Boot { get; set; } = DateTimeOffset.UtcNow.AddDays(-23).AddHours(-7 * site);
        public int Next { get; set; } = 0x100;
    }

    private static readonly ConcurrentDictionary<string, Box> Boxes = new();
    public static void Reset() => Boxes.Clear();

    public static string HotelHost => "10.23.10.1";
    public static string StoreHost => "10.21.10.1";
    private static Box? Find(string host) => host == HotelHost ? Boxes.GetOrAdd(host, _ => Hotel()) : host == StoreHost ? Boxes.GetOrAdd(host, _ => Store()) : null;

    // ---- Antworten ----
    public static RestAnswer Answer(RestOrder order, DateTimeOffset now)
    {
        // RouterOS 6 kennt kein REST.
        if (order.Host == StoreHost) return new(SshStates.Unreachable, "Dort antwortet nichts auf HTTPS.", null, null, []);
        if (Find(order.Host) is not { } box) return new(SshStates.Unreachable, "Das Gerät ist über REST nicht erreichbar.", null, null, []);
        if (order.Access.Certificate is { } known && known != Certificate) return new(SshStates.HostKey, "Das Gerät zeigt ein anderes Zertifikat als bisher. Bastion hat sich nicht angemeldet.", order.Host, Certificate, []);
        if (order.Access.Password != Password) return new(SshStates.Login, "Benutzer oder Kennwort stimmt nicht.", order.Host, Certificate, []);
        lock (box) return new(SshStates.Ok, "", order.Host, Certificate, [.. order.Calls.Select(c => Call(box, c, now))]);
    }

    /// <returns>null = unter dieser Adresse ist kein MikroTik.</returns>
    public static SshAnswer? Answer(SshOrder order, DateTimeOffset now)
    {
        if (Find(order.Host) is not { } box) return null;
        if (order.Access.HostKey is { } known && known != HostKey) return new(SshStates.HostKey, "Das Gerät zeigt einen anderen SSH-Schlüssel als bisher. Bastion hat sich nicht angemeldet.", order.Host, HostKey, Software, []);
        if (order.Access.Password != Password && order.Access.PrivateKey is null) return new(SshStates.Login, "Benutzer oder Kennwort stimmt nicht.", order.Host, HostKey, Software, []);
        lock (box) return new(SshStates.Ok, "", order.Host, HostKey, Software, [.. order.Steps.Select(s => new SshStepResult(Console(box, s.Text, now), 0))]);
    }

    private static readonly Dictionary<string, RosQuery> Queries = RosCatalog.Regular.Select(q => q.Query).Concat([RosCatalog.Find("log")!.Query, RosCatalog.Find("files")!.Query]).DistinctBy(Ros.Cli).ToDictionary(Ros.Cli);
    private static readonly Dictionary<string, RosMonitor> Monitors = RosMonitor.All.ToDictionary(m => m.Cli);

    private static string Console(Box box, string text, DateTimeOffset now)
    {
        static string Line(string first, IEnumerable<string> values) => Ros.Row + first + string.Concat(values.Select(v => Ros.Column + v)) + "\n";
        if (Queries.GetValueOrDefault(text) is { } q) return Read(box, q.Path, now) is not { } rows ? "bad command name " + q.Path.Split(' ')[^1] : string.Concat(rows.Select(r => Line(q.Single ? "" : r.GetValueOrDefault(".id", ""), q.Props.Select(p => r.GetValueOrDefault(p, "")))));
        if (Monitors.GetValueOrDefault(text) is { } m) return string.Concat((box.Areas.GetValueOrDefault(m.Key) ?? []).Select(r => Line(r["name"], m.Props.Select(p => r.GetValueOrDefault(p, "")))));
        return Run(box, text, now);
    }

    private static RestResult Call(Box box, RestCall call, DateTimeOffset now)
    {
        if (call.Path == "/rest/execute")
        {
            var script = JsonDocument.Parse(call.Body ?? "{}").RootElement.GetProperty("script").GetString()!;
            return new(200, JsonSerializer.Serialize(new Dictionary<string, string> { ["ret"] = Run(box, script, now) }));
        }
        var (path, query) = call.Path.Split('?') is [var p, var q] ? (p, q) : (call.Path, "");
        path = path[RestCalls.Prefix.Length..].Replace('/', ' ');
        if (RosMonitor.All.FirstOrDefault(m => path == m.Path + " monitor") is { } monitor) return new(200, JsonSerializer.Serialize(box.Areas.GetValueOrDefault(monitor.Key) ?? []));
        if (Read(box, path, now) is not { } rows) return new(400, """{"error":400,"message":"Bad Request","detail":"no such command"}""");
        var wanted = query.Split('=') is [_, var list] ? list.Split(',').ToHashSet() : null;
        var some = rows.Select(r => r.Where(v => wanted is null || wanted.Contains(v.Key)).ToDictionary()).ToList();
        return new(200, RosCatalog.Singles.Values.Any(s => s.Path == path) && path != "system health" ? JsonSerializer.Serialize(some.FirstOrDefault() ?? []) : JsonSerializer.Serialize(some));
    }

    private static string? KeyOf(string path) => RosCatalog.All.FirstOrDefault(a => a.Path == path)?.Key ?? (path == "system health" ? "health" : RosCatalog.Singles.FirstOrDefault(s => s.Value.Path == path).Key);

    /// <summary>Was in einem Menü steht. Zähler und Zeiten laufen weiter.</summary>
    private static Rows? Read(Box box, string path, DateTimeOffset now)
    {
        if (KeyOf(path) is not { } key || box.Areas.GetValueOrDefault(key) is not { } rows) return null;
        if (key == "resource")
        {
            var busy = 9 + now.Minute % 11;
            (rows[0]["uptime"], rows[0]["cpu-load"], rows[0]["free-memory"]) = (Time(now - box.Boot), busy.ToString(CultureInfo.InvariantCulture), (long.Parse(rows[0]["total-memory"], CultureInfo.InvariantCulture) * (100 - 31 - busy / 3) / 100).ToString(CultureInfo.InvariantCulture));
        }
        if (key == "clock") (rows[0]["date"], rows[0]["time"]) = ($"{now.ToLocalTime():yyyy-MM-dd}", $"{now.ToLocalTime():HH:mm:ss}");
        if (key == "interfaces")
            foreach (var (name, i) in box.Traffic.Select((t, i) => (t.Name, i)))
                if (rows.Find(r => r["name"] == name) is { } row) (row["rx-byte"], row["tx-byte"]) = (DemoNetworkDevices.Bytes(box.Traffic[i].Mean, i, now).ToString(CultureInfo.InvariantCulture), DemoNetworkDevices.Bytes(box.Traffic[i].Mean / 3, i + 5, now).ToString(CultureInfo.InvariantCulture));
        return rows;
    }

    private static string Time(TimeSpan t) => $"{(t.Days >= 7 ? $"{t.Days / 7}w" : "")}{(t.Days % 7 > 0 ? $"{t.Days % 7}d" : "")}{t.Hours}h{t.Minutes}m{t.Seconds}s";

    // ---- Befehle ----
    [GeneratedRegex(@"else=\{(.*):put kept\}", RegexOptions.Singleline)] private static partial Regex Kept();
    [GeneratedRegex(@"^/?([a-z0-9 -]+?) (add|set|remove|move|make-static)\b ?(.*)$", RegexOptions.Singleline)] private static partial Regex Change();

    private static string Run(Box box, string script, DateTimeOffset now)
    {
        var output = new StringBuilder();
        string? made = null;
        void Do(string text)
        {
            foreach (var part in Split(text))
            {
                var c = part.Trim();
                if (c.StartsWith(":if", StringComparison.Ordinal) && Kept().Match(c) is { Success: true } kept) { Do(kept.Groups[1].Value); output.Append("kept\n"); }
                else if (c.StartsWith(":local n [", StringComparison.Ordinal)) made = Apply(box, c[10..^1]);
                else if (c.StartsWith(":put (\"id=\"", StringComparison.Ordinal)) output.Append("id=").Append(made).Append('\n');
                else if (c.StartsWith(":local f [:parse ", StringComparison.Ordinal)) Do(Plain(c[17..^1]));
                else if (c.StartsWith(":put \"", StringComparison.Ordinal)) output.Append(Plain(c[5..])).Append('\n');
                else if (c.StartsWith("/export", StringComparison.Ordinal)) output.Append(Export(box, now));
                else if (c.StartsWith("/ping ", StringComparison.Ordinal)) output.Append(Ping(Args(c[6..])[0].Key));
                else if (c.StartsWith("/tool traceroute", StringComparison.Ordinal)) output.Append(Trace(Args(c[17..])[0].Key));
                else if (c.StartsWith(":put [:resolve", StringComparison.Ordinal)) output.Append("192.0.2.80\n");
                else if (c.StartsWith("/tool torch", StringComparison.Ordinal)) output.Append(Torch(box));
                else if (c.StartsWith("/interface wifi scan", StringComparison.Ordinal) || c.StartsWith("/interface wireless scan", StringComparison.Ordinal)) output.Append(Scan);
                else if (c.StartsWith("/system reboot", StringComparison.Ordinal)) box.Boot = now;
                else if (c.StartsWith("/system package update install", StringComparison.Ordinal))
                {
                    var next = box.Areas["update"][0]["latest-version"];
                    (box.Areas["resource"][0]["version"], box.Areas["update"][0]["installed-version"], box.Areas["update"][0]["status"], box.Areas["routerboard"][0]["upgrade-firmware"], box.Boot) = (next, next, "System is already up to date", next, now);
                }
                else if (c.StartsWith("/system routerboard upgrade", StringComparison.Ordinal)) box.Areas["routerboard"][0]["current-firmware"] = box.Areas["routerboard"][0]["upgrade-firmware"];
                else Apply(box, c.Replace("$n", made, StringComparison.Ordinal));
            }
        }
        Do(script);
        return output.ToString();
    }

    /// <returns>Nummer des neuen Eintrags.</returns>
    private static string? Apply(Box box, string command)
    {
        if (Change().Match(command) is not { Success: true } m || KeyOf(m.Groups[1].Value) is not { } key || box.Areas.GetValueOrDefault(key) is not { } rows) return null;
        var args = Args(m.Groups[3].Value);
        void Fill(Dictionary<string, string> row, IEnumerable<KeyValuePair<string, string?>> values)
        {
            foreach (var (name, value) in values.Where(v => v.Value is not null || v.Key.StartsWith('!')))
                if (name.StartsWith('!') || value!.Length == 0) row.Remove(name.TrimStart('!'));
                else if (name is not ("password" or "place-before" or "preshared-key" or "security.passphrase")) row[name] = name == "disabled" ? value is "yes" or "true" ? "true" : "false" : value;
        }
        if (m.Groups[2].Value == "add")
        {
            if (args.Exists(a => a is { Key: "name", Value: RosPlans.Guard })) return null;
            var row = new Dictionary<string, string> { [".id"] = $"*{box.Next++:X}", ["disabled"] = "false" };
            Fill(row, args);
            var at = args.Find(a => a.Key == "place-before").Value is { } before ? rows.FindIndex(r => r.GetValueOrDefault(".id") == before) : -1;
            rows.Insert(at < 0 ? rows.Count : at, row);
            return row[".id"];
        }
        if (RosCatalog.All.All(a => a.Key != key)) { Fill(rows[0], args); return null; }
        var ids = args.Count > 0 && args[0].Value is null ? args[0].Key.Split(',') : [];
        var mine = rows.Where(r => ids.Contains(r.GetValueOrDefault(".id")) || ids.Contains(r.GetValueOrDefault("name"))).ToList();
        switch (m.Groups[2].Value)
        {
            case "set": foreach (var r in mine) Fill(r, args.Skip(1)); break;
            case "remove": rows.RemoveAll(mine.Contains); break;
            case "make-static": foreach (var r in mine) r["dynamic"] = "false"; break;
            case "move" when mine is [var moved]:
                rows.Remove(moved);
                var to = args.Find(a => a.Key == "destination").Value is { } next ? rows.FindIndex(r => r.GetValueOrDefault(".id") == next) : -1;
                rows.Insert(to < 0 ? rows.Count : to, moved);
                break;
        }
        return null;
    }

    /// <summary>Trennt an ; und am Zeilenende, aber nicht in Texten und Klammern.</summary>
    private static List<string> Split(string text)
    {
        var list = new List<string>();
        int depth = 0, from = 0;
        var quoted = false;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ';';
            if (quoted) { if (c == '\\') i++; else if (c == '"') quoted = false; if (i < text.Length) continue; }
            if (c == '"') quoted = true;
            else if (c is '{' or '[' or '(') depth++;
            else if (c is '}' or ']' or ')') depth--;
            else if (i >= text.Length || c is ';' or '\n' && depth == 0) { if (from < Math.Min(i, text.Length) && text[from..Math.Min(i, text.Length)].Trim() is { Length: > 0 } part) list.Add(part); from = i + 1; }
        }
        return list;
    }

    [GeneratedRegex(@"([^\s=""]+)(?:=(""(?:[^""\\]|\\.)*""|\S*))?|""((?:[^""\\]|\\.)*)""", RegexOptions.Singleline)] private static partial Regex Arg();
    /// <summary>Wörter ohne = stehen mit null als Wert da.</summary>
    private static List<KeyValuePair<string, string?>> Args(string text) => [.. Arg().Matches(text).Select(m => KeyValuePair.Create(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value, m.Groups[2].Success ? Plain(m.Groups[2].Value) : null))];

    /// <summary>Das Gegenstück zu <see cref="Ros.Quote"/>.</summary>
    private static string Plain(string text)
    {
        if (!text.StartsWith('"')) return text;
        var bytes = new List<byte>();
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] != '\\') { bytes.AddRange(Encoding.UTF8.GetBytes(text[i].ToString())); continue; }
            i++;
            if (text[i] is 'n' or 'r' or 't') bytes.Add(text[i] switch { 'n' => 10, 'r' => 13, _ => 9 });
            else if (i + 1 < text.Length && byte.TryParse(text.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) { bytes.Add(b); i++; }
            else bytes.Add((byte)text[i]);
        }
        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>Alle Einstellungen als Befehle, wie der Router sie selbst ausgibt.</summary>
    private static string Export(Box box, DateTimeOffset now)
    {
        var text = new StringBuilder($"# {now.ToLocalTime():yyyy-MM-dd HH:mm:ss} by RouterOS {box.Areas["resource"][0]["version"]}\n# model = {box.Areas["routerboard"][0]["model"]}\n");
        foreach (var area in RosCatalog.All.Where(a => a.Key is not ("interfaces" or "arp" or "ppp-active" or "hotspot-active" or "sessions" or "packages")))
        {
            var rows = (box.Areas.GetValueOrDefault(area.Key) ?? []).Where(r => r.GetValueOrDefault("dynamic") != "true").ToList();
            var fields = area.Fields.Where(f => f is { Edit: true } && f.Kind != "secret").Select(f => f.Key).ToList();
            if (rows.Count == 0 || fields.Count == 0) continue;
            text.Append('/').Append(area.Path).Append('\n');
            foreach (var r in rows)
                text.Append(area.Add ? "add" : $"set {r.GetValueOrDefault("name")}").Append(string.Concat(fields.Where(r.ContainsKey).Select(f => $" {f}={(r[f].All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '/' or ',' or ':') ? r[f] : Ros.Quote(r[f]))}")))
                    .Append(r.GetValueOrDefault("disabled") == "true" ? " disabled=yes\n" : "\n");
        }
        foreach (var form in RosCatalog.Forms.Where(f => f.Key != "update" && box.Areas.ContainsKey(f.Key)))
            if (string.Concat(form.Fields.Where(f => f.Edit && box.Areas[form.Key][0].ContainsKey(f.Key)).Select(f => $" {f.Key}={Ros.Quote(box.Areas[form.Key][0][f.Key])}")) is { Length: > 0 } set) text.Append('/').Append(form.Path).Append("\nset").Append(set).Append('\n');
        return text.ToString();
    }

    private static string Ping(string host) => "  SEQ HOST                                     SIZE TTL TIME       STATUS\n" + string.Concat(Enumerable.Range(0, 5).Select(i => $"    {i} {host,-40}   56  58 {9 + i * 7 % 4}ms{211 + i * 137}us\n")) + "    sent=5 received=5 packet-loss=0% min-rtt=9ms211us avg-rtt=10ms612us max-rtt=12ms348us\n";
    private static string Trace(string host) => $"Columns: ADDRESS, LOSS, SENT, LAST, AVG, BEST, WORST\n#  ADDRESS         LOSS  SENT  LAST    AVG   BEST  WORST\n1  198.51.100.1    0%       1  4.1ms   4.1    4.1    4.1\n2  192.0.2.129     0%       1  8.7ms   8.7    8.7    8.7\n3  {host,-14}  0%       1  10.3ms  10.3  10.3   10.3\n";
    private static string Torch(Box box) => $"Columns: MAC-PROTOCOL, SRC-ADDRESS, DST-ADDRESS, TX, RX\nMAC-PROTOCOL  SRC-ADDRESS          DST-ADDRESS          TX         RX\nip            10.{20 + box.Site}.10.70:51822     192.0.2.80:443       1240.3kbps  38.2Mbps\nip            10.{20 + box.Site}.10.71:49210     192.0.2.91:443        310.8kbps   9.4Mbps\nip            10.{20 + box.Site}.10.12:5060      192.0.2.45:5060        88.0kbps  86.4kbps\n";
    private const string Scan = "Columns: ADDRESS, SSID, CHANNEL, SECURITY, SIGNAL\nADDRESS            SSID              CHANNEL        SECURITY  SIGNAL\n02:00:5E:AA:00:01  Cafe Nachbar      2437/ax/Ce     wpa2-psk     -71\n02:00:5E:AA:00:02  Stadtnetz         2412/n         open         -78\n02:00:5E:AA:00:03  Beispielnetz 5G   5180/ax/Ceee   wpa3-psk     -83\n";

    // ---- NetFlow ----
    /// <summary>Verkehr der letzten halben Minute als NetFlow 5, so wie ihn der Router schickt.</summary>
    public static FlowAnswer Flows(string sources, DateTimeOffset now)
    {
        if (Boxes.Values.Concat([Find(HotelHost)!]).DistinctBy(b => b.Host).FirstOrDefault(b => sources.Split(',').Contains(b.Host)) is not { } box) return new([]);
        return Flows(box.Host, box.Site, now);
    }

    public static FlowAnswer Flows(string from, int site, DateTimeOffset now)
    {
        var flows = Shares(site).SelectMany(s => new (string From, string To, int Port, bool Reply, long Bytes)[] { (s.Peer, s.Ip, s.Port, true, Bytes(s.Mean, s.Seed, now)), (s.Ip, s.Peer, s.Port, false, Bytes(s.Mean / 6, s.Seed + 5, now)) }).Where(f => f.Bytes > 0).ToList();
        var packet = new byte[24 + 48 * flows.Count];
        BinaryPrimitives.WriteUInt16BigEndian(packet, 5);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)flows.Count);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), (uint)now.ToUnixTimeSeconds());
        for (var i = 0; i < flows.Count; i++)
        {
            var f = flows[i];
            var r = packet.AsSpan(24 + 48 * i, 48);
            IPAddress.Parse(f.From).TryWriteBytes(r, out _);
            IPAddress.Parse(f.To).TryWriteBytes(r[4..], out _);
            BinaryPrimitives.WriteUInt32BigEndian(r[16..], (uint)(f.Bytes / 1200 + 1));
            BinaryPrimitives.WriteUInt32BigEndian(r[20..], (uint)Math.Min(f.Bytes, uint.MaxValue));
            BinaryPrimitives.WriteUInt16BigEndian(r[32..], (ushort)(f.Reply ? f.Port : 40000 + i));
            BinaryPrimitives.WriteUInt16BigEndian(r[34..], (ushort)(f.Reply ? 40000 + i : f.Port));
            r[38] = (byte)(f.Port is 443 or 993 ? 6 : 17);
        }
        return new([new(from, now.ToUnixTimeSeconds(), Convert.ToBase64String(packet))]);
        static long Bytes(long mean, int seed, DateTimeOffset at) => (long)Math.Max(0, DemoNetworkDevices.Rate(mean, seed, at) / 8 * 30);
    }

    /// <summary>Gästenetz: am Hotel VLAN 30, hinter der OPNsense VLAN 40.</summary>
    private static int Guest(int site) => site == 5 ? 40 : 30;
    private static (string Ip, string Peer, int Port, long Mean, int Seed)[] Shares(int site) =>
    [
        ($"10.{20 + site}.10.70", "192.0.2.80", 443, 34_000_000, 1), ($"10.{20 + site}.10.71", "192.0.2.91", 443, 11_000_000, 2), ($"10.{20 + site}.10.12", "192.0.2.45", 5060, 180_000, 3), ($"10.{20 + site}.10.11", "192.0.2.33", 993, 2_400_000, 4),
        ($"10.{20 + site}.{Guest(site)}.21", "192.0.2.80", 443, 22_000_000, 5), ($"10.{20 + site}.{Guest(site)}.34", "192.0.2.119", 3478, 6_500_000, 6), ($"10.{20 + site}.{Guest(site)}.40", "192.0.2.80", 443, 8_000_000, 7),
    ];

    public static FlowSlice Slice(int site, DateTimeOffset at)
    {
        var rows = Shares(site).Select(s => (s.Ip, s.Peer, App: s.Port switch { 443 => "HTTPS", 993 => "E-Mail (IMAP)", 5060 => "Telefonie (SIP)", _ => "Telefonie und Video" }, Down: (long)Math.Max(0, DemoNetworkDevices.Rate(s.Mean, s.Seed, at) / 8 * 300), Up: (long)Math.Max(0, DemoNetworkDevices.Rate(s.Mean / 6, s.Seed + 5, at) / 8 * 300))).ToList();
        List<FlowPart> By(Func<(string Ip, string Peer, string App, long Down, long Up), string> key) => [.. rows.GroupBy(key).Select(g => new FlowPart(g.Key, g.Sum(r => r.Down + r.Up))).OrderByDescending(p => p.Bytes)];
        return new(rows.Sum(r => r.Down), rows.Sum(r => r.Up), [.. rows.Select(r => new FlowHost(r.Ip, r.Down, r.Up)).OrderByDescending(h => h.Down)], By(r => r.App), By(r => r.Peer));
    }

    // ---- Anlegen ----
    public static IEnumerable<NetworkDevices.TrafficRate> Rates(string host, DateTimeOffset at) => Find(host)!.Traffic.Select((t, i) => new NetworkDevices.TrafficRate(NetworkDevices.SshText.Index(t.Name), (long)DemoNetworkDevices.Rate(t.Mean, i, at), (long)DemoNetworkDevices.Rate(t.Mean / 3, i + 5, at)));

    public static SshReading Read(string host, DateTimeOffset now)
    {
        var box = Find(host)!;
        lock (box)
        {
            var all = RosCatalog.Regular.Where(q => box.Areas.ContainsKey(q.Key)).ToDictionary(q => q.Key, q => Read(box, q.Query.Path, now)!);
            foreach (var m in RosMonitor.All) if (box.Areas.GetValueOrDefault(m.Key) is { } rows) all[m.Key] = rows;
            return RouterOsSystem.Read(all, now)!;
        }
    }

    public static async Task AddAsync(IServiceProvider services, BastionDbContext db, NetworkDeviceEntity device, DateTimeOffset now, string staff)
    {
        var box = Find(device.Host)!;
        await MikroTikState.StoreAsync(db, device.Id, Read(device.Host, now).Router!, device.Rest ? "rest" : "ssh", now, false, default);
        var row = db.MikroTiks.Local.First(m => m.DeviceId == device.Id);
        (row.BackupCheckedUtc, row.Flow, row.FlowUtc) = (now.AddHours(-5), device.Rest, device.Rest ? now : null);
        var backups = services.GetRequiredService<RosBackups>();
        var text = Export(box, now);
        // Frühere Stände: vor der letzten Portfreigabe und mit offenem Telnet.
        var older = string.Join('\n', text.Split('\n').Where(l => !l.Contains("Kamera", StringComparison.Ordinal)));
        db.MikroTikBackups.AddRange(backups.Make(device.Id, now.AddDays(-46), older.Replace("set telnet disabled=yes", "set telnet", StringComparison.Ordinal).Replace("set telnet port=23 disabled=yes", "set telnet port=23", StringComparison.Ordinal), row.Version, "Täglich", null, 48_128),
            backups.Make(device.Id, now.AddDays(-19), older, row.Version, "Vor: NAT und Portfreigaben: „Kamera Parkplatz“ angelegt", staff, 48_640), backups.Make(device.Id, now.AddDays(-18).AddHours(-4), text, row.Version, "Täglich", null, 49_152));
        if (device.Rest) for (var at = now.AddDays(-3); at < now; at = at.AddMinutes(5)) db.MikroTikFlows.Add(new() { DeviceId = device.Id, AtUtc = at, DataJson = JsonSerializer.Serialize(Slice(box.Site, at)) });
    }

    /// <summary>Vorlagen und zwei erledigte Aufträge.</summary>
    public static void AddRuns(BastionDbContext db, IReadOnlyList<NetworkDeviceEntity> routers, DateTimeOffset now, string staff)
    {
        var clock = RosSamples.Shipped[1];
        db.MikroTikTemplates.AddRange(
            new() { Id = clock.Id, Name = clock.Name, Description = clock.Description, Script = clock.Body.Replace("{{Zeitzone}}", "Europe/Berlin", StringComparison.Ordinal), UpdatedUtc = now.AddDays(-20), UpdatedBy = staff },
            new() { Id = DemoData.Id("mikrotik:Kontakt"), Name = "Kontakt am Router eintragen", Description = "Damit vor Ort jeder sieht, wer zuständig ist", Script = "/snmp set contact=\"{{Kontakt}}\" location=\"{{standort}}\"", UpdatedUtc = now.AddDays(-12), UpdatedBy = staff });
        void Run(string kind, string title, double days, string? script, Func<NetworkDeviceEntity, int, RunItem> item) => db.MikroTikRuns.Add(new()
        {
            Id = DemoData.Id("mikrotik-run:" + title), Kind = kind, Title = title, CreatedUtc = now.AddDays(-days), CreatedBy = staff, EndedUtc = now.AddDays(-days).AddMinutes(24), State = "done",
            PlanJson = JsonSerializer.Serialize(new RunPlan([.. routers.Select(item)], script)),
        });
        Run("script", RosSamples.All[0].Name, 19.2, RosSamples.All[0].Script, (d, i) => new(d.Id, d.Name, i + 1, "done", AtUtc: now.AddDays(-19.2).AddMinutes(2 + i * 11)));
        Run("update", "RouterOS aktualisieren", 41, null, (d, i) => new(d.Id, d.Name, i + 1, "done", null, i == 0 ? "6.49.17" : "7.19.4", i == 0 ? "6.49.18" : "7.20.4", now.AddDays(-41).AddMinutes(4 + i * 13)));
    }

    // ---- Einstellungen ----
    private static Rows Table(string rows)
    {
        var n = 1;
        return [.. rows.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l =>
        {
            var row = Args(l).ToDictionary(a => a.Key, a => a.Value!);
            row[".id"] = $"*{n++:X}";
            row.TryAdd("disabled", "false");
            return row;
        })];
    }
    private static Rows Single(string row) => [Args(row).ToDictionary(a => a.Key, a => a.Value!)];

    private static string Leases(int site) => string.Join('\n', DemoMachine.All().Where(m => m.Site == site && m.Online).Select(m => $"address={m.Ip} mac-address={m.MacAddress} host-name={m.Name} server=lan status=bound expires-after=7h12m last-seen=2m11s dynamic={(m.IsServer ? "false" : "true")}"
        + (m.IsServer ? $" comment=\"{m.Name}\"" : "")));
    private static string Arps(int site) => string.Join('\n', DemoMachine.All().Where(m => m.Site == site && m.Online).Select(m => $"address={m.Ip} mac-address={m.MacAddress} interface=bridge status=reachable dynamic=true"));
    private static string Hosts(int site, params string[] ports) => string.Join('\n', DemoMachine.All().Where(m => m.Site == site && m.Online).Select((m, i) => $"mac-address={m.MacAddress} on-interface={ports[i % ports.Length]} bridge=bridge local=false age=1m2s"));

    private const string Policies = "ssh,read,test,write,policy,reboot,sensitive,ftp,api,rest-api,!local,!telnet,!winbox,!password,!web,!sniff,!romon";
    private const string Filter = """
        chain=input action=accept connection-state=established,related,untracked comment="Bestehende Verbindungen" bytes=48213377120 packets=61822133
        chain=input action=drop connection-state=invalid comment="Ungültige Pakete" bytes=2218032 packets=31240
        chain=input action=accept protocol=icmp comment="Ping erlauben" bytes=18822200 packets=224012
        chain=input action=accept protocol=udp dst-port=13231 comment="WireGuard" bytes=9120334 packets=61022
        chain=input action=drop in-interface-list=!LAN comment="Router von außen dicht" bytes=61220318 packets=1033128
        chain=forward action=fasttrack-connection connection-state=established,related comment="Fasttrack" bytes=1822133771204 packets=1408221330
        chain=forward action=accept connection-state=established,related,untracked comment="Bestehende Verbindungen" bytes=212337712041 packets=188221330
        chain=forward action=drop connection-state=invalid comment="Ungültige Pakete" bytes=8120032 packets=120334
        chain=forward action=drop in-interface=gaeste out-interface-list=!WAN comment="Gäste nur ins Internet" bytes=3120334 packets=48210
        chain=forward action=drop connection-state=new connection-nat-state=!dstnat in-interface-list=WAN comment="Von außen nur freigegebene Ports" bytes=21220318 packets=333128
        """;
    private static string Services(bool old) => $"""
        name=telnet port=23 disabled=true
        name=ftp port=21 disabled=true
        name=www port=80 disabled={(old ? "false" : "true")}
        name=ssh port=22 address=10.0.0.0/8
        name=www-ssl port=443 address=10.0.0.0/8 certificate=bastion tls-version=only-1.2 disabled={(old ? "true" : "false")}
        name=api port=8728 disabled=true
        name=winbox port=8291 address=10.0.0.0/8
        name=api-ssl port=8729 disabled=true
        """;

    private static Dictionary<string, Rows> Common(int site, string name, string model, string board, string serial, string arch, string version, string latest, string firmware, string channel, long memory) => new()
    {
        ["identity"] = Single($"name=\"{name}\""),
        ["resource"] = Single($"uptime=1d version=\"{version}\" build-time=\"2026-08-12 09:14:22\" free-memory={memory / 2} total-memory={memory} cpu=ARM64 cpu-count=4 cpu-frequency=1800 cpu-load=9 free-hdd-space=81264640 total-hdd-space=134479872 bad-blocks=0 architecture-name={arch} board-name=\"{board}\" platform=MikroTik write-sect-total=182231"),
        ["routerboard"] = Single($"routerboard=true model={model} serial-number={serial} firmware-type=demo current-firmware={firmware} upgrade-firmware={version.Split(' ')[0]} factory-firmware=6.49.10"),
        ["update"] = Single($"channel={channel} installed-version={version.Split(' ')[0]} latest-version={latest} status=\"New version is available\""),
        ["license"] = Single("level=5 software-id=DEMO-0001"),
        ["dns"] = Single("servers=192.0.2.53,192.0.2.54 allow-remote-requests=yes cache-size=2048KiB cache-used=311KiB"),
        ["cloud"] = Single($"ddns-enabled=yes public-address={DemoData.Places[site].PublicIp} dns-name={serial.ToLowerInvariant()}.sn.example.test status=updated"),
        ["ntp"] = Single("enabled=yes servers=ntp.example.test status=synchronized synced-server=192.0.2.123"),
        ["clock"] = Single("date=2026-01-01 time=00:00:00 time-zone-name=Europe/Berlin time-zone-autodetect=no gmt-offset=+01:00"),
        ["snmp"] = Single($"enabled=no contact=technik@systemhaus.example location=\"{DemoData.Places[site].City}\""),
        ["user-groups"] = Table($"name=read policy=read,test,winbox\nname=write policy=read,write,test,winbox,reboot\nname=full policy=local,telnet,ssh,ftp,reboot,read,write,policy,test,winbox,password,web,sniff,sensitive,api,romon,rest-api\nname=bastion policy={Policies} comment=\"Für Bastion RMM\""),
        ["users"] = Table("name=technik group=full address=10.0.0.0/8 last-logged-in=\"2026-11-28 09:14:02\"\nname=bastion group=bastion address=10.0.0.0/8 last-logged-in=\"2026-12-01 03:00:11\" comment=\"Für Bastion RMM\""),
        ["sessions"] = Table($"name=bastion address=10.{20 + site}.10.10 via={(site == 1 ? "ssh" : "rest-api")} when=\"2026-12-01 03:00:11\" group=bastion"),
        ["packages"] = Table($"name=routeros version={version.Split(' ')[0]} build-time=\"2026-08-12 09:14:22\""),
        ["certificates"] = Table("name=bastion common-name=router subject-alt-name=\"\" invalid-after=\"2035-12-01 00:00:00\" expires-after=470w trusted=yes private-key=yes fingerprint=5f2d"),
        ["logging"] = Table("topics=info action=memory\ntopics=error action=memory\ntopics=warning action=memory\ntopics=critical action=echo"),
        ["scripts"] = Table("name=gaeste-aus owner=technik last-started=\"2026-11-30 23:00:00\" run-count=212 source=\"/interface disable [find name=gaeste]\""),
        ["schedulers"] = Table("name=gaeste-aus start-date=2026-01-01 start-time=23:00:00 interval=1d next-run=\"2026-12-01 23:00:00\" run-count=212 on-event=gaeste-aus comment=\"Gästenetz nachts aus\""),
        ["log"] = Table("time=\"08:14:02\" topics=system,info,account message=\"user technik logged in from 10.20.10.100 via winbox\"\ntime=\"08:31:40\" topics=dhcp,info message=\"lan assigned 10.23.10.70\"\ntime=\"09:02:11\" topics=firewall,info message=\"dropped input: in:ether1, proto TCP (SYN), 198.51.100.7:51822->:23\"\ntime=\"09:40:55\" topics=system,error,critical message=\"login failure for user admin from 10.23.30.40 via ssh\""),
        ["files"] = Table("name=skins type=directory last-modified=\"2026-01-05 10:00:00\"\nname=hotspot/login.html type=\".html file\" size=7120 last-modified=\"2026-03-12 14:20:00\""),
    };

    /// <summary>Hotel in Lübeck: zwei Internetanschlüsse, WLAN, Gäste-Portal und VPN. RouterOS 7 mit REST und SSH.</summary>
    private static Box Hotel()
    {
        var a = Common(3, "Router-Hotel", "C53UiG+5HPaxD2HPaxD", "hAP ax^3", "DEMO0HOTEL1", "arm64", "7.20.4", "7.21.1", "7.19.4", "stable", 1_073_741_824);
        const string mac = "02:00:5E:03:01";
        a["interfaces"] = Table($"""
            name=ether1 type=ether running=true mac-address={mac}:11 mtu=1500 link-downs=2 last-link-up-time="2026-11-08 03:12:44" comment="Glasfaser"
            name=ether2 type=ether running=true mac-address={mac}:12 mtu=1500 link-downs=0 comment="LTE-Reserve"
            name=ether3 type=ether running=true mac-address={mac}:13 mtu=1500 link-downs=1 comment="Rezeption"
            name=ether4 type=ether running=true mac-address={mac}:14 mtu=1500 link-downs=0 comment="Büro"
            name=ether5 type=ether running=false mac-address={mac}:15 mtu=1500 link-downs=0
            name=wifi1 type=wifi running=true mac-address={mac}:21 mtu=1500 comment="Hotel 5 GHz"
            name=wifi2 type=wifi running=true mac-address={mac}:22 mtu=1500 comment="Hotel 2,4 GHz"
            name=wifi-gast type=wifi running=true mac-address={mac}:23 mtu=1500 comment="Gäste"
            name=bridge type=bridge running=true mac-address={mac}:13 mtu=1500
            name=gaeste type=vlan running=true mac-address={mac}:13 mtu=1500 comment="Gästenetz"
            name=wg-zentrale type=wg running=true mtu=1420
            """);
        a["ethernet"] = Table($"""
            name=ether1 default-name=ether1 running=true auto-negotiation=true speed=2.5Gbps poe-out=off l2mtu=1568 comment="Glasfaser"
            name=ether2 default-name=ether2 running=true auto-negotiation=true speed=1Gbps l2mtu=1568 comment="LTE-Reserve"
            name=ether3 default-name=ether3 running=true auto-negotiation=true speed=1Gbps l2mtu=1568 comment="Rezeption"
            name=ether4 default-name=ether4 running=true auto-negotiation=true speed=1Gbps l2mtu=1568 comment="Büro"
            name=ether5 default-name=ether5 running=false auto-negotiation=true speed=1Gbps l2mtu=1568
            """);
        a["ethernet-monitor"] = [.. Table("name=ether1 status=link-ok rate=1Gbps full-duplex=true poe-out-status=powered-on poe-out-power=6.2W\nname=ether2 status=link-ok rate=100Mbps full-duplex=true\nname=ether3 status=link-ok rate=1Gbps full-duplex=true\nname=ether4 status=link-ok rate=1Gbps full-duplex=true\nname=ether5 status=no-link full-duplex=false")];
        a["bridges"] = Table($"name=bridge running=true mac-address={mac}:13 protocol-mode=rstp vlan-filtering=yes pvid=1 igmp-snooping=no");
        a["bridge-ports"] = Table("bridge=bridge interface=ether3 pvid=1 status=in-bridge role=designated-port hw=yes\nbridge=bridge interface=ether4 pvid=1 status=in-bridge role=designated-port hw=yes\nbridge=bridge interface=ether5 pvid=1 status=inactive role=disabled-port hw=yes\nbridge=bridge interface=wifi1 pvid=1 status=in-bridge role=designated-port\nbridge=bridge interface=wifi2 pvid=1 status=in-bridge role=designated-port\nbridge=bridge interface=wifi-gast pvid=30 status=in-bridge role=designated-port");
        a["bridge-vlans"] = Table("bridge=bridge vlan-ids=30 tagged=bridge,ether3 untagged=wifi-gast current-tagged=bridge,ether3 current-untagged=wifi-gast comment=\"Gäste\"");
        a["vlans"] = Table("name=gaeste vlan-id=30 interface=bridge running=true mtu=1500 comment=\"Gästenetz\"");
        a["bonding"] = [];
        a["interface-lists"] = Table("name=all builtin=true\nname=LAN comment=\"Eigenes Netz\"\nname=WAN comment=\"Internet\"");
        a["interface-list-members"] = Table("list=LAN interface=bridge\nlist=LAN interface=wg-zentrale\nlist=WAN interface=ether1\nlist=WAN interface=ether2");
        a["addresses"] = Table($"address=10.23.10.1/24 network=10.23.10.0 interface=bridge\naddress=10.23.30.1/24 network=10.23.30.0 interface=gaeste\naddress=10.255.0.4/24 network=10.255.0.0 interface=wg-zentrale\naddress={DemoData.Places[3].PublicIp}/24 network=198.51.100.0 interface=ether1 dynamic=true");
        a["addresses6"] = [];
        a["routes"] = Table("dst-address=0.0.0.0/0 gateway=198.51.100.1 immediate-gw=198.51.100.1%ether1 distance=1 check-gateway=ping routing-table=main active=true comment=\"Glasfaser\"\ndst-address=0.0.0.0/0 gateway=10.23.88.1 immediate-gw=10.23.88.1%ether2 distance=10 routing-table=main active=false comment=\"LTE-Reserve\"\ndst-address=10.20.10.0/24 gateway=wg-zentrale immediate-gw=wg-zentrale distance=1 routing-table=main active=true comment=\"Zentrale\"\ndst-address=10.23.10.0/24 gateway=bridge immediate-gw=bridge distance=0 routing-table=main active=true dynamic=true\ndst-address=10.23.30.0/24 gateway=gaeste immediate-gw=gaeste distance=0 routing-table=main active=true dynamic=true");
        a["arp"] = Table(Arps(3) + "\naddress=10.23.10.70 mac-address=02:00:5E:03:02:46 interface=bridge status=reachable dynamic=true");
        a["hosts"] = Table(Hosts(3, "ether3", "ether4") + $"\nmac-address=02:00:5E:03:02:46 on-interface=wifi1 bridge=bridge local=false age=12s\nmac-address={mac}:13 on-interface=bridge bridge=bridge local=true");
        a["neighbors"] = Table("identity=WLAN-Lobby address=10.23.10.5 mac-address=02:00:5E:03:01:05 interface=ether3 platform=Beispiel board=\"Access Point 6E\" version=4.5.2 uptime=3w2d discovered-by=lldp");
        a["leases"] = Table(Leases(3) + "\naddress=10.23.10.70 mac-address=02:00:5E:03:02:46 host-name=fernseher-lobby server=lan status=bound expires-after=5h2m last-seen=1m dynamic=true\naddress=10.23.30.21 mac-address=02:00:5E:03:09:15 host-name=handy-gast server=gaeste status=bound expires-after=41m last-seen=3m dynamic=true");
        a["dhcp-servers"] = Table("name=lan interface=bridge address-pool=lan lease-time=8h authoritative=yes\nname=gaeste interface=gaeste address-pool=gaeste lease-time=1h authoritative=yes");
        a["dhcp-networks"] = Table("address=10.23.10.0/24 gateway=10.23.10.1 dns-server=10.23.10.1 domain=hotel.example\naddress=10.23.30.0/24 gateway=10.23.30.1 dns-server=10.23.30.1");
        a["pools"] = Table("name=lan ranges=10.23.10.100-10.23.10.200 used=14 total=101\nname=gaeste ranges=10.23.30.10-10.23.30.250 used=23 total=241");
        a["dhcp-clients"] = Table($"interface=ether1 status=bound address={DemoData.Places[3].PublicIp}/24 gateway=198.51.100.1 primary-dns=192.0.2.53 expires-after=2h14m add-default-route=no use-peer-dns=no comment=\"Glasfaser\"");
        a["dns-static"] = Table("name=router.hotel.example type=A address=10.23.10.1 ttl=1d\nname=kasse.hotel.example type=A address=10.23.10.12 ttl=1d comment=\"Kasse\"");
        a["filter"] = Table(Filter);
        a["nat"] = Table("chain=srcnat action=masquerade out-interface-list=WAN comment=\"Ins Internet\" bytes=812233120 packets=9120334\nchain=dstnat action=dst-nat protocol=tcp dst-port=8443 in-interface-list=WAN to-addresses=10.23.10.60 to-ports=443 comment=\"Kamera Parkplatz\" bytes=1220318 packets=2204");
        (a["mangle"], a["raw"], a["filter6"]) = ([], [], []);
        a["address-lists"] = Table("list=technik address=203.0.113.0/24 creation-time=\"2026-02-01 10:00:00\" comment=\"Systemhaus\"\nlist=gesperrt address=192.0.2.200 creation-time=\"2026-10-14 08:20:11\"");
        a["queues"] = Table("name=gaeste target=gaeste max-limit=20M/100M priority=8/8 rate=1240000bps/38200000bps bytes=88120334120/1022331204511 dropped=1204/88210 comment=\"Gäste zusammen\"\nname=buero target=10.23.10.12/32 max-limit=0/0 limit-at=10M/20M priority=2/2 rate=88000bps/86400bps comment=\"Kasse bevorzugen\"");
        a["wireguard"] = Table("name=wg-zentrale listen-port=13231 mtu=1420 public-key=\"DemoDemoDemoDemoDemoDemoDemoDemoDemoDemoDe=\" running=true comment=\"Zur Zentrale\"");
        a["wireguard-peers"] = Table("interface=wg-zentrale name=zentrale public-key=\"ZentZentZentZentZentZentZentZentZentZentZen=\" allowed-address=10.255.0.1/32,10.20.10.0/24 endpoint-address=vpn.metallbau.example endpoint-port=13231 persistent-keepalive=25s current-endpoint-address=203.0.113.21 last-handshake=1m12s rx=8213377120 tx=2210334120 comment=\"Zentrale\"\ninterface=wg-zentrale name=notebook-technik public-key=\"NoteNoteNoteNoteNoteNoteNoteNoteNoteNoteNot=\" allowed-address=10.255.0.50/32 last-handshake=3d4h rx=120334120 tx=88210334 comment=\"Notebook Technik\"");
        (a["ppp-secrets"], a["ppp-active"], a["ipsec"]) = ([], [], []);
        a["wifi"] = Table($"name=wifi1 configuration.ssid=Hotel configuration.mode=ap configuration.country=Germany channel.band=5ghz-ax channel.frequency=5500 channel.width=20/40/80mhz security.authentication-types=wpa2-psk,wpa3-psk running=true mac-address={mac}:21\nname=wifi2 configuration.ssid=Hotel configuration.mode=ap configuration.country=Germany channel.band=2ghz-ax channel.frequency=2437 channel.width=20mhz security.authentication-types=wpa2-psk,wpa3-psk running=true mac-address={mac}:22\nname=wifi-gast master-interface=wifi1 configuration.ssid=\"Hotel Gast\" configuration.mode=ap running=true mac-address={mac}:23");
        a["wifi-monitor"] = Table("name=wifi1 state=running channel=5500/ax/Ceee registered-peers=9 authorized-peers=9 tx-power=23\nname=wifi2 state=running channel=2437/ax registered-peers=4 authorized-peers=4 tx-power=17\nname=wifi-gast state=running channel=5500/ax/Ceee registered-peers=3 authorized-peers=3 tx-power=23");
        a["wifi-clients"] = Table("mac-address=02:00:5E:03:02:46 interface=wifi1 ssid=Hotel signal=-48 tx-rate=1200.9Mbps rx-rate=960.7Mbps band=5ghz-ax uptime=2h11m bytes=8213377/182213377\nmac-address=02:00:5E:03:02:51 interface=wifi2 ssid=Hotel signal=-71 tx-rate=72.2Mbps rx-rate=65Mbps band=2ghz-n uptime=1d3h bytes=213377/882213\nmac-address=02:00:5E:03:09:15 interface=wifi-gast ssid=\"Hotel Gast\" signal=-63 tx-rate=432.4Mbps rx-rate=390Mbps band=5ghz-ac uptime=22m bytes=821337/98221337\nmac-address=02:00:5E:03:09:22 interface=wifi-gast ssid=\"Hotel Gast\" signal=-79 tx-rate=58.5Mbps rx-rate=26Mbps band=5ghz-ac uptime=8m bytes=21337/1221337");
        a["hotspots"] = Table("name=gaeste interface=gaeste address-pool=gaeste profile=portal idle-timeout=5m addresses-per-mac=2 proxy-status=running");
        a["hotspot-users"] = Table("name=default default=true comment=\"counters and limits for trial users\"\nname=k7mq2xhp profile=tag limit-uptime=1d uptime=3h12m bytes-in=82133771 bytes-out=1282213377 comment=\"Bastion Zimmer 12\"\nname=v9trw4nc profile=tag limit-uptime=1d uptime=0s bytes-in=0 bytes-out=0 comment=\"Bastion Zimmer 14\"\nname=h3xbz8fa profile=tag limit-uptime=1d uptime=22m bytes-in=8213377 bytes-out=98221337 comment=\"Bastion Zimmer 7\"");
        a["hotspot-active"] = Table("user=h3xbz8fa address=10.23.30.21 mac-address=02:00:5E:03:09:15 server=gaeste uptime=22m session-time-left=23h38m bytes-in=821337 bytes-out=98221337");
        a["hotspot-profiles"] = Table("name=default default=true shared-users=1\nname=tag rate-limit=10M/50M shared-users=2 session-timeout=1d idle-timeout=30m mac-cookie-timeout=3d");
        a["services"] = Table(Services(false));
        a["health"] = Table("name=cpu-temperature value=46 type=C");
        a["flow"] = Single("enabled=true interfaces=all active-flow-timeout=1m");
        return new(HotelHost, 3, a, [("ether1", 140_000_000), ("ether2", 200_000), ("ether3", 48_000_000), ("ether4", 21_000_000), ("wifi1", 66_000_000), ("wifi2", 6_000_000), ("wifi-gast", 31_000_000), ("bridge", 118_000_000), ("gaeste", 31_000_000), ("wg-zentrale", 2_000_000)]);
    }

    /// <summary>Kleines Lager mit einem älteren Gerät: RouterOS 6, nur SSH.</summary>
    private static Box Store()
    {
        var a = Common(1, "Router-Lager", "RB4011iGS+", "RB4011iGS+", "DEMO0LAGER1", "arm", "6.49.18 (long-term)", "6.49.19", "6.49.18", "long-term", 1_073_741_824);
        const string mac = "02:00:5E:01:01";
        a["interfaces"] = Table($"name=ether1 type=ether running=true mac-address={mac}:11 mtu=1500 link-downs=7 comment=\"DSL\"\nname=ether2 type=ether running=true mac-address={mac}:12 mtu=1500 link-downs=0 comment=\"Switch Lager\"\nname=ether3 type=ether running=false mac-address={mac}:13 mtu=1500\nname=ether4 type=ether running=true mac-address={mac}:14 mtu=1500 comment=\"Büro\"\nname=bridge type=bridge running=true mac-address={mac}:12 mtu=1500");
        a["ethernet"] = Table("name=ether1 default-name=ether1 running=true auto-negotiation=true speed=1Gbps comment=\"DSL\"\nname=ether2 default-name=ether2 running=true auto-negotiation=true speed=1Gbps comment=\"Switch Lager\"\nname=ether3 default-name=ether3 running=false auto-negotiation=true speed=1Gbps\nname=ether4 default-name=ether4 running=true auto-negotiation=true speed=1Gbps comment=\"Büro\"");
        a["ethernet-monitor"] = Table("name=ether1 status=link-ok rate=1Gbps full-duplex=true\nname=ether2 status=link-ok rate=1Gbps full-duplex=true\nname=ether3 status=no-link\nname=ether4 status=link-ok rate=100Mbps full-duplex=true");
        a["bridges"] = Table($"name=bridge running=true mac-address={mac}:12 protocol-mode=rstp vlan-filtering=no pvid=1");
        a["bridge-ports"] = Table("bridge=bridge interface=ether2 pvid=1 status=in-bridge role=designated-port\nbridge=bridge interface=ether3 pvid=1 status=inactive role=disabled-port\nbridge=bridge interface=ether4 pvid=1 status=in-bridge role=designated-port");
        a["interface-lists"] = Table("name=all builtin=true\nname=LAN\nname=WAN");
        a["interface-list-members"] = Table("list=LAN interface=bridge\nlist=WAN interface=ether1");
        a["addresses"] = Table("address=10.21.10.1/24 network=10.21.10.0 interface=bridge\naddress=10.21.99.2/24 network=10.21.99.0 interface=ether1 dynamic=true");
        a["routes"] = Table("dst-address=0.0.0.0/0 gateway=10.21.99.1 gateway-status=\"10.21.99.1 reachable via  ether1\" distance=1 active=true dynamic=true\ndst-address=10.21.10.0/24 gateway=bridge distance=0 active=true dynamic=true");
        a["arp"] = Table(Arps(1));
        a["hosts"] = Table(Hosts(1, "ether2", "ether4"));
        a["leases"] = Table(Leases(1));
        a["dhcp-servers"] = Table("name=lan interface=bridge address-pool=lan lease-time=8h authoritative=yes");
        a["dhcp-networks"] = Table("address=10.21.10.0/24 gateway=10.21.10.1 dns-server=10.21.10.1");
        a["pools"] = Table("name=lan ranges=10.21.10.100-10.21.10.200");
        a["dhcp-clients"] = Table("interface=ether1 status=bound address=10.21.99.2/24 gateway=10.21.99.1 primary-dns=10.21.99.1 expires-after=8d2h add-default-route=yes use-peer-dns=no");
        a["filter"] = Table(string.Join('\n', Filter.Split('\n').Where(l => !l.Contains("Gäste", StringComparison.Ordinal) && !l.Contains("WireGuard", StringComparison.Ordinal))));
        a["nat"] = Table("chain=srcnat action=masquerade out-interface-list=WAN comment=\"Ins Internet\" bytes=112233120 packets=1120334\nchain=dstnat action=dst-nat protocol=tcp dst-port=3389 in-interface-list=WAN to-addresses=10.21.10.100 to-ports=3389 comment=\"Alt: Fernzugriff\" bytes=220318 packets=3204\nchain=dstnat action=dst-nat protocol=tcp dst-port=8080 in-interface-list=WAN to-addresses=10.21.10.61 to-ports=80 comment=\"Kamera Tor\" bytes=20318 packets=204");
        a["ppp-secrets"] = Table("name=technik service=l2tp profile=default-encryption local-address=10.21.10.1 remote-address=10.21.10.240 last-logged-out=\"2026-11-20 17:12:00\"");
        a["ipsec"] = Table("remote-address=203.0.113.21 local-address=10.21.99.2 state=established side=initiator uptime=4d2h rx-bytes=882133771 tx-bytes=221033412");
        foreach (var empty in new[] { "bridge-vlans", "vlans", "bonding", "dns-static", "mangle", "raw", "address-lists", "queues", "ppp-active", "hotspots", "hotspot-users", "hotspot-active", "hotspot-profiles", "neighbors", "addresses6", "filter6", "wireless", "wireless-clients" }) a[empty] = [];
        a["services"] = Table(Services(true));
        a["health6"] = Single("voltage=24.1 temperature=39");
        a["flow"] = Single("enabled=no interfaces=all active-flow-timeout=30m");
        a["scripts"] = []; a["schedulers"] = [];
        return new(StoreHost, 1, a, [("ether1", 38_000_000), ("ether2", 31_000_000), ("ether4", 6_000_000), ("bridge", 36_000_000)]);
    }
}
