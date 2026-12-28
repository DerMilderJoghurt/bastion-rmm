using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>
/// Beispiele für die Dienste im Reiter „Serverrollen“ und was dort passiert, wenn jemand etwas ändert.
/// Ein neuer Dienst in <see cref="ServerServices"/> braucht hier einen Eintrag, sonst schlägt DemoTests fehl.
/// </summary>
internal static partial class DemoServices
{
    private const long GB = DemoInventory.GB, MB = DemoInventory.MB;

    /// <summary>Welche Dienste auf welchem Gerät laufen.</summary>
    public static IReadOnlyList<string> Of(DemoMachine m) => !m.IsServer ? [] : [.. ServerServices.All.Select(s => s.Key).Where(k => Build.ContainsKey(k) && (m.Windows, k) switch
    {
        (true, "dhcp" or "dns") => m.Has("dc"), (true, "rds") => m.Has("terminal"), (true, "mssql") => m.Has("sql"), (true, "web") => m.Has("iis"), (true, "postgres" or "mysql") => false, (true, _) => m.Has(k),
        (false, "postgres") => m.Has("database") || m.Has("docker") && m.Site == 5, (false, "mysql") => m.Has("docker") && m.Site != 5, (false, "web") => m.Has("docker"), _ => false,
    })];

    private static readonly IReadOnlyDictionary<string, Func<DemoMachine, DateTimeOffset, JsonObject>> Build = new Dictionary<string, Func<DemoMachine, DateTimeOffset, JsonObject>>
    {
        ["dhcp"] = Dhcp, ["dns"] = Dns, ["files"] = Files, ["print"] = Print, ["rds"] = Rds, ["wsus"] = Wsus, ["ca"] = Ca, ["cluster"] = Cluster, ["replica"] = Replica,
        ["mssql"] = Mssql, ["postgres"] = Postgres, ["mysql"] = Mysql, ["exchange"] = Exchange, ["web"] = Web,
    };

    public static JsonObject State(DemoMachine m, string service, DateTimeOffset now) => Build[service](m, now);

    /// <summary>Angaben und Tabellen. Zeilen ohne eigene „id“ bekommen ihren Namen als Kennung.</summary>
    private static JsonObject State(JsonObject facts, params (string Table, JsonArray Rows)[] tables)
    {
        var all = new JsonObject();
        foreach (var (table, rows) in tables)
        {
            foreach (var (row, i) in rows.OfType<JsonObject>().Select((r, i) => (r, i))) row["id"] ??= $"{row["title"]}|{i}";
            all[table] = rows;
        }
        return new() { ["facts"] = facts, ["tables"] = all };
    }
    private static JsonObject Facts(params (string Key, object? Value)[] facts) => DemoAreas.Rows(string.Join(' ', facts.Select(f => f.Key)), facts.Select(f => f.Value is bool b ? b ? 1 : 0 : f.Value).ToArray())[0]!.DeepClone().AsObject();
    private static JsonArray Rows(string columns, params object?[][] rows) => DemoAreas.Rows(columns, rows);
    private static JsonArray Running(params (string Name, string Title, bool On)[] services) => Rows("id title name state start run tone", [.. services.Select(s => new object?[] { s.Name, s.Title, s.Name, s.On ? "Läuft" : "Gestoppt", "Automatisch", s.On ? 1 : 0, s.On ? "ok" : "bad" })]);

