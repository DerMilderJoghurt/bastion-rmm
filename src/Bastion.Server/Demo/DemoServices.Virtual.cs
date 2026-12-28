using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

internal static partial class DemoServices
{
    private static JsonObject Cluster(DemoMachine m, DateTimeOffset now)
    {
        const string other = "HAN-SRV-02";
        return State(Facts(("name", "HAN-CLUSTER"), ("domain", DemoData.DomainOf(m.Site)), ("coordinator", m.Name), ("node", m.Name), ("level", "Windows Server 2022"), ("address", "10.20.10.50"), ("witness", @"Dateifreigabe \\HAN-DC-01\Zeuge"), ("witnessOk", true), ("witnessVote", 1), ("s2d", false), ("dynamic", true), ("checked", now.AddDays(-55))),
            ("nodes", Rows("id title device state roles cpu used memory votes stateKey self memoryUsed tone", [m.Name, m.Name, m.Name, "Läuft", 4, 31, 58, 256 * GB, "Ja", "Up", 1, 148 * GB, "ok"], [other, other, other, "Läuft", 3, 22, 41, 256 * GB, "Ja", "Up", 0, 105 * GB, "ok"])),
            ("roles", Rows("id title kind state device priority reason stateKey vm priorityKey tone",
                [.. new (string Name, string Node, string State, string Key, string Why, int Priority)[] { ("HAN-ERP-01", other, "Fehlgeschlagen", "Failed", "Der Datenträger „CSV-02“ hat zu langsam geantwortet.", 3000), ("HAN-FILE-01", m.Name, "Online", "Online", "", 3000), ("HAN-MAIL-01", m.Name, "Online", "Online", "", 2000), ("HAN-WEB-01", other, "Online", "Online", "", 2000), ("HAN-DRUCK-01", m.Name, "Online", "Online", "", 1000), ("HAN-TERM-01", other, "Online", "Online", "", 2000), ("HAN-TEST-02", m.Name, "Online", "Online", "", 0) }
                    .Select(r => new object?[] { r.Name, r.Name, "Virtueller Computer", r.State, r.Node, PriorityText(r.Priority), r.Why.Length > 0 ? r.Why : null, r.Key, 1, $"{r.Priority}", r.Key == "Failed" ? "bad" : "ok" })])),
            ("disks", Rows("id title path kind used free size device state reason csv tone", ["CSV-01", "CSV-01", @"C:\ClusterStorage\Volume1", "Freigegebenes Volume", 64, 1440 * GB, 4000 * GB, m.Name, "Online", null, 1, "ok"], ["CSV-02", "CSV-02", @"C:\ClusterStorage\Volume2", "Freigegebenes Volume", 87, 520 * GB, 4000 * GB, other, "Umgeleitet, langsam", "Dieser Knoten erreicht den Datenträger nicht direkt.", 1, "warn"])),
            ("networks", Rows("id title address use state cards roleKey tone", ["Verwaltung", "Verwaltung", "10.20.10.0 / 255.255.255.0", "Knoten und Clients", "Läuft", $"{m.Name}: LAN\n{other}: LAN", "ClusterAndClient", "ok"], ["Livemigration", "Livemigration", "172.30.1.0 / 255.255.255.0", "Nur zwischen den Knoten", "Läuft", $"{m.Name}: Migration\n{other}: Migration", "Cluster", "ok"], ["iSCSI", "iSCSI", "172.30.2.0 / 255.255.255.0", "Nicht für den Cluster", "Läuft", $"{m.Name}: iSCSI\n{other}: iSCSI", "None", "ok"])),
            ("events", Rows("id title level message event tone", ["System|91", now.AddHours(-2), "Fehler", "Die Clusterressource „Virtueller Computer HAN-ERP-01“ ist nach zwei Neustarts wieder ausgefallen und bleibt aus.", 1205, "bad"], ["System|88", now.AddHours(-2).AddMinutes(-4), "Fehler", "Die Clusterressource „Virtueller Computer HAN-ERP-01“ ist ausgefallen.", 1069, "bad"], ["System|80", now.AddHours(-3), "Warnung", "Das freigegebene Volume „CSV-02“ ist auf diesem Knoten nicht mehr direkt erreichbar. Zugriffe laufen über das Netzwerk.", 5121, "warn"])),
            ("services", Running(("ClusSvc", "Clusterdienst", true))));
    }
    private static string PriorityText(int p) => p switch { 3000 => "Hoch", 2000 => "Mittel", 1000 => "Niedrig", _ => "Startet nicht von selbst" };

