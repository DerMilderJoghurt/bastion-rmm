using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Firewalls;
using Bastion.Server.NetworkDevices;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

using Rows = List<Dictionary<string, string>>;

/// <summary>
/// Einstellungen der OPNsense in der Demo (ab 0.85.0). Sie beantwortet dieselben Aufträge wie der Agent auf einer echten, deshalb lassen sich Einträge anlegen, ändern, verschieben und löschen.
/// Felder und Anfangsbestand stehen in opnsense.json. Alles hält bis zum Zurücksetzen der Demo.
/// </summary>
internal static class DemoOpnSense
{
    private const string Vouchers = "Gutscheine";
    private sealed record Source(Dictionary<string, Dictionary<string, OpnField>> Fields, Dictionary<string, Rows> Rows);
    private static readonly Lazy<Source> Data = new(() =>
    {
        using var stream = typeof(DemoOpnSense).Assembly.GetManifestResourceStream("demo-opnsense") ?? throw new InvalidOperationException("opnsense.json fehlt im Programm.");
        return JsonSerializer.Deserialize<Source>(stream, OpnState.Json)!;
    });

    private sealed record Voucher(string Code, long Validity, long Expires, DateTimeOffset? Start);
    private sealed record Change(string Id, string Label, Dictionary<string, Rows> Before, DateTimeOffset Until)
    {
        public string State { get; set; } = "done";
        public string? Reason { get; set; }
        public List<JsonObject> Results { get; } = [];
    }

    private sealed class Box(DemoMachine machine, Dictionary<string, Rows> rows)
    {
        public DemoMachine Machine => machine;
        public Dictionary<string, Rows> Rows { get; set; } = rows;
        public Dictionary<string, List<Voucher>> Vouchers { get; } = [];
        public HashSet<string> Left { get; } = [];
        public Change? Last { get; set; }
        /// <summary>Beschreibung und Zeit der letzten Änderung in der Demo.</summary>
        public (string Text, string By, DateTimeOffset At)? Changed { get; set; }
    }

    private static readonly ConcurrentDictionary<Guid, Box> Boxes = new();
    public static void Reset() => Boxes.Clear();

    private static string Lan(DemoMachine m) => m.Ip[..m.Ip.LastIndexOf('.')];
    private static string Guest(DemoMachine m) => Lan(m)[..Lan(m).LastIndexOf('.')] + ".40";
    public static string Outside(DemoMachine m) => $"198.51.100.{20 + m.Site}";
    private static string IdOf(DemoMachine m, string area, int n) => DemoData.Id($"opnsense:{m.Name}:{area}:{n}").ToString();

    private static Box Of(DemoMachine m) => Boxes.GetOrAdd(m.Id, _ =>
    {
        string Fill(string text) => text.StartsWith('@') ? string.Join(',', text.Split(',').Select(t => t[1..].Split(':') is [var area, var n] ? IdOf(m, area, int.Parse(n, CultureInfo.InvariantCulture)) : t))
            : text.Replace("{lan}", Lan(m)).Replace("{guest}", Guest(m)).Replace("{wan}", Outside(m)).Replace("{domain}", DemoData.DomainOf(m.Site));
        var box = new Box(m, Data.Value.Rows.ToDictionary(a => a.Key, a => a.Value.Select((r, i) => Row(a.Key, r.ToDictionary(v => v.Key, v => Fill(v.Value)), IdOf(m, a.Key, i))).ToList()));
        var now = DateTimeOffset.UtcNow;
        box.Vouchers["Tagesbesucher"] = [.. Enumerable.Range(0, 8).Select(i => new Voucher($"tag{4217 + i * 731}", 28800, now.AddDays(20).ToUnixTimeSeconds(), i < 3 ? now.AddHours(-1 - i * 5) : null))];
        box.Vouchers["Speditionen"] = [.. Enumerable.Range(0, 5).Select(i => new Voucher($"sped{318 + i * 97}", 604800, 0, i == 0 ? now.AddDays(-2) : null))];
        return box;
    });

    /// <summary>Ergänzt die Vorgaben der Felder.</summary>
    private static Dictionary<string, string> Row(string area, Dictionary<string, string> values, string id)
    {
        var row = new Dictionary<string, string> { [".id"] = values.GetValueOrDefault(".id") ?? id };
        foreach (var (key, field) in Data.Value.Fields[area]) row[key] = values.GetValueOrDefault(key) ?? field.Default ?? "";
        return row;
    }