    /// <summary>Ein Auftrag aus dem Browser, der API oder von einer KI. Ändert den Stand so, wie es das echte Gerät danach melden würde.</summary>
    /// <returns>Antwort des Agents, der neue Stand steht in <paramref name="state"/>.</returns>
    public static (string Message, JsonObject Reply) Act(ServerService service, ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, JsonObject state, DateTimeOffset now)
    {
        if (op.Query) return (op.Key == "config.check" ? "Die Konfiguration ist in Ordnung." : "", op.Key == "replica.check" ? CheckReplica(ids, state) : DataAnswer(op, ids, values, now) ?? Answer(service.Key, op, values));
        var rows = (state["tables"] as JsonObject)?[op.Table] as JsonArray ?? [];
        var chosen = rows.OfType<JsonObject>().Where(r => ids.Contains(r["id"]?.ToString() ?? "")).ToList();
        if (op.Key.StartsWith("drain.", StringComparison.Ordinal) && state["facts"] is JsonObject facts) facts["drain"] = op.Key == "drain.off" ? "open" : values.GetValueOrDefault("until");
        else if (op.Key.StartsWith("service.", StringComparison.Ordinal))
            foreach (var r in chosen) (r["run"], r["state"], r["tone"]) = op.Key == "service.stop" ? (0, "Gestoppt", "bad") : (1, "Läuft", "ok");
        else if (op.Table.Length > 0 && !op.Create && (op.Key.EndsWith(".delete", StringComparison.Ordinal) || op.Key.EndsWith(".close", StringComparison.Ordinal) || op.Key.EndsWith(".logoff", StringComparison.Ordinal))) foreach (var r in chosen) rows.Remove(r);
        else if (DataSpecial(op.Key, chosen, state["tables"] as JsonObject, values, now) || Special(op.Key, chosen, rows, values, now) || SpecialWsus(op.Key, chosen, rows, state, values, now) || SpecialVirtual(op.Key, chosen, rows, state, values, now)) { }
        else
            // Was im Fenster aus einer Spalte kam, steht danach dort.
            foreach (var r in chosen)
                foreach (var f in op.Fields.Where(f => f.From.Length > 0 && values.ContainsKey(f.Key)))
                    r[f.From] = f.Type is "bool" or "int" && long.TryParse(values[f.Key], out var n) ? n : values[f.Key];
        return ("Erledigt", new() { ["state"] = state.DeepClone() });
    }

    private static bool Special(string op, List<JsonObject> chosen, JsonArray rows, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        string Of(string key) => values.GetValueOrDefault(key) ?? "";
        long Whole(string key) => long.TryParse(Of(key), out var n) ? n : 0;
        void Set(string on, string state, string tone, string column = "on") { foreach (var r in chosen) (r[column], r["state"], r["tone"]) = (on == "1" ? 1 : 0, state, tone); }
        switch (op)
        {
            case "scope.on": Set("1", "Aktiv", "ok"); return true;
            case "scope.off": Set("0", "Ausgeschaltet", ""); return true;
            case "zone.resume": Set("1", "Aktiv", "ok"); return true;
            case "zone.pause": Set("0", "Angehalten", "warn"); return true;
            case "lease.reserve": foreach (var r in chosen) { (r["type"], r["kind"], r["tone"]) = ("reservation", "Reservierung", "info"); r.Remove("expires"); } return true;
            case "lease.free" or "mac.block": foreach (var r in chosen) rows.Remove(r); return true;
            case "reservation.create": rows.Add(Rows("id title name mac state scope description tone", [Of("ip"), Of("ip") is { Length: > 0 } ip ? ip : "10.25.10.199", Of("name"), Of("mac"), "Nicht im Netz", "Arbeitsplätze", Of("description"), null])[0]!.DeepClone()); return true;
            case "record.create": rows.Insert(0, Rows("id title type data state ttl zone ttlSeconds text", [$"neu|{now.ToUnixTimeMilliseconds()}", Of("name") is { Length: > 0 } name ? name : "@", Of("type"), Of("data"), "Fest", "1 Stunde", Of("zone"), 3600, Of("data")])[0]!.DeepClone()); return true;
            case "forwarder.add": rows.Add(Rows("id title state time order tone", [Of("ip"), Of("ip"), "Ja", "14 ms", rows.Count + 1, "ok"])[0]!.DeepClone()); return true;
            case "cache.clear": rows.Clear(); return true;
            case "shadow.setup":
                var plan = Of("on") == "1";
                foreach (var r in chosen) { (r["on"], r["shadow"], r["schedule"]) = (plan ? 1 : 0, plan ? "An, 0 vorhanden" : "Aus", plan ? $"{(Of("days") == "all" ? "Jeden Tag" : "Montag bis Freitag")}, {Of("times")}" : null); if (plan) (r["times"], r["days"], r["maxGb"]) = (Of("times"), Of("days"), Whole("max")); }
                return true;
            case "quota.create": rows.Add(Rows("id title used usedBytes limit kind warn kindKey limitGb tone", [Of("path"), Of("path"), 0, 0, Whole("limit") * GB, Of("kind") == "soft" ? "Weich" : "Hart", Whole("warn"), Of("kind"), Whole("limit"), "ok"])[0]!.DeepClone()); return true;
            case "quota.edit": foreach (var r in chosen) (r["limit"], r["limitGb"], r["kindKey"], r["kind"], r["warn"]) = (Whole("limit") * GB, Whole("limit"), Of("kind"), Of("kind") == "soft" ? "Weich" : "Hart", Whole("warn")); return true;
            case "target.on": Set("1", "Erreichbar", "ok"); return true;
            case "target.off": Set("0", "Ausgeschaltet", ""); return true;
            case "dfsr.resume": Set("0", "Läuft", "ok", "paused"); return true;
            case "printer.pause": Set("1", "Angehalten", "", "paused"); return true;
            case "printer.resume": Set("0", "Bereit", "ok", "paused"); return true;
            case "job.pause": Set("1", "Angehalten", "", "paused"); return true;
            case "job.resume" or "job.restart": Set("0", "Wartet", "", "paused"); return true;
            case "job.fix": foreach (var r in chosen) rows.Remove(r); return true;
            case "session.disconnect": foreach (var r in chosen) (r["stateKey"], r["state"], r["tone"]) = ("disconnected", "Getrennt", "warn"); return true;
            default: return false;
        }
    }