    private const string ReplicaColumns = "id title way device state last every pending test vm points reason side partner stateKey frequency testing tone";

    private static JsonObject Replica(DemoMachine m, DateTimeOffset now)
    {
        var (here, there, main) = (m.Name, m.Name == "HAN-BACKUP" ? "HAN-SRV-01" : "HAN-BACKUP", m.Name == "HAN-SRV-01");
        object?[] Vm(string name, bool primary, bool late, double test) =>
        [
            DemoData.Id("vm:" + name).ToString(), name, primary ? $"Nach {there}" : $"Kommt von {there}", there, late ? "Kritisch" : "Normal", late ? now.AddHours(-9) : now.AddMinutes(-3), "5 Minuten", primary ? late ? 21 * GB + 614 * MB : 12 * MB : null, now.AddDays(-test), primary ? "Läuft" : "Aus", 4,
            late && primary ? "Der Speicherplatz auf dem Replikatserver ist aufgebraucht." : null, primary ? "primary" : "replica", $"{there.ToLowerInvariant()}.{DemoData.DomainOf(m.Site)}", "Replicating", "300", 0, late ? "bad" : "ok",
        ];
        return State(Facts(("accepts", true), ("path", @"D:\Hyper-V\Replikate"), ("auth", "Kerberos"), ("port", 80), ("pathFree", main ? 1120 * GB : 14 * GB)),
            ("vms", Rows(ReplicaColumns, Vm("HAN-WAWI-01", main, true, 26), Vm("HAN-DC-01", main, false, 243), Vm("HAN-LAGER-01", !main, false, 43))),
            ("free", main ? Rows("id title state size disks", [DemoData.Id("vm:HAN-TEST-01").ToString(), "HAN-TEST-01", "Aus", 38 * GB, 1]) : new JsonArray()),
            ("services", Running(("vmms", "Hyper-V-Verwaltung", true))));
    }

