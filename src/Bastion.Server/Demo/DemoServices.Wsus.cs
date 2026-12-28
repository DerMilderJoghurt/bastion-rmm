using System.Text.Json.Nodes;

namespace Bastion.Server.Demo;

internal static partial class DemoServices
{
    private static JsonObject Wsus(DemoMachine m, DateTimeOffset now)
    {
        const string all = "a0a08746-4dbe-4a37-9adf-9e7652c0b421", none = "b73ca6ed-5727-47f3-84de-015e03f6a88a", office = "5e000000-0000-4000-8000-00000000e001", pilot = "5e000000-0000-4000-8000-00000000e002";
        var domain = DemoData.DomainOf(m.Site);
        var clients = DemoMachine.All().Where(x => x.Site == m.Site && x.Windows).Select((x, i) =>
        {
            var (needed, failed, silent) = (i % 5 == 1 ? 7 : i % 4, i % 5 == 1 ? 2 : 0, i % 7 == 3 ? 19 : 0);
            return new object?[] { x.Id.ToString(), $"{x.Name.ToLowerInvariant()}.{domain}", x.Name, i % 4 == 0 ? "Pilot" : "Büro", x.Os[0] == 's' ? "Windows Server 2022" : "Windows 11 Pro", 100 - needed * 4 - failed * 5, needed, failed, now.AddHours(-1 - i).AddDays(-silent), failed > 0 ? $"{failed} Fehler" : silent > 0 ? $"Still seit {silent} Tagen" : needed > 0 ? $"{needed} fehlen" : "Aktuell", x.Ip, "Beispiel PC", i % 4 == 0 ? pilot : office, failed > 0 ? "bad" : silent > 0 ? "warn" : needed > 0 ? "info" : "ok" };
        }).ToList();
        clients.Add(["alt-01", $"alt-01.{domain}", "ALT-01", "Nicht zugewiesene Computer", "Windows 10 Pro", 40, 31, 0, now.AddDays(-64), "Still seit 64 Tagen", $"{m.Ip[..m.Ip.LastIndexOf('.')]}.77", "Beispiel PC", none, "warn"]);
        (string Title, string Kb, string Kind, string Severity, int Needed, int Installed, int Failed, int Days, string Product)[] list =
        [
            ("Kumulatives Update für Windows 11 25H2", "KB5099901", "Sicherheitsupdates", "Kritisch", 12, 2, 1, 20, "Windows 11"), ("Kumulatives Update für Windows Server 2022", "KB5099877", "Sicherheitsupdates", "Kritisch", 3, 0, 0, 20, "Windows Server 2022"),
            ("Tool zum Entfernen bösartiger Software", "KB890830", "Tools", "", 15, 3, 0, 20, "Windows 11"), (".NET Framework 4.8.1 für Windows 11", "KB5098812", "Sicherheitsupdates", "Wichtig", 9, 4, 0, 48, "Windows 11"),
            ("Funktionsupdate auf Windows 11 26H1", "KB5097001", "Upgrades", "", 14, 0, 0, 61, "Windows 11"), ("Treiber für Beispiel-Netzwerkkarte", "", "Treiber", "", 2, 0, 0, 90, "Treiber"),
        ];
        return State(Facts(("version", "10.0.20348.2849"), ("port", 8531), ("ssl", true), ("source", "Microsoft Update"), ("replica", false), ("database", "Interne Windows-Datenbank"), ("stale", 214), ("expired", 3), ("waitingImportant", 2), ("updateCount", 9184), ("computersOk", clients.Count(c => (string?)c[^1] == "ok")), ("computersFailed", clients.Count(c => (string?)c[^1] == "bad")), ("content", @"E:\WSUS\WsusContent"), ("contentFree", 38 * GB), ("auto", true), ("autoTime", "03:00"), ("autoTimes", 1), ("rules", "Definitionen für Defender"), ("syncing", false)),
            ("computers", Rows("id title device group os current needed failed last state ip model groupId tone", [.. clients])),
            ("updates", Rows("id title kb kind severity needed installed failed released state groups product approved tone", [.. list.Select((u, i) => new object?[] { $"5e000000-0000-4000-8000-0000000f{i:0000}|200", u.Title, u.Kb.Length > 0 ? u.Kb : null, u.Kind, u.Severity.Length > 0 ? u.Severity : null, u.Needed, u.Installed, u.Failed, now.AddDays(-u.Days), i == 3 ? "Freigegeben" : "Wartet auf Freigabe", i == 3 ? "Pilot" : null, u.Product, i == 3 ? 1 : 0, u.Failed > 0 ? "bad" : i == 3 ? "ok" : u.Severity == "Kritisch" ? "warn" : null })])),
            ("groups", Rows("id title computers parent locked", [all, "Alle Computer", clients.Count, null, "Diese Gruppe gehört zu WSUS selbst."], [none, "Nicht zugewiesene Computer", 1, "Alle Computer", "Diese Gruppe gehört zu WSUS selbst."], [office, "Büro", clients.Count(c => (string?)c[3] == "Büro"), "Alle Computer", null], [pilot, "Pilot", clients.Count(c => (string?)c[3] == "Pilot"), "Alle Computer", null])),
            ("syncs", Rows("id title end state started error tone", [.. Enumerable.Range(0, 12).Select(i => new object?[] { $"s{i}", now.AddDays(-i).AddHours(-2), now.AddDays(-i).AddHours(-2).AddMinutes(i == 0 ? 1 : 6), i == 0 ? "Fehlgeschlagen" : "Erfolgreich", i == 4 ? "Von Hand" : "Von selbst", i == 0 ? "Der Server hat Microsoft nicht rechtzeitig erreicht (Zeitüberschreitung)." : null, i == 0 ? "bad" : "ok" })])),
            ("services", Running(("WsusService", "Windows Server Update Services", true), ("W3SVC", "Webserver (IIS)", true))));
    }