    private static JsonObject Answer(string service, ServiceOp op, IReadOnlyDictionary<string, string> values) => op.Key switch
    {
        "scope.check" => new() { ["rows"] = Rows("title name mac state tone", ["10.25.10.205", "DO-SRV-ALT", "02-00-5E-05-07-05", "Nicht vom DHCP", "warn"], ["10.25.10.210", null, "02-00-5E-05-07-10", "Nicht vom DHCP", "warn"]) },
        "test" when service == "dns" => new() { ["rows"] = Rows("title answer time state tone", ["Dieser Server", "192.0.2.80", "2 ms", "Gefunden", "ok"], ["Weiterleitung 192.0.2.53", "192.0.2.81", "18 ms", "Andere Antwort", "warn"], ["Weiterleitung 10.25.0.254", null, "3.000 ms", "Keine Antwort", "bad"]) },
        "node.check" => new() { ["rows"] = Rows("title value state tone", ["Andere Knoten, die laufen", 1, "In Ordnung", "ok"], ["Virtuelle Computer", 4, "Ziehen im Betrieb um", "ok"], ["Arbeitsspeicher der anderen danach", "höchstens 83 %", "In Ordnung", "ok"], ["Bis der Knoten zurück ist", "1 von 2 Knoten", "Kein Ausfallschutz", "warn"]) },
        "ca.cert" => new() { ["facts"] = new JsonObject { ["Name"] = "CN=Beispiel CA", ["Gültig bis"] = "14.02.2029", ["Fingerabdruck"] = "5E00000000000000000000000000000000000001", ["file"] = "Beispiel CA.cer", ["content"] = "-----BEGIN CERTIFICATE-----\nTnVyIGVpbiBCZWlzcGllbA==\n-----END CERTIFICATE-----\n" } },
        _ => new() { ["rows"] = new JsonArray() },
    };