    /// <summary>Prüfung vor dem Umschalten, jede Seite für sich.</summary>
    private static JsonObject CheckReplica(IReadOnlyList<string> ids, JsonObject state)
    {
        if ((state["tables"]?["vms"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r => r["id"]?.ToString() == ids[0]) is not { } row) return new() { ["rows"] = new JsonArray() };
        var other = row["device"]?.ToString();
        var here = other == "HAN-BACKUP" ? "HAN-SRV-01" : "HAN-BACKUP";
        var late = row["tone"]?.ToString() == "bad";
        return new() { ["rows"] = row["side"]?.ToString() == "primary"
            ? Rows("title value state key tone", [$"VM auf {here}", "Läuft", "Wird heruntergefahren", "running", "info"], ["Noch zu übertragen", late ? "21,6 GB" : "12 MB", late ? "Dauert länger" : "In Ordnung", null, late ? "warn" : "ok"], [$"{here} nimmt danach Kopien an", "Ja", "In Ordnung", null, "ok"])
            : Rows("title value state tone", [$"Arbeitsspeicher auf {here}", "41 GB frei, die VM braucht 32 GB", "Reicht", "ok"], [$"Netzwerk auf {here}", "Extern", "Vorhanden", "ok"], [$"Platz auf {here}, Laufwerk D:", late ? "8 GB frei" : "1.120 GB frei", late ? "Zu wenig" : "In Ordnung", late ? "bad" : "ok"]) };
    }

    private static bool SpecialVirtual(string op, List<JsonObject> chosen, JsonArray rows, JsonObject state, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        string Of(string key) => values.GetValueOrDefault(key) ?? "";
        JsonArray Table(string key) => state["tables"]?[key] as JsonArray ?? [];
        string Another(string? node) => Of("node") is { Length: > 0 } wanted ? wanted : Table("nodes").OfType<JsonObject>().Select(n => n["id"]!.ToString()).FirstOrDefault(n => n != node) ?? node ?? "";
        void Set(string key, string text, string tone) { foreach (var r in chosen) (r["stateKey"], r["state"], r["tone"]) = (key, text, tone); }
        // Seiten tauschen: Danach überträgt dieser Server oder empfängt.
        void Turn(bool primary, string vm)
        {
            foreach (var r in chosen) (r["side"], r["way"], r["vm"], r["stateKey"], r["state"], r["tone"], r["last"], r["pending"], r["reason"]) = (primary ? "primary" : "replica", $"{(primary ? "Nach" : "Kommt von")} {r["device"]}", vm, "Replicating", "Normal", "ok", now.ToUnixTimeMilliseconds(), primary ? 0 : null, null);
        }
        void Count() { foreach (var n in Table("nodes").OfType<JsonObject>()) n["roles"] = Table("roles").OfType<JsonObject>().Count(r => r["device"]?.ToString() == n["id"]?.ToString()); }
        switch (op)
        {
            case "role.start": Set("Online", "Online", "ok"); foreach (var r in chosen) r["reason"] = null; return true;
            case "role.stop": Set("Offline", "Aus", ""); return true;
            case "role.move": foreach (var r in chosen) r["device"] = Another(r["device"]?.ToString()); Count(); return true;
            case "disk.move": foreach (var r in chosen) r["device"] = Another(r["device"]?.ToString()); return true;
            case "role.priority": foreach (var r in chosen) (r["priorityKey"], r["priority"]) = (Of("priority"), PriorityText(int.TryParse(Of("priority"), out var p) ? p : 0)); return true;
            case "node.drain": foreach (var r in Table("roles").OfType<JsonObject>().Where(r => chosen.Any(c => c["id"]?.ToString() == r["device"]?.ToString()))) r["device"] = Another(r["device"]?.ToString()); Set("Paused", "Angehalten", "warn"); Count(); return true;
            case "node.resume" or "node.restart": Set("Up", "Läuft", "ok"); return true;
            case "replica.pause": Set("Suspended", "Angehalten", "warn"); return true;
            case "replica.resume": Set("Replicating", "Normal", "ok"); return true;
            case "replica.test": foreach (var r in chosen) (r["test"], r["testing"]) = (now.ToUnixTimeMilliseconds(), Of("clean") == "1" ? 0 : 1); return true;
            case "replica.testend": foreach (var r in chosen) r["testing"] = 0; return true;
            case "replica.edit": foreach (var r in chosen) (r["frequency"], r["every"], r["points"]) = (Of("frequency"), Of("frequency") switch { "30" => "30 Sekunden", "900" => "15 Minuten", _ => "5 Minuten" }, long.TryParse(Of("points"), out var n) ? n : 0); return true;
            case "replica.remove": foreach (var r in chosen) { rows.Remove(r); Table("free").Add(Rows("id title state size disks", [r["id"]!.ToString(), r["title"]!.ToString(), r["vm"]?.ToString(), 60 * GB, 1])[0]!.DeepClone()); } return true;
            case "replica.enable":
                foreach (var r in chosen) { rows.Remove(r); Table("vms").Add(Rows(ReplicaColumns, [r["id"]!.ToString(), r["title"]!.ToString(), $"Nach {Of("server").Split('.')[0].ToUpperInvariant()}", Of("server").Split('.')[0].ToUpperInvariant(), "Erste Übertragung läuft", null, "5 Minuten", r["size"]?.GetValue<long>(), null, r["state"]?.ToString(), 0, null, "primary", Of("server"), "InitialReplicationInProgress", Of("frequency"), 0, "info"])[0]!.DeepClone()); }
                return true;
            case "server.accept": if (state["facts"] is JsonObject f) { f["accepts"] = Of("on") == "1"; if (Of("on") == "1") (f["path"], f["port"]) = (Of("path"), long.TryParse(Of("port"), out var port) ? port : 80); } return true;
            case "failover.prepare": Turn(false, "Aus"); return true;
            case "failover.finish" or "failover.reverse": Turn(true, "Läuft"); return true;
            case "failover.now": Set("FailedOverWaitingCompletion", "Umgeschaltet, ohne Schutz", "warn"); foreach (var r in chosen) r["vm"] = "Läuft"; return true;
            case "failover.cancel": Set("Replicating", "Normal", "ok"); return true;
            default: return false;
        }
    }
}