    private static JsonObject Ca(DemoMachine m, DateTimeOffset now)
    {
        var (domain, own) = (DemoData.DomainOf(m.Site), DemoMachine.All().Where(x => x.Site == m.Site).ToList());
        var users = $@"{m.Authority}\Domänen-Benutzer";
        string Serial(int n) => $"5a:00:00:{n:x2}:0f:3f:77:{n * 7 % 256:x2}";
        string Raw(int n) => Serial(n).Replace(":", "", StringComparison.Ordinal);
        object?[] Cert(int n, string title, string template, string requester, DateTimeOffset until, int years, string? device, bool alone)
        {
            var left = (int)(until - now).TotalDays;
            return [Raw(n), title, Serial(n), template, requester, until, left < 30 ? $"Noch {left} Tage" : "Gültig", device, alone ? "Ja, von selbst" : "Nein", until.AddYears(-years), 1000 + n, left >= 30 ? "ok" : alone ? "info" : "warn"];
        }
        var certs = new List<object?[]> { Cert(1, $"intranet.{domain}", "Webserver alt", $@"{m.Authority}\admin.web", now.AddDays(14.5), 2, m.Name, false) };
        certs.AddRange(own.Select((x, i) => Cert(10 + i, $"{x.Name.ToLowerInvariant()}.{domain}", "Computer", $@"{m.Authority}\{x.Name}$", now.AddDays(i == 0 ? 22.5 : 60 + i * 31 % 290), 1, x.Name, true)));
        certs.AddRange(own.Where(x => !x.IsServer).Select((x, i) => Cert(60 + i, x.UserAccount, "Benutzer", $@"{m.Authority}\{x.UserAccount}", now.AddDays(90 + i * 17 % 250), 1, null, true)));
        return State(Facts(("name", "Beispiel CA"), ("kind", "Stammzertifizierungsstelle im Active Directory"), ("enterprise", true), ("algorithm", "RSA 4096, sha256RSA"), ("until", now.AddDays(779)), ("crlUrls", $"http://pki.{domain}/ca.crl")),
            ("issued", Rows("id title serial template requester until state device renew from request tone", [.. certs])),
            ("requests", Rows("id title request template requester at state check message open tone", ["1184", $"*.{domain}", 1184, "Webserver alt", $@"{m.Authority}\k.probe", now.AddHours(-13), "Wartet auf dich", "Gilt für alle Namen darunter", "Taken Under Submission", 1, "warn"], ["1185", $"nb-01.{domain}", 1185, "Computer", $@"{m.Authority}\NB-01$", now.AddHours(-4), "Wartet auf dich", "Unauffällig", "Taken Under Submission", 1, "warn"], ["1171", $"kasse.{domain}", 1171, "Webserver", $@"{m.Authority}\admin.web", now.AddDays(-6), "Gescheitert", "", "Denied by Policy Module", 0, null])),
            ("revoked", Rows("id title serial template reason at until hold", [Raw(200), $"alt-02.{domain}", Serial(200), "Computer", "Gehört nicht mehr dazu", now.AddDays(-31), now.AddDays(120), 0], [Raw(201), "m.probe", Serial(201), "Benutzer", "Vorläufig gesperrt", now.AddDays(-2), now.AddDays(210), 1])),
            ("templates", Rows("id title offered purpose validity who issued state why name on tone",
                ["WebserverAlt", "Webserver alt", "Ja", "Server\nAnmeldung", "2 Jahre", users, 1, "Gefährlich", "Jeder Benutzer der Domäne kann damit ein Zertifikat auf einen fremden Namen bekommen, auch auf den eines Administrators.", "WebserverAlt", 1, "bad"],
                ["Machine", "Computer", "Ja", "Anmeldung\nServer", "1 Jahr", $@"{m.Authority}\Domänencomputer", own.Count, "Unauffällig", "", "Machine", 1, "ok"], ["User", "Benutzer", "Ja", "E-Mail\nAnmeldung", "1 Jahr", users, own.Count(x => !x.IsServer), "Unauffällig", "", "User", 1, "ok"],
                ["WebServer", "Webserver", "Ja", "Server", "2 Jahre", $@"{m.Authority}\G_Webserver", 0, "Unauffällig", "", "WebServer", 1, "ok"], ["CodeSigning", "Codesignatur", "Nein", "Programme signieren", "1 Jahr", $@"{m.Authority}\Domänen-Admins", 0, "Unauffällig", "", "CodeSigning", 0, "ok"])),
            ("crls", Rows("id title kind from until state path tone", ["Beispiel CA.crl", "Beispiel CA", "Vollständig", now.AddDays(-6), now.AddHours(26.5), "Noch 26 Stunden", @"C:\Windows\System32\CertSrv\CertEnroll\Beispiel CA.crl", "warn"], ["Beispiel CA+.crl", "Beispiel CA+", "Nur Änderungen", now.AddHours(-10), now.AddHours(26), "Noch 26 Stunden", @"C:\Windows\System32\CertSrv\CertEnroll\Beispiel CA+.crl", "ok"])),
            ("services", Running(("CertSvc", "Active Directory-Zertifikatdienste", true))));
    }