    private static JsonObject Dhcp(DemoMachine m, DateTimeOffset now)
    {
        var net = m.Ip[..m.Ip.LastIndexOf('.')];
        var full = m.Site == 5;
        var domain = DemoData.DomainOf(m.Site);
        var inUse = full ? 91 : 46;
        var own = DemoMachine.All().Where(x => x.Site == m.Site && !x.IsServer).ToList();
        string Dash(string mac) => mac.Replace(':', '-');
        var leases = own.Select(x => new object?[] { x.Ip, x.Ip, $"{x.Name.ToLowerInvariant()}.{domain}", Dash(x.MacAddress), now.AddHours(20 + x.Index * 7 % 170), "Lease", "Arbeitsplätze", $"{net}.0", "lease", null }).ToList();
        for (var i = 0; leases.Count < inUse - 2; i++) leases.Add([$"{net}.{170 + i}", $"{net}.{170 + i}", $"geraet-{i + 1:00}.{domain}", $"02-00-5E-{m.Site:X2}-A0-{i:X2}", now.AddHours(9 + i * 11 % 180), "Lease", "Arbeitsplätze", $"{net}.0", "lease", null]);
        leases.Insert(2, [$"{net}.120", $"{net}.120", "drucker-empfang", $"02-00-5E-{m.Site:X2}-07-20", null, "Reservierung", "Arbeitsplätze", $"{net}.0", "reservation", "info"]);
        if (full) leases.Insert(3, [$"{net}.44", $"{net}.44", null, "02-00-5E-77-14-09", now.AddMinutes(50), "Doppelt vergeben", "Arbeitsplätze", $"{net}.0", "bad", "bad"]);
        return State(Facts(("joined", true), ("authorized", true), ("bindings", m.Ip), ("dnsUpdate", "Always"), ("conflictTries", 0), ("backup", now.AddMinutes(-41)), ("audit", true), ("allowList", false), ("denyList", true), ("started", now.AddDays(-12)), ("total", 249), ("inUse", inUse + 1), ("conflicts", full ? 1 : 0), ("requests", 4120), ("naks", 0)),
            ("scopes", Rows("id title net range used free lease state router dns domain exclude start end leaseHours on inUse tone",
                [$"{net}.0", "Arbeitsplätze", $"{net}.0/24", $"{net}.100 bis .199", inUse, 100 - inUse, "8 Tage", "Aktiv", m.Gateway, m.Ip, domain, $"{net}.190 - {net}.195", $"{net}.100", $"{net}.199", 192, 1, inUse, "ok"],
                [$"10.{20 + m.Site}.20.0", "Telefone", $"10.{20 + m.Site}.20.0/24", $"10.{20 + m.Site}.20.50 bis .149", 1, 99, "30 Tage", "Aktiv", $"10.{20 + m.Site}.20.1", m.Ip, domain, null, $"10.{20 + m.Site}.20.50", $"10.{20 + m.Site}.20.149", 720, 1, 1, "ok"],
                [$"10.{20 + m.Site}.99.0", "Gäste (alt)", $"10.{20 + m.Site}.99.0/24", $"10.{20 + m.Site}.99.10 bis .58", 0, 49, "4 Stunden", "Ausgeschaltet", $"10.{20 + m.Site}.99.1", null, null, null, $"10.{20 + m.Site}.99.10", $"10.{20 + m.Site}.99.58", 4, 0, 0, null])),
            ("leases", Rows("id title name mac expires kind scope scopeId type tone", [.. leases])),
            ("reservations", Rows("id title name mac state scope description scopeId tone", [$"{net}.120", $"{net}.120", "drucker-empfang", $"02-00-5E-{m.Site:X2}-07-20", "Im Netz", "Arbeitsplätze", "Etikettendrucker am Empfang", $"{net}.0", "ok"], [$"{net}.121", $"{net}.121", "zeiterfassung", $"02-00-5E-{m.Site:X2}-07-21", "Nicht im Netz", "Arbeitsplätze", null, $"{net}.0", null])),
            ("options", Rows("title number value where", ["Router", 3, m.Gateway, "Arbeitsplätze"], ["DNS-Server", 6, m.Ip, "Ganzer Server"], ["DNS-Domänenname", 15, domain, "Ganzer Server"], ["Zeitserver", 42, m.Ip, "Ganzer Server"])),
            ("filters", Rows("title list description type tone", ["02-00-5E-99-00-01", "Gesperrt", "Privates Tablet", "Deny", null])), ("failover", new JsonArray()), ("services", Running(("DHCPServer", "DHCP-Server", true))));
    }