    // ---- Lesen ----
    private static readonly HashSet<string> Interfaces = ["Interface", "VipInterface", "UnboundInterface"];

    private static readonly string[][] Networks = [["wan", "WAN"], ["lan", "LAN"], ["opt1", "Gäste-WLAN"], ["opt2", "Mobilfunk"], ["opt3", "Außendienst"]], Cards = [["igc0", "igc0"], ["igc1", "igc1"], ["igc2", "igc2"]],
        Logins = [["Local Database", "Local Database"], [Vouchers, Vouchers]], Ways = [["WAN_DHCP", "WAN_DHCP - 198.51.100.1"], ["MOBIL_DHCP", "MOBIL_DHCP"]];

    /// <summary>Auswahllisten, die sich aus anderen Einträgen ergeben.</summary>
    private static List<string[]>? Options(Box box, string area, string key, OpnField field)
    {
        IEnumerable<string[]> From(string other, string text) => box.Rows[other].Select(r => new[] { r[".id"], r[text] });
        IEnumerable<string[]>? list = null;
        if (field.Type == "VlanInterface") list = Cards;
        else if (Interfaces.Contains(field.Type)) list = Networks;
        else if (key == "categories") list = From("categories", "name");
        else switch ($"{area}.{key}")
        {
            case "wg-servers.peers": list = From("wg-peers", "name"); break;
            case "wg-peers.servers": list = From("wg-servers", "name"); break;
            case "kea-reservations.subnet": list = From("kea-subnets", "subnet"); break;
            case "kea6-reservations.subnet": list = From("kea6-subnets", "subnet"); break;
            case "queues.pipe": list = From("pipes", "description"); break;
            case "shaper-rules.target": list = From("pipes", "description").Concat(From("queues", "description")); break;
            case "dns-aliases.host": list = box.Rows["dns-hosts"].Select(r => new[] { r[".id"], $"{r["hostname"]}.{r["domain"]}" }); break;
            case "zones.authservers": list = Logins; break;
            case "dnsmasq-options.tag" or "dnsmasq-hosts.set_tag": list = From("dnsmasq-tags", "tag"); break;
            case "routes.gateway" or "rules.gateway" or "gatewaygroups.item" or "gatewaygroups.item2" or "gatewaygroups.item3":
                list = Ways.Concat(box.Rows["gateways"].Select(g => new[] { g["name"], $"{g["name"]} - {g["gateway"]}" }));
                if (area == "rules") list = list.Concat(box.Rows["gatewaygroups"].Select(g => new[] { g["name"], g["name"] }));
                break;
        }
        // „Keine“ und Ähnliches bleibt vorn stehen.
        return list is null ? null : (field.Options ?? []).Where(o => o[0].Length == 0).Concat(list).ToList();
    }

    private static OpnPart Part(Box box, string key)
    {
        var fields = Data.Value.Fields[key].ToDictionary(f => f.Key, f => Options(box, key, f.Key, f.Value) is { } list ? f.Value with { Options = list } : f.Value);
        var rows = box.Rows[key].Select(r =>
        {
            var row = new Dictionary<string, string>(r);
            if (key == "wg-peers") row["servers"] = string.Join(',', box.Rows["wg-servers"].Where(s => s["peers"].Split(',').Contains(r[".id"])).Select(s => s[".id"]));
            foreach (var (name, field) in fields)
            {
                if (OpnPlans.IsSecret(name)) { if (row[name].Length > 0) row[name] = "***"; continue; }
                if (field.Options is not { } options || row[name].Length == 0) continue;
                var text = string.Join(", ", row[name].Split(',').Select(v => options.FirstOrDefault(o => o[0] == v)?[1] ?? v));
                if (text != row[name]) row["%" + name] = text;
            }
            return row;
        }).ToList();
        return new(rows, fields, Data.Value.Rows[key].Count == 1 && OpnCatalog.Find(key) is null);
    }

    private static readonly string[] Legacy = ["legacy-" + OpnPlans.LegacyFilter, "legacy-" + OpnPlans.LegacyNat, "legacy-" + OpnPlans.LegacyOutbound];
    private static IEnumerable<string> Known => Data.Value.Fields.Keys.Concat(Legacy);
    private static OpnPart Any(Box box, string key) => Legacy.Contains(key) ? new([]) : Part(box, key);