    /// <summary>Was die Aktionen von WSUS und Zertifizierungsstelle in der Demo ändern.</summary>
    private static bool SpecialWsus(string op, List<JsonObject> chosen, JsonArray rows, JsonObject state, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        string Of(string key) => values.GetValueOrDefault(key) ?? "";
        JsonArray Table(string key) => state["tables"]?[key] as JsonArray ?? [];
        string Group(string id, string none) => Table("groups").OfType<JsonObject>().FirstOrDefault(g => g["id"]?.ToString() == id)?["title"]?.ToString() ?? none;
        void Drop() { foreach (var r in chosen) rows.Remove(r); }
        switch (op)
        {
            case "computer.move": foreach (var r in chosen) (r["group"], r["groupId"]) = (Group(Of("group"), ""), Of("group")); return true;
            case "update.approve": foreach (var r in chosen) (r["state"], r["approved"], r["groups"], r["tone"]) = ("Freigegeben", 1, Group(Of("group"), "Alle Computer"), "ok"); return true;
            case "update.decline": Drop(); return true;
            case "group.create": rows.Add(Rows("id title computers parent", [Guid.NewGuid().ToString(), Of("name"), 0, "Alle Computer"])[0]!.DeepClone()); return true;
            case "sync.now": Table("syncs").Insert(0, Rows("id title end state started error tone", [$"n{now.ToUnixTimeMilliseconds()}", now, now, "Erfolgreich", "Von Hand", null, "ok"])[0]!.DeepClone()); return true;
            case "sync.plan": if (state["facts"] is JsonObject f) (f["auto"], f["autoTime"], f["autoTimes"]) = (Of("on") == "1", Of("time"), long.TryParse(Of("times"), out var n) ? n : 1); return true;
            case "cleanup": if (state["facts"] is JsonObject g && Of("when") != "night") (g["stale"], g["expired"], g["contentFree"]) = (0, 0, 99 * GB); return true;
            case "cert.revoke":
                foreach (var r in chosen) { rows.Remove(r); Table("revoked").Insert(0, Rows("id title serial template reason at until hold", [r["id"]?.ToString(), r["title"]?.ToString(), r["serial"]?.ToString(), r["template"]?.ToString(), Of("reason") == "6" ? "Vorläufig gesperrt" : "Ersetzt", now, null, Of("reason") == "6" ? 1 : 0])[0]!.DeepClone()); }
                return true;
            case "cert.unrevoke" or "request.issue": Drop(); return true;
            case "request.deny": foreach (var r in chosen) (r["open"], r["state"], r["tone"]) = (0, "Abgelehnt", null); return true;
            case "template.offer" or "template.remove": foreach (var r in chosen) (r["on"], r["offered"]) = op == "template.offer" ? (1, "Ja") : (0, "Nein"); return true;
            case "crl.publish": foreach (var r in Table("crls").OfType<JsonObject>()) (r["from"], r["until"], r["state"], r["tone"]) = (now.ToUnixTimeMilliseconds(), now.AddDays(7).ToUnixTimeMilliseconds(), "Gültig", "ok"); return true;
            default: return false;
        }
    }
}