    private static JsonObject Dns(DemoMachine m, DateTimeOffset now)
    {
        var (domain, back, slow) = (DemoData.DomainOf(m.Site), $"10.{20 + m.Site}.10", m.Site == 5);
        const string columns = "id title type data state ttl zone ttlSeconds priority text age locked tone";
        var records = new List<object?[]> { new object?[] { "ns", "@", "NS", $"{m.Name.ToLowerInvariant()}.{domain}", "Fest", "1 Stunde", domain, 3600, null, $"{m.Name.ToLowerInvariant()}.{domain}", null, "Diesen Eintrag pflegt das Active Directory selbst.", null }, new object?[] { "ldap", "_ldap._tcp", "SRV", $"0 100 389 {m.Name.ToLowerInvariant()}.{domain}", "Dynamisch", "10 Minuten", domain, 600, 0, null, now.AddDays(-1), "Diesen Eintrag pflegt das Active Directory selbst.", null } };
        records.AddRange(DemoMachine.All().Where(x => x.Site == m.Site).Select(x => new object?[] { $"a{x.Index}", x.Name.ToLowerInvariant(), "A", x.Ip, "Dynamisch", "20 Minuten", domain, 1200, null, x.Ip, now.AddDays(-x.Index % 6), null, null }));
        records.Add(["mx", "@", "MX", $"10 mail.{domain}", "Fest", "1 Stunde", domain, 3600, 10, $"mail.{domain}", null, null, null]);
        records.Add(["cn", "intranet", "CNAME", $"web.{domain}", "Fest", "1 Stunde", domain, 3600, null, $"web.{domain}", null, null, null]);
        records.Add(["old", "pc-lager-alt", "A", $"{back}.87", "Veraltet", "20 Minuten", domain, 1200, null, $"{back}.87", now.AddDays(-146), null, "warn"]);
        return State(Facts(("addresses", m.Ip), ("recursion", true), ("rootHints", true), ("controller", true), ("scavenging", false), ("scavengeDays", 0), ("queryLog", false), ("started", now.AddDays(-12)), ("queries", 3_702_000), ("stale", 1)),
            ("zones", Rows("id title kind ad dynamic aging records state type on agingOn own tone", [domain, domain, "Primär", "Ja, ganze Domäne", "Nur gesicherte", "Aus", records.Count, "Aktiv", "Primary", 1, 0, 1, "ok"], ["_msdcs." + domain, "_msdcs." + domain, "Primär", "Ja, ganze Gesamtstruktur", "Nur gesicherte", "Aus", 18, "Aktiv", "Primary", 1, 0, 1, "ok"],
                [$"10.{20 + m.Site}.10.in-addr.arpa", $"10.{20 + m.Site}.10.in-addr.arpa", "Primär, rückwärts", "Ja, ganze Domäne", "Nur gesicherte", "Aus", 34, "Aktiv", "Primary", 1, 0, 0, "ok"], ["partner.example", "partner.example", "Weiterleitung", "Nein", null, null, 0, "Aktiv", "Forwarder", 1, 0, 0, "ok"])),
            ("records", Rows(columns, [.. records])),
            ("forwarders", slow ? Rows("id title state time order tone", ["192.0.2.53", "192.0.2.53", "Ja", "18 ms", 1, "ok"], ["10.25.0.254", "10.25.0.254", "Nein", null, 2, "bad"]) : Rows("id title state time order tone", ["192.0.2.53", "192.0.2.53", "Ja", "12 ms", 1, "ok"])),
            ("cache", Rows("title type data ttl", ["www.beispiel.example", "A", "192.0.2.80", "21 Minuten"], ["updates.beispiel.example", "CNAME", "cdn.beispiel.example", "4 Minuten"])), ("services", Running(("DNS", "DNS-Server", true))));
    }
}