    private static AgentActionResult Pack(object data)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(JsonSerializer.SerializeToUtf8Bytes(data, OpnState.Json));
        return new(true, "", Convert.ToBase64String(packed.ToArray()));
    }

    private static object Live(Box box, string key, DateTimeOffset now) => key switch
    {
        "leases-kea" => List(DemoMachine.All().Where(m => m.Site == box.Machine.Site && m is { Online: true, IsServer: false, Firewall: false }).Select((m, i) => Lease(m.Ip, m.MacAddress, m.Name, i, "LAN", false))
            .Concat(box.Rows["kea-reservations"].Select((r, i) => Lease(r["ip_address"], r["hw_address"], r["hostname"], i + 3, "LAN", true))).Append(Lease(Guest(box.Machine) + ".31", "02:00:5e:05:09:1f", "handy-besuch", 2, "Gäste-WLAN", false))),
        "sessions" => List(Guests(box, now)),
        "voucher-servers" => new[] { Vouchers },
        _ => List([]),
    };

    private static object List(IEnumerable<object> rows) => rows.ToList() is var all ? new { total = all.Count, rowCount = all.Count, current = 1, rows = all } : null!;
    private static object Lease(string address, string mac, string name, int n, string net, bool still) => new { address, hwaddr = mac.ToLowerInvariant(), hostname = name.ToLowerInvariant(), expire = DateTimeOffset.UtcNow.AddMinutes(37 + n * 23).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), is_reserved = still ? "1" : "0", if_descr = net, is_kea = "1" };

    private static IEnumerable<object> Guests(Box box, DateTimeOffset now) => box.Vouchers.Values.SelectMany(v => v).Where(v => v.Start is { } at && at.AddSeconds(v.Validity) > now && !box.Left.Contains(v.Code)).Select((v, i) => (object)new
    {
        sessionId = v.Code, zoneid = "0", userName = v.Code, ipAddress = $"{Guest(box.Machine)}.{31 + i}", macAddress = $"02:00:5e:05:09:{31 + i:x2}", startTime = v.Start!.Value.ToUnixTimeSeconds(), bytes_in = 41_000_000 + i * 7_300_000, bytes_out = 612_000_000 + i * 145_000_000,
    });

    public static AgentActionResult Read(DemoMachine m, string plan, DateTimeOffset now)
    {
        var box = Of(m);
        var order = JsonNode.Parse(plan)!;
        lock (box)
        {
            var parts = new Dictionary<string, object>();
            foreach (var key in (order["areas"] as JsonArray ?? []).Select(a => (string)a!["key"]!).Concat((order["legacy"] as JsonObject ?? []).Select(l => l.Key))) parts[key] = Known.Contains(key) ? Any(box, key) : new OpnPart(Missing: true);
            foreach (var call in order["calls"] as JsonArray ?? []) parts[(string)call!["key"]!] = Call(box, call.AsObject(), now);
            return Pack(new { version = DemoFirewall.Version, parts });
        }
    }

    private static object Call(Box box, JsonObject call, DateTimeOffset now)
    {
        var (key, action, args, post) = ((string)call["key"]!, (string)call["action"]!, (call["args"] as JsonArray ?? []).Select(a => Uri.UnescapeDataString((string)a!)).ToList(), call["post"] as JsonObject ?? []);
        long Number(string name) => OpnState.Number((string?)post[name]);
        object Ok(object data) => new { ok = true, data };
        static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        switch (action)
        {
            case "keyPair": return Ok(new { privkey = Key(), pubkey = Key() });
            case "psk": return Ok(new { psk = Key() });
            case "listVoucherGroups": return Ok(box.Vouchers.Keys.ToList());
            case "listVouchers":
                return Ok((box.Vouchers.GetValueOrDefault(args.ElementAtOrDefault(1) ?? "") ?? []).Select(v => new
                {
                    username = v.Code, validity = v.Validity, expirytime = v.Expires, starttime = (v.Start ?? now).ToUnixTimeSeconds(), endtime = (v.Start ?? now).AddSeconds(v.Validity).ToUnixTimeSeconds(),
                    state = v.Start is { } at ? at.AddSeconds(v.Validity) > now ? "valid" : "expired" : v.Expires > 0 && v.Expires < now.ToUnixTimeSeconds() ? "expired" : "unused",
                }).ToList());
            case "generateVouchers":
                var group = (string?)post["vouchergroup"] ?? "";
                var made = Enumerable.Range(0, (int)Number("count")).Select(_ => new Voucher(RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 8), Number("validity"), Number("expirytime") is > 0 and var days ? now.ToUnixTimeSeconds() + days : 0, null)).ToList();
                if (!box.Vouchers.TryGetValue(group, out var list)) box.Vouchers[group] = list = [];
                list.AddRange(made);
                return Ok(made.Select(v => new { username = v.Code, password = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10), vouchergroup = group }).ToList());
            case "dropVoucherGroup": box.Vouchers.Remove(args.ElementAtOrDefault(1) ?? ""); return Ok(new { status = "drop" });
            case "dropExpiredVouchers": box.Vouchers.GetValueOrDefault(args.ElementAtOrDefault(1) ?? "")?.RemoveAll(v => v.Start is { } at && at.AddSeconds(v.Validity) < now); return Ok(new { status = "drop" });
            case "expireVoucher": foreach (var all in box.Vouchers.Values) for (var i = 0; i < all.Count; i++) if (all[i].Code == (string?)post["username"]) all[i] = all[i] with { Start = now.AddSeconds(-all[i].Validity - 1) }; return Ok(new { status = "ok" });
            case "disconnect": box.Left.Add((string?)post["sessionId"] ?? ""); return Ok(new { });
            default: return Ok(Live(box, key, now));
        }
    }

    // ---- Ändern ----
    private static Dictionary<string, Rows> Copy(Dictionary<string, Rows> rows) => rows.ToDictionary(a => a.Key, a => a.Value.Select(r => new Dictionary<string, string>(r)).ToList());

    public static AgentActionResult Edit(DemoMachine m, string plan, string by, DateTimeOffset now)
    {
        var box = Of(m);
        var order = JsonNode.Parse(plan)!;
        lock (box)
        {
            var change = new Change((string)order["id"]!, (string?)order["label"] ?? "", Copy(box.Rows), now.AddMinutes(5));
            box.Last = change;
            if (order["config"] is not null) box.Rows = Of(m, fresh: true);
            foreach (var step in order["steps"] as JsonArray ?? [])
            {
                var result = Step(box, step!.AsObject());
                change.Results.Add(result);
                if ((bool?)result["ok"] == true) continue;
                box.Rows = change.Before;
                (change.State, change.Reason) = ("failed", "refused");
                return Told(change);
            }
            box.Changed = (change.Label, by, now);
            if ((bool?)order["confirm"] == true) change.State = "waiting";
            return Told(change);
        }
    }

    private static Dictionary<string, Rows> Of(DemoMachine m, bool fresh)
    {
        if (fresh) Boxes.TryRemove(m.Id, out _);
        return Of(m).Rows;
    }

    public static AgentActionResult Guard(DemoMachine m, string op, string id, DateTimeOffset now)
    {
        var box = Of(m);
        lock (box)
        {
            if (box.Last is not { } last || last.Id != id) return new(false, "Diese Änderung kennt der Agent nicht mehr.");
            if (last.State == "waiting" && (op == "undo" || now > last.Until)) (box.Rows, last.State, last.Reason) = (last.Before, "undone", op == "undo" ? "asked" : "late");
            else if (last.State == "waiting" && op == "keep") last.State = "done";
            return Told(last);
        }
    }

    private static AgentActionResult Told(Change c) => new(true, "", JsonSerializer.Serialize(new OpnProgress(c.Id, c.State, null, c.Reason, null, [.. c.Results.Select(r => JsonSerializer.SerializeToElement(r))], c.State == "waiting" ? c.Until : null, true, null), OpnState.Json));

    private static JsonObject Step(Box box, JsonObject step)
    {
        var controller = (string?)step["controller"];
        var values = (step["values"] as JsonObject ?? []).ToDictionary(v => v.Key, v => (string?)v.Value ?? "");
        switch ((string?)step["do"])
        {
            case "save": return Save(box, OpnCatalog.Areas.First(a => OpnCatalog.ControllerClass(a.Controller) == controller && a.Verbs.Set == (string?)step["set"]), step, values);
            case "call":
                if (OpnCatalog.Areas.FirstOrDefault(a => OpnCatalog.ControllerClass(a.Controller) == controller && a.Verbs.Del == (string?)step["action"]) is { } area && (step["args"] as JsonArray)?[0] is { } id) box.Rows[area.Source].RemoveAll(r => r[".id"] == (string?)id);
                break;
            case "settings":
                var form = OpnCatalog.Forms.FirstOrDefault(f => OpnCatalog.ControllerClass(f.Controller) == controller && values.Keys.All(k => k.StartsWith(f.Prefix, StringComparison.Ordinal) && Data.Value.Fields[f.Key].ContainsKey(k[f.Prefix.Length..])));
                var row = box.Rows[form?.Key ?? OpnCatalog.NetFlow.Key][0];
                foreach (var (key, value) in values) row[key[(form?.Prefix.Length ?? 0)..]] = value;
                break;
        }
        return new() { ["ok"] = true };
    }

    private static JsonObject Save(Box box, OpnArea area, JsonObject step, Dictionary<string, string> values)
    {
        var rows = box.Rows[area.Source];
        var fields = Data.Value.Fields[area.Source];
        var id = (string?)step["id"];
        var row = id is not null ? rows.Find(r => r[".id"] == id) : (step["match"] as JsonArray)?.Select(f => (string)f!).ToList() is { } by ? rows.Find(r => by.All(f => r.GetValueOrDefault(f) == values.GetValueOrDefault(f))) : null;
        if (id is not null && row is null) return new() { ["ok"] = false, ["gone"] = true };
        foreach (var (key, seen) in step["seen"] as JsonObject ?? [])
            if (row!.TryGetValue(key, out var now) && now != (string?)seen) return new() { ["ok"] = false, ["changed"] = key, ["now"] = now };
        // Manche Bereiche kennen nur „ausgeschaltet“.
        if (!fields.ContainsKey("enabled") && values.Remove("enabled", out var on)) values["disabled"] = on == "1" ? "0" : "1";
        if (values.Remove("network", out var net) && area.Virtual?.Contains("network") == true) (values["subnet"], values["subnet_bits"]) = net.Split('/') is [var ip, var bits] ? (ip, bits) : (net, "32");
        else if (net is not null) values["network"] = net;
        var servers = area.Virtual?.Contains("servers") == true && values.Remove("servers", out var chosen) ? chosen.Split(',') : null;
        var fresh = row is null ? Row(area.Source, values, Guid.NewGuid().ToString()) : new(row);
        foreach (var (key, value) in values) fresh[key] = value;
        if (area.Only is { } only) fresh[only.Field] = only.Value;
        if (fields.ContainsKey("prio_group") && (row is null || values.ContainsKey("interface"))) fresh["prio_group"] = fresh["interface"].Length == 0 || fresh["interface"].Contains(',') ? "200000" : "400000";
        if (area.Order is { } order && row is null && !values.ContainsKey(order)) fresh[order] = (rows.Select(r => OpnState.Number(r[order])).DefaultIfEmpty().Max() + 100).ToString(CultureInfo.InvariantCulture);
        if (fields.Where(f => f.Value.Required && fresh[f.Key].Length == 0).Select(f => f.Key).ToList() is { Count: > 0 } empty) return new() { ["ok"] = false, ["validations"] = new JsonObject(empty.Select(k => KeyValuePair.Create(k, (JsonNode?)"A value is required."))) };
        if (row is null) rows.Add(fresh);
        else rows[rows.IndexOf(row)] = fresh;
        if (servers is not null) foreach (var s in box.Rows["wg-servers"]) s["peers"] = string.Join(',', s["peers"].Split(',', StringSplitOptions.RemoveEmptyEntries).Where(p => p != fresh[".id"]).Concat(servers.Contains(s[".id"]) ? [fresh[".id"]] : []));
        return new() { ["ok"] = true, ["id"] = fresh[".id"], ["created"] = row is null };
    }

    // ---- Sicherung ----
    private static readonly string[] Saved = ["aliases", "rules", "dnat", "snat", "routes", "gateways", "vlans", "kea-subnets", "kea-reservations", "dns-hosts", "dns-dots", "wg-peers", "pipes", "shaper-rules", "zones"];

    /// <summary>Teil der config.xml mit den Einträgen dieser Firewall und wer sie zuletzt geändert hat.</summary>
    /// <param name="without">Einträge, die es damals noch nicht gab.</param>
    public static (IEnumerable<XElement> Parts, string Text, string By, DateTimeOffset? At) Config(DemoMachine m, params string[] without)
    {
        var box = Of(m);
        lock (box)
        {
            var parts = new List<XElement>();
            foreach (var key in Saved)
            {
                var part = new XElement(key);
                foreach (var row in box.Rows[key].Where(r => !without.Contains(OpnPlans.Name(OpnCatalog.Find(key)!, r))))
                {
                    var item = new XElement("item", new XAttribute("uuid", row[".id"]));
                    foreach (var (name, value) in row) if (name != ".id" && value.Length > 0 && !OpnPlans.IsSecret(name)) item.Add(new XElement(name, value));
                    part.Add(item);
                }
                parts.Add(part);
            }
            return without.Length == 0 && box.Changed is { } c ? (parts, c.Text, c.By, c.At) : (parts, DemoFirewall.LastChange, "root", null);
        }
    }

    // ---- Anlegen ----
    public static async Task AddAsync(ConfigBackups backups, BastionDbContext db, IReadOnlyList<DemoMachine> firewalls, DateTimeOffset now, string staff)
    {
        foreach (var m in firewalls)
        {
            var box = Of(m);
            var live = OpnCatalog.Lives.ToDictionary(l => l.Key, l => JsonSerializer.SerializeToElement(Live(box, l.Key, now)));
            var row = await db.Firewalls.FindAsync(m.Id);
            if (row is null) db.Firewalls.Add(row = new() { AgentId = m.Id });
            (row.DataJson, row.AtUtc, row.Version, row.Sha256) = (new OpnState(Known.ToDictionary(k => k, k => OpnReader.Named(Any(box, k))), live).Write(), now, DemoFirewall.Version, DemoFirewall.Checksum(m));
            (row.Flow, row.FlowUtc) = (true, now);
            foreach (var (state, changed) in DemoFirewall.Older(m, now).Append((DemoFirewall.Backup(m, now), now.AddDays(-2)))) db.ConfigBackups.Add(backups.Make(m.Id, changed.AddMinutes(24), state.Output!));
            for (var at = now.AddDays(-3); at < now; at = at.AddMinutes(5)) db.FirewallFlows.Add(new() { AgentId = m.Id, AtUtc = at, DataJson = JsonSerializer.Serialize(DemoMikroTik.Slice(m.Site, at)) });
        }
        var nets = OpnSamples.Shipped[3];
        db.FirewallTemplates.AddRange(
            new() { Id = nets.Id, Name = nets.Name, Description = nets.Description, ItemsJson = nets.Body.Replace("private_netze", "interne_netze", StringComparison.Ordinal), UpdatedUtc = now.AddDays(-20), UpdatedBy = staff },
            new() { Id = DemoData.Id("opnsense:Drucker"), Name = "Drucker nur aus dem LAN", Description = "Sperrt Druckern den Weg ins Internet", UpdatedUtc = now.AddDays(-12), UpdatedBy = staff,
                ItemsJson = JsonSerializer.Serialize(new[] { new OpnItem("rules", new Dictionary<string, string> { ["action"] = "block", ["interface"] = "lan", ["direction"] = "in", ["source_net"] = "{{Drucker}}", ["description"] = "Drucker nicht ins Internet" }) }, OpnState.Json) });
        void Run(string kind, string title, double days, string? items, Func<DemoMachine, int, RunItem> item) => db.FirewallRuns.Add(new()
        {
            Id = DemoData.Id("opnsense-run:" + title), Kind = kind, Title = title, CreatedUtc = now.AddDays(-days), CreatedBy = staff, EndedUtc = now.AddDays(-days).AddMinutes(38), State = "done", PlanJson = JsonSerializer.Serialize(new RunPlan([.. firewalls.Select(item)], items)),
        });
        Run(OpnRuns.Template, OpnSamples.All[0].Name, 16.3, JsonSerializer.Serialize(OpnSamples.All[0].Items, OpnState.Json), (m, i) => new(m.Id, m.Name, i + 1, "done", "Übernommen.", AtUtc: now.AddDays(-16.3).AddMinutes(2 + i * 13)));
        Run(OpnRuns.Update, "OPNsense aktualisieren", 34, null, (m, i) => new(m.Id, m.Name, i + 1, "done", null, "26.7.4", DemoFirewall.Version, now.AddDays(-34).AddMinutes(9 + i * 17)));
    }
}
