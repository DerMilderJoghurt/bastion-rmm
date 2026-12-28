using System.Text.Json.Nodes;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Demo;

/// <summary>SQL Server, PostgreSQL, MySQL und MariaDB, Exchange und Webserver (ab 0.104.0).</summary>
internal static partial class DemoServices
{
    private static string Host(DemoMachine m) => DemoData.DomainOf(m.Site);
    private static JsonArray Settings(string instance, params object?[][] rows) => Rows("id instance title text value shown advice edit can tone", [.. rows.Select(r => (object?[])[$"{instance}|{r[0]}", instance, .. r[1..]])]);

    // ---- SQL Server ----
    private const string MssqlHead = "id title product state accessText access build memory started login sa cluster port account backupDir free agentText agent run can express tone note";

    private static JsonObject Mssql(DemoMachine m, DateTimeOffset now) => m.Site == 3 ? HotelSql(m, now) : MainSql(m, now);

    private static JsonObject MainSql(DemoMachine m, DateTimeOffset now)
    {
        const string id = "MSSQLSERVER", second = "MSSQL$SQLEXPRESS";
        var night = Night(now);
        object?[] Db(string name, string model, string state, double size, double logSize, double? log, DateTimeOffset? backup, DateTimeOffset? logBackup, DateTimeOffset? check, int? users, string tone, bool system = false)
            => [$"{id}|{name}", id, name, model, state, (long)(size * GB), (long)(logSize * GB), log, backup, backup is null ? null : "Vollständig", logBackup, check, users, system ? "System" : "Eigene", state == "Online" ? 1 : 0, system ? 1 : 0, model.StartsWith("Voll", StringComparison.Ordinal) ? 1 : 0, 1, @"D:\Sicherung", @"METALLBAU\Administrator", now.AddDays(-820), "2022", "Latin1_General_CI_AS", $"D:\\SQL\\{name}.mdf\nL:\\SQL\\{name}_log.ldf", tone];
        var databases = Rows("id instance title model state size logSize log backup backupBy logBackup check users kind online system full can backupDir owner created compat collation path tone",
            Db("WAWI", "Vollständig protokolliert", "Online", 54, 6, 86, night.AddHours(-9), now.AddDays(-3), night.AddDays(-1), 19, "warn"), Db("ZEITERFASSUNG", "Einfach protokolliert", "Online", 3.4, .4, 12, night.AddHours(-9), null, night.AddDays(-1), 4, "ok"),
            Db("ARCHIV_2019", "Einfach protokolliert", "Offline", 71.2, .2, null, now.AddDays(-190), null, null, null, "bad"), Db("DMS", "Vollständig protokolliert", "Online", 6.4, 1, 34, night.AddHours(-9), now.AddHours(-1), night.AddDays(-1), 2, "ok"),
            Db("TESTDATEN", "Einfach protokolliert", "Online", .7, .1, 8, null, null, null, 0, "warn"), Db("master", "Einfach protokolliert", "Online", .01, .002, 40, night.AddHours(-9), null, night.AddDays(-1), 0, "ok", true), Db("msdb", "Einfach protokolliert", "Online", .3, .02, 22, night.AddHours(-9), null, night.AddDays(-1), 1, "ok", true));
        foreach (var name in new[] { "ETIKETTEN" }) databases.Add(Rows("id instance title state size kind online system can path tone locked", [$"{second}|{name}", second, name, "Unbekannt", 2 * GB, "Eigene", 0, 0, 0, @"D:\SQLEXPRESS\ETIKETTEN.mdf", "outline", "Bastion hat auf dieser Instanz noch keinen Zugriff."])[0]!.DeepClone());
        const string full = "Das Sicherungsmedium \"\\\\nas\\sql\\WAWI_log.trn\" kann nicht geöffnet werden. Betriebssystemfehler 112 (Es steht nicht genug Speicherplatz auf dem Datenträger zur Verfügung.)";
        return State(new JsonObject(),
            ("instances", Rows(MssqlHead,
                [id, "MSSQLSERVER (Standard)", "SQL Server 2022 Standard", "Läuft", "Ansehen und bedienen", "manage", "16.0.4215.2", "41 von höchstens 48 GB", now.AddDays(-12), "Windows und SQL-Konten", "Ausgeschaltet", "Nicht eingerichtet", "1433", @"NT-AUTORITÄT\SYSTEM", @"D:\Sicherung", 212 * GB, "Läuft", 1, 1, 1, 0, "ok", null],
                [second, "SQLEXPRESS", "SQL Server 2019 Express", "Läuft", "Kein Zugriff", "none", "15.0.4430.1", null, now.AddDays(-12), null, null, null, "49812", @"NT-AUTORITÄT\SYSTEM", null, null, "Gibt es in dieser Ausgabe nicht", 0, 1, 0, 1, "warn", "Der SQL Server lässt Bastion noch nicht hinein. Das ist normal: Seit 2012 darf das Systemkonto von Windows dort nichts lesen."])),
            ("databases", databases),
            ("jobs", Rows("id instance title category on state last duration next schedule fails step message owner enabled running can result tone",
                [$"{id}|j1", id, "Nachtsicherung Protokolle", "Sicherung", "An", "Fehlgeschlagen", now.AddMinutes(-15), "12 Sekunden", now.AddMinutes(45), "Jede Stunde", 3, "1, Protokolle sichern", full, @"METALLBAU\svc-sql", 1, 0, 1, 0, "bad"],
                [$"{id}|j2", id, "Rechnungsexport", "Warenwirtschaft", "An", "Fehlgeschlagen", now.AddHours(-6), "1 Minute 40 Sekunden", now.AddHours(18), "Täglich um 20:00", 1, "2, Datei übertragen", "Der Zielordner wurde nicht gefunden.", @"METALLBAU\svc-sql", 1, 0, 1, 0, "bad"],
                [$"{id}|j3", id, "Indexpflege", "Wartung", "An", "Läuft seit 14 Minuten", now.AddMinutes(-14), null, now.AddDays(7), "Montags um 02:00", 0, null, null, @"METALLBAU\svc-sql", 1, 1, 1, 4, "info"],
                [$"{id}|j4", id, "Prüfung auf Schäden", "Wartung", "An", "Erfolgreich", now.AddDays(-1), "38 Minuten", now.AddDays(6), "Sonntags um 03:00", 0, null, null, @"METALLBAU\svc-sql", 1, 0, 1, 1, "ok"],
                [$"{id}|j5", id, "Alte Daten löschen", "Warenwirtschaft", "Aus", "Erfolgreich", now.AddDays(-300), "4 Minuten", null, "Monatlich am 1.", 0, null, null, @"METALLBAU\svc-sql", 0, 0, 1, 1, "ok"])),
            ("sessions", Rows("id instance title device user program database state since command cpu open blockedBy blocks can tone",
                [$"{id}|64", id, 64, "HAN-PC-02", @"METALLBAU\s.probe", "Warenwirtschaft", "WAWI", "Hält eine andere auf", now.AddMinutes(-6), null, 3, 1, null, 1, 1, "bad"], [$"{id}|71", id, 71, "HAN-PC-HALLE", @"METALLBAU\lager", "Warenwirtschaft", "WAWI", "Wartet auf Nr. 64", now.AddMinutes(-5), "UPDATE", 1, 1, 64, null, 1, "warn"],
                [$"{id}|58", id, 58, m.Name, @"METALLBAU\svc-sql", "SQL Server-Agent", "WAWI", "Arbeitet", now.AddMinutes(-14), "ALTER INDEX", 412, 1, null, null, 1, "info"], [$"{id}|83", id, 83, "HAN-PC-01", @"METALLBAU\t.muster", "Zeiterfassung", "ZEITERFASSUNG", "Ruht", now.AddMinutes(-42), null, 2, 0, null, null, 1, "outline"],
                [$"{id}|84", id, 84, "HAN-NB-01", @"METALLBAU\m.muster", "Warenwirtschaft", "WAWI", "Ruht", now.AddMinutes(-3), null, 9, 0, null, null, 1, "outline"])),
            ("settings", Settings(id, ["max server memory (MB)", "Arbeitsspeicher höchstens (MB)", "Der Rest bleibt für Windows. Ohne Grenze nimmt sich der SQL Server fast alles.", "49152", "49152", null, 1, 1, "outline"], ["max degree of parallelism", "Prozessorkerne je Abfrage", "0 überlässt es dem SQL Server.", "8", "8", null, 1, 1, "outline"],
                ["cost threshold for parallelism", "Schwelle für mehrere Kerne", "Ab welchem Aufwand der SQL Server eine Abfrage aufteilt. Ab Werk 5, heute üblich sind 50.", "5", "5", "50", 1, 1, "outline"], ["backup compression default", "Sicherungen immer komprimieren", "Vorgabe für alle Programme, die hier sichern.", "1", "An", null, 1, 1, "outline"],
                ["xp_cmdshell", "xp_cmdshell", "Erlaubt Befehle in Windows aus dem SQL Server heraus. Beliebt bei Angreifern, sollte aus sein.", "0", "Aus", null, 0, 1, "ok"], ["admins", "Konten mit Vollzugriff", "Mitglieder der Rolle sysadmin, Gruppen zählen als eines.", null, "4, davon 1 im SQL Server angelegt", null, 0, 1, "outline"],
                ["sa", "Konto „sa“", "Jeder Angreifer kennt diesen Namen. Am besten ausschalten.", null, "Ausgeschaltet", null, 0, 1, "ok"], ["tls", "Verschlüsselte Verbindung", "Ohne Zwang können Programme auch unverschlüsselt verbinden.", null, "Wird nicht erzwungen", null, 0, 1, "outline"])),
            ("services", Running(("MSSQLSERVER", "SQL Server", true), ("SQLSERVERAGENT", "SQL Server-Agent (führt die Jobs aus)", true), ("MSSQL$SQLEXPRESS", "SQL Server", true), ("SQLWriter", "VSS Writer (Sicherungen anderer Programme)", true))));
    }

    /// <summary>Eine Express-Ausgabe kurz vor ihrer Grenze, Bastion darf nur ansehen.</summary>
    private static JsonObject HotelSql(DemoMachine m, DateTimeOffset now)
    {
        const string id = "MSSQL$HOTEL";
        return State(new JsonObject(),
            ("instances", Rows(MssqlHead, [id, "HOTEL", "SQL Server 2019 Express", "Läuft", "Nur ansehen", "view", "15.0.4430.1", "1,4 GB", now.AddDays(-12), "Windows und SQL-Konten", "An", "Nicht eingerichtet", "50211", @"NT-AUTORITÄT\SYSTEM", @"D:\Hotel\Sicherung", 38 * GB, "Gibt es in dieser Ausgabe nicht", 0, 1, 0, 1, "ok", null])),
            ("databases", Rows("id instance title model state size logSize log backup backupBy check users kind online system full can backupDir path tone", [$"{id}|HOTEL", id, "HOTEL", "Einfach protokolliert", "Online", 9 * GB + 700 * MB, 300 * MB, 18, Night(now), "Vollständig", null, 6, "Eigene", 1, 0, 0, 0, @"D:\Hotel\Sicherung", "D:\\Hotel\\HOTEL.mdf\nD:\\Hotel\\HOTEL_log.ldf", "ok"])),
            ("jobs", new JsonArray()),
            ("sessions", Rows("id instance title device user program database state since can tone", [$"{id}|52", id, 52, "HL-PC-EMPFANG", "hotel", "Beispiel Hotelsoftware", "HOTEL", "Arbeitet", now.AddSeconds(-4), 0, "info"], [$"{id}|55", id, 55, "HL-KASSE-01", "kasse", "Beispiel Kasse", "HOTEL", "Ruht", now.AddMinutes(-2), 0, "outline"])),
            ("settings", Settings(id, ["max server memory (MB)", "Arbeitsspeicher höchstens (MB)", "Der Rest bleibt für Windows. Ohne Grenze nimmt sich der SQL Server fast alles.", "2147483647", "Ohne Grenze", "27648 MB (27 GB)", 1, 0, "warn"], ["xp_cmdshell", "xp_cmdshell", "Erlaubt Befehle in Windows aus dem SQL Server heraus. Beliebt bei Angreifern, sollte aus sein.", "1", "An", "Aus", 1, 0, "bad"],
                ["sa", "Konto „sa“", "Jeder Angreifer kennt diesen Namen. Am besten ausschalten.", null, "An", null, 0, 0, "warn"])),
            ("services", Running(("MSSQL$HOTEL", "SQL Server", true), ("SQLBrowser", "SQL Server Browser (nur für mehrere Instanzen nötig)", true))));
    }

    private static DateTimeOffset Until(int year, int month, int day) => new(year, month, day, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Night(DateTimeOffset now) => new DateTimeOffset(now.Date, now.Offset).AddHours(now.Hour >= 3 ? 2 : -22);

    // ---- PostgreSQL ----
    private const string PostgresHead = "id title product state accessText access support connections hit started listen ssl vacuum path free source can reload restart run used max tone";

    private static JsonObject Postgres(DemoMachine m, DateTimeOffset now)
    {
        if (m.Has("docker"))
            return State(new JsonObject(), ("instances", Rows(PostgresHead, ["docker:portal-db", "portal-db", "PostgreSQL 16.11", "Läuft", "Ansehen und bedienen", "manage", Until(2028, 11, 9), "9 von 100", "99,7 %", now.AddDays(-12), "Netz des Containers", "Aus", "An", "/var/lib/postgresql/data", null, "Docker-Container", 1, 1, 1, 1, 9, 100, "ok"])),
                ("databases", Rows("id instance title owner size connections hit backup encoding age collation deadlocks can tone", ["docker:portal-db|portal", "docker:portal-db", "portal", "portal", 2 * GB + 300 * MB, 8, "99,7 %", null, "UTF8", 4, "en_US.utf8", 0, 1, "outline"])),
                ("sessions", Rows("id instance title user device database state since query active can tone", ["docker:portal-db|211", "docker:portal-db", 211, "portal", "172.20.0.5", "portal", "Ruht", now.AddSeconds(-20), "COMMIT", 0, 1, "outline"])),
                ("users", Rows("id instance title rights state on super can tone locked", ["docker:portal-db|postgres", "docker:portal-db", "postgres", "Vollzugriff", "Erlaubt", 1, 1, 1, "ok", "Mit diesem Benutzer arbeitet Bastion selbst."], ["docker:portal-db|portal", "docker:portal-db", "portal", "Normale Rechte", "Erlaubt", 1, 0, 1, "ok", null])),
                ("replication", new JsonArray()), ("settings", PostgresSettings("docker:portal-db", "128MB", "4GB")));
        const string id = "postgresql@16-main";
        var night = Night(now);
        return State(new JsonObject(),
            ("instances", Rows(PostgresHead, [id, "16/main", "PostgreSQL 16.11", "Läuft", "Ansehen und bedienen", "manage", Until(2028, 11, 9), "18 von 100", "99,2 %", now.AddDays(-26), "Allen Netzen des Geräts", "An", "An", "/var/lib/postgresql/16/main", 141 * GB, "Paket", 1, 1, 1, 1, 18, 100, "ok"])),
            ("databases", Rows("id instance title owner size connections hit dead backup encoding age collation deadlocks can tone",
                [$"{id}|shop", id, "shop", "shop", 41 * GB, 12, "98,9 %", "Tabelle bestellung", night, "UTF8", 21, "de_DE.UTF-8", 2, 1, "ok"], [$"{id}|zeit", id, "zeit", "zeit", 18 * GB, 3, "99,6 %", null, night, "UTF8", 12, "de_DE.UTF-8", 0, 1, "ok"],
                [$"{id}|bericht", id, "bericht", "bericht", 2 * GB, 2, "97,1 %", null, night, "UTF8", 9, "de_DE.UTF-8", 0, 1, "ok"], [$"{id}|test", id, "test", "technik", 900 * MB, 1, "88,0 %", null, null, "UTF8", 9, "de_DE.UTF-8", 0, 1, "outline"])),
            ("sessions", Rows("id instance title user device database state since query program wait active blockedBy blocks can tone",
                [$"{id}|21944", id, 21944, "bericht", "10.25.10.31", "shop", "Hält 1 andere auf", now.AddMinutes(-47), "SELECT kunde, sum(betrag) FROM bestellung GROUP BY kunde", "Berichte", null, 1, null, 1, 1, "bad"], [$"{id}|22310", id, 22310, "shop", "10.25.10.12", "shop", "Wartet auf Nr. 21944", now.AddMinutes(-3), "ALTER TABLE bestellung ADD COLUMN …", "shop", "Sperre", 1, 21944, null, 1, "warn"],
                [$"{id}|22418", id, 22418, "shop", "10.25.10.12", "shop", "Arbeitet", now.AddSeconds(-1), "SELECT * FROM artikel WHERE id = …", "shop", null, 1, null, null, 1, "info"], [$"{id}|22420", id, 22420, "zeit", "10.25.10.12", "zeit", "Ruht", now.AddMinutes(-9), "COMMIT", "zeit", null, 0, null, null, 1, "outline"])),
            ("users", Rows("id instance title rights state member until on super can tone locked", [$"{id}|postgres", id, "postgres", "Vollzugriff", "Erlaubt", null, null, 1, 1, 1, "ok", "Mit diesem Benutzer arbeitet Bastion selbst."], [$"{id}|shop", id, "shop", "Normale Rechte", "Erlaubt", null, null, 1, 0, 1, "ok", null],
                [$"{id}|zeit", id, "zeit", "Normale Rechte", "Erlaubt", null, null, 1, 0, 1, "ok", null], [$"{id}|bericht", id, "bericht", "Normale Rechte", "Erlaubt", "pg_read_all_data", null, 1, 0, 1, "ok", null], [$"{id}|praktikum", id, "praktikum", "Normale Rechte", "Kennwort abgelaufen", null, now.AddDays(-60), 1, 0, 1, "warn", null], [$"{id}|replik", id, "replik", "Replikation", "Erlaubt", null, null, 1, 0, 1, "ok", null])),
            ("replication", Rows("id instance title role state lag held mode address lagSeconds slot can tone", [$"{id}|slot|do_db_02", id, "do_db_02", "Holt Daten von hier", "Holt nichts ab", "3 Stunden", 18 * GB, "Ganzer Server", "10.25.10.28", 10800, 1, 1, "bad"])),
            ("settings", PostgresSettings(id, "8GB", "24GB")));
    }

    private static JsonArray PostgresSettings(string id, string buffers, string cache) => Rows("id instance title text value fallback when source edit can tone",
        [.. new (string Name, string Text, string Value, string Default, string When)[] {
            ("max_connections", "So viele Verbindungen nimmt der Server höchstens an.", "100", "100", "Nach einem Neustart"), ("shared_buffers", "Eigener Zwischenspeicher. Üblich ist ein Viertel des Arbeitsspeichers.", buffers, "128MB", "Nach einem Neustart"),
            ("effective_cache_size", "Schätzung, wie viel Zwischenspeicher insgesamt da ist. Üblich ist die Hälfte bis drei Viertel des Arbeitsspeichers.", cache, "4GB", "Sofort"), ("work_mem", "Speicher je Sortierung einer Abfrage. Zu viel davon lässt den Speicher ausgehen, wenn viele zugleich arbeiten.", "16MB", "4MB", "Sofort"),
            ("max_slot_wal_keep_size", "Höchstens so viel Protokoll hält ein abgehängter Partner zurück. -1 = ohne Grenze, dann kann die Platte volllaufen.", "-1", "-1", "Sofort"), ("autovacuum", "Räumt gelöschte Zeilen von selbst auf. Sollte immer an sein.", "on", "on", "Sofort"), ("statement_timeout", "Bricht Abfragen nach dieser Zeit ab. 0 = nie.", "0", "0", "Sofort") }
            .Select(s => new object?[] { $"{id}|{s.Name}", id, s.Name, s.Text, s.Value, s.Default, s.When, s.Value == s.Default ? null : "postgresql.conf", 1, 1, "outline" })]);

    // ---- MySQL und MariaDB ----
    private static JsonObject Mysql(DemoMachine m, DateTimeOffset now)
    {
        const string id = "docker:nextcloud-db";
        var night = Night(now);
        return State(new JsonObject(),
            ("instances", Rows("id title product state accessText access support connections hit started listen ssl slow path source can reload restart run used max tone", [id, "nextcloud-db", "MariaDB 11.8.5", "Läuft", "Ansehen und bedienen", "manage", Until(2030, 6, 4), "9 von 151", "99,4 %", now.AddDays(-12), "Netz des Containers", "An", "12", "/var/lib/mysql", "Docker-Container", 1, 0, 1, 1, 9, 151, "ok"])),
            ("databases", Rows("id instance title engine size tables charset connections backup waste collation old can tone", [$"{id}|nextcloud", id, "nextcloud", "InnoDB", 11 * GB + 800 * MB, 184, "utf8mb4", 6, night, 300 * MB, "utf8mb4_general_ci", 0, 1, "ok"], [$"{id}|kontakte", id, "kontakte", "InnoDB", 700 * MB, 40, "utf8mb4", 3, night, 20 * MB, "utf8mb4_unicode_ci", 0, 1, "ok"],
                [$"{id}|altes_wiki", id, "altes_wiki", "MyISAM", 200 * MB, 61, "latin1", 0, null, 0, "latin1_swedish_ci", 1, 1, "warn"])),
            ("sessions", Rows("id instance title user device database state since query active can tone locked", [$"{id}|5120", id, 5120, "nextcloud", "172.20.0.3", "nextcloud", "Arbeitet", now.AddSeconds(-1), "SELECT * FROM oc_filecache WHERE path_hash = …", 1, 1, "info", null], [$"{id}|5121", id, 5121, "nextcloud", "172.20.0.3", "nextcloud", "Ruht", now.AddSeconds(-42), null, 0, 1, "outline", null])),
            ("users", Rows("id instance title host rights state method on super open can tone locked", [$"{id}|root@localhost", id, "root", "localhost", "Vollzugriff", "Erlaubt", "Kennwort", 1, 1, 0, 1, "ok", "Mit diesem Benutzer arbeitet Bastion selbst."], [$"{id}|nextcloud@%", id, "nextcloud", "%", "Einzelne Rechte", "Erlaubt", "Kennwort", 1, 0, 0, 1, "ok", null],
                [$"{id}|wiki@%", id, "wiki", "%", "Vollzugriff", "Ohne Kennwort", "Ohne Kennwort", 1, 1, 1, 1, "bad", null])),
            ("replication", new JsonArray()),
            ("settings", Rows("id instance title text shown value when edit can tone", [.. new (string Name, string Text, string Shown, string Value, bool Edit)[] {
                ("max_connections", "So viele Verbindungen nimmt der Server höchstens an.", "151", "151", true), ("innodb_buffer_pool_size", "Eigener Zwischenspeicher. Auf einem reinen Datenbankserver sind 50 bis 70 % des Arbeitsspeichers üblich.", "4 GB", "4294967296", true), ("max_allowed_packet", "So groß darf eine einzelne Übertragung sein. Zu klein bricht große Uploads und Importe ab.", "16 MB", "16777216", true),
                ("wait_timeout", "Trennt ruhende Verbindungen nach so vielen Sekunden.", "28800", "28800", true), ("slow_query_log", "Schreibt langsame Abfragen in ein Protokoll.", "An", "1", true), ("log_bin", "Protokoll aller Änderungen, nötig für Replikation und zum Zurückspulen auf einen Zeitpunkt.", "Aus", "0", false) }
                .Select(s => new object?[] { $"{id}|{s.Name}", id, s.Name, s.Text, s.Shown, s.Value, s.Edit ? "Sofort" : "Nach einem Neustart", s.Edit ? 1 : 0, 1, "outline" })])));
    }

    // ---- Exchange ----
    private static JsonObject Exchange(DemoMachine m, DateTimeOffset now)
    {
        var domain = Host(m);
        const long limit = 46 * GB;
        var boxes = Enumerable.Range(0, 14).Select(i =>
        {
            var (first, last) = DemoMachine.Person(i * 3 + 1);
            var size = i switch { 0 => limit, 1 => 42 * GB + 800 * MB, _ => (3 + i * 2) * GB + i * 37 * MB };
            return new object?[] { $"mb{i}", $"{first} {last}", $"{char.ToLowerInvariant(first[0])}.{last.ToLowerInvariant()}@{domain}", (int)(size * 100 / limit), size, i == 0 ? "Voll, kann nichts senden" : i == 1 ? "Fast voll" : "In Ordnung", "Benutzer", i % 3 == 2 ? "DB02" : "DB01", 60_300 - i * 3100, null, now.AddHours(-1 - i * 5), limit, null, 46, 0, 1, i == 0 ? "bad" : i == 1 ? "warn" : "ok" };
        }).ToList();
        boxes.Insert(2, ["mb-einkauf", "Einkauf", $"einkauf@{domain}", 61, 28 * GB, "In Ordnung", "Gemeinsam", "DB01", 41_900, "einkauf@extern.example", now.AddHours(-7), limit, null, 46, 1, 1, "ok"]);
        boxes.Add(["mb-scan", "Scanner", $"scan@{domain}", 4, GB + 800 * MB, "In Ordnung", "Benutzer", "DB02", 4_200, null, now.AddDays(-214), limit, null, 46, 0, 1, "ok"]);
        boxes.Add(["mb-raum", "Besprechungsraum", $"besprechung@{domain}", 1, 300 * MB, "In Ordnung", "Raum", "DB02", 900, null, now.AddDays(-2), limit, null, 46, 0, 1, "ok"]);
        return State(new JsonObject(),
            ("server", Rows("id title product state updated build role mode address free protection mailsIn failed maintenance can tone", [m.Name, m.Name, "Exchange SE", "In Betrieb", now.AddDays(-75), "15.2.2562.35", "Postfach", "Einzelner Server", $"mail.{domain}", 61 * GB, "An", 126, 4, 0, 1, "ok"])),
            ("components", Rows("id title text state by tone", [.. new[] { ("Transport", "Verteilt Mails im Haus und nach außen"), ("Transport nach außen", "Nimmt Mails aus dem Internet an"), ("Outlook im Web", "Postfach im Browser"), ("Webdienste", "Kalender, Mac und andere Programme"), ("ActiveSync", "Handys und Tablets"), ("MAPI über HTTP", "Outlook am PC"), ("AutoDiscover", "Richtet Outlook und Handys ein"), ("Überwachung", "Prüft Exchange laufend selbst") }.Select(c => new object?[] { c.Item1, c.Item1, c.Item2, "Aktiv", null, "ok" })])),
            ("databases", Rows("id title path state size empty mailboxes backup backupKind logs logSize free circular mounted can tone",
                ["DB01", "DB01", @"E:\Datenbanken\DB01\DB01.edb", "Eingebunden", 288 * GB, 12 * GB, 11, Night(now).AddHours(-4), "Vollständig", 214, 214 * MB, 388 * GB, "Aus", 1, 1, "ok"], ["DB02", "DB02", @"E:\Datenbanken\DB02\DB02.edb", "Eingebunden", 124 * GB, 3 * GB, 6, now.AddDays(-6), "Vollständig", 18_400, 18 * GB, 388 * GB, "Aus", 1, 1, "ok"])),
            ("mailboxes", Rows("id title mail used size state kind database items forward last limit archive limitGb outside can tone", [.. boxes])),
            ("queues", Rows("id title kind state count oldest next error suspended retry can tone", ["q1", "partner.example", "Ins Internet", "Wartet auf neuen Versuch", 38, now.AddMinutes(-126), now.AddMinutes(4), "Der andere Server antwortet nicht.\n421 4.4.2 Connection dropped due to SocketError", 0, 1, 1, "bad"], ["q2", "db01", "In Postfächer", "Aktiv", 1, now.AddSeconds(-20), null, null, 0, 0, 1, "ok"])),
            ("services", Running(("MSExchangeIS", "Informationsspeicher", true), ("MSExchangeTransport", "Transport (Versand und Empfang)", true), ("MSExchangeFrontEndTransport", "Transport nach außen", true), ("MSExchangeADTopology", "Verbindung zum Active Directory", true), ("MSExchangeHM", "Integritätsüberwachung", true), ("W3SVC", "Webdienste (IIS)", true))));
    }

    // ---- Webserver ----
    private const string WebHead = "id title product state config sites ports connections errors started source path problem type run check reload restart tone";
    private const string SiteHead = "id instance title folder state hosts target cert expires pool errors log type run poolRun thumb tone", PoolHead = "id instance title state memory runtime identity sites started reason run crashed tone", ErrorHead = "id instance title site code count last meaning server type tone";

    private static JsonObject Web(DemoMachine m, DateTimeOffset now)
    {
        var domain = Host(m);
        DateTimeOffset Day(int days) => now.AddDays(days);
        if (!m.Windows)
        {
            var first = m.Site == 5 ? "portal" : "cloud";
            return State(new JsonObject(),
                ("instances", Rows(WebHead, ["nginx", "nginx", "nginx 1.24.0", "Läuft", m.Site == 5 ? "Fehlerhaft" : "In Ordnung", m.Site == 5 ? 3 : 1, "80, 443", 41, m.Site == 5 ? 12 : 0, now.AddDays(-12), "Paket", "/etc/nginx/nginx.conf", m.Site == 5 ? "/etc/nginx/sites-enabled/shop.conf, Zeile 24: unknown directive \"proxy_pas\"" : null, "nginx", 1, 1, 1, 1, m.Site == 5 ? "bad" : "ok"])),
                ("sites", Rows(SiteHead, [.. new object?[][] { [$"nginx|{first}", "nginx", first, $"/etc/nginx/sites-enabled/{first}.conf", "Läuft", $"https://{first}.{domain}", "http://127.0.0.1:8080", $"{first}.{domain}", Day(29), null, 0, null, "nginx", 1, null, null, "ok"] },
                    .. When(m.Site == 5, ["nginx|shop", "nginx", "shop", "/etc/nginx/sites-enabled/shop.conf", "Läuft", $"https://shop.{domain}", "http://127.0.0.1:3000", $"shop.{domain}", Day(9), null, 12, null, "nginx", 1, null, null, "ok"]), .. When(m.Site == 5, ["nginx|status", "nginx", "status", "/etc/nginx/sites-enabled/status.conf", "Läuft", $"https://status.{domain}", "http://127.0.0.1:3001", $"status.{domain}", Day(71), null, 0, null, "nginx", 1, null, null, "ok"])])),
                ("errors", m.Site == 5 ? Rows(ErrorHead, ["nginx|shop|502|/kasse", "nginx", "/kasse", "shop", "502", 12, now.AddMinutes(-31), "Das Programm hinter der Seite läuft nicht", 1, "nginx", "bad"], ["nginx|shop|404|/alt.php", "nginx", "/alt.php", "shop", "404", 84, now.AddMinutes(-4), "Diese Seite gibt es nicht", 0, "nginx", "outline"]) : new JsonArray()));
        }
        var mail = m.Has("exchange");
        return State(new JsonObject(),
            ("instances", Rows(WebHead, ["iis", "IIS", "IIS 10.0", "Läuft", "In Ordnung", mail ? 2 : 4, mail ? "80, 443, 444" : "80, 443, 8080, 8088", mail ? 212 : 17, mail ? 3 : 57, now.AddDays(-12), "Rolle von Windows", @"C:\Windows\System32\inetsrv\config\applicationHost.config", null, "iis", 1, 0, 0, 1, "ok"])),
            ("sites", mail ? Rows(SiteHead, ["iis|1", "iis", "Default Web Site", @"C:\inetpub\wwwroot", "Läuft", $"https://mail.{domain}\nhttp://*", null, $"mail.{domain}", Day(-3), "DefaultAppPool", 3, @"C:\inetpub\logs\LogFiles\W3SVC1", "iis", 1, 1, Thumb(m, $"mail.{domain}"), "ok"], ["iis|2", "iis", "Exchange Back End", @"C:\Program Files\Microsoft\Exchange Server\V15\ClientAccess", "Läuft", "https://*:444", null, "Microsoft Exchange Server Auth Certificate", Day(900), "DefaultAppPool", 0, @"C:\inetpub\logs\LogFiles\W3SVC2", "iis", 1, 1, null, "ok"])
                : Rows(SiteHead, ["iis|1", "iis", "Intranet", @"C:\inetpub\wwwroot", "Läuft", $"https://intranet.{domain}", null, $"intranet.{domain}", Day(12), "DefaultAppPool", 2, @"C:\inetpub\logs\LogFiles\W3SVC1", "iis", 1, 1, Thumb(m, $"intranet.{domain}"), "ok"],
                    ["iis|2", "iis", "Buchung", @"D:\Web\buchung", "Anwendungspool steht", $"https://buchung.{domain}\nhttps://www.{domain}", null, $"*.{domain}", Day(143), "Buchung", 55, @"C:\inetpub\logs\LogFiles\W3SVC2", "iis", 1, 0, Thumb(m, $"*.{domain}"), "bad"],
                    ["iis|3", "iis", "Schnittstelle Kasse", @"D:\Web\kasse", "Läuft", "http://*:8080", null, null, null, "Kasse", 0, @"C:\inetpub\logs\LogFiles\W3SVC3", "iis", 1, 1, null, "ok"], ["iis|4", "iis", "Alte Webseite", @"D:\Web\alt", "Angehalten", "http://*:8088", null, null, null, "Alt", 0, null, "iis", 0, 0, null, "outline"])),
            ("pools", mail ? Rows(PoolHead, ["iis|DefaultAppPool", "iis", "DefaultAppPool", "Läuft", 212 * MB, "4.0", "ApplicationPoolIdentity", "Default Web Site", now.AddHours(-9), null, 1, 0, "ok"], ["iis|MSExchangeOWAAppPool", "iis", "MSExchangeOWAAppPool", "Läuft", 1400 * MB, "4.0", "LocalSystem", "Default Web Site", now.AddHours(-9), null, 1, 0, "ok"])
                : Rows(PoolHead, ["iis|Buchung", "iis", "Buchung", "Angehalten", null, "4.0", "ApplicationPoolIdentity", "Buchung", null, "Der Prozess ist mehrmals kurz hintereinander abgestürzt, deshalb hat ihn der IIS abgeschaltet.", 0, 1, "bad"], ["iis|DefaultAppPool", "iis", "DefaultAppPool", "Läuft", 212 * MB, "4.0", "ApplicationPoolIdentity", "Intranet", now.AddHours(-9), null, 1, 0, "ok"],
                    ["iis|Kasse", "iis", "Kasse", "Läuft", 486 * MB, "Ohne (.NET Core, PHP, nur Dateien)", @"HOTEL\svc-kasse", "Schnittstelle Kasse", now.AddDays(-2), null, 1, 0, "ok"], ["iis|Alt", "iis", "Alt", "Angehalten", null, "2.0", "ApplicationPoolIdentity", "Alte Webseite", null, null, 0, 0, "outline"])),
            ("errors", mail ? Rows(ErrorHead, ["iis|1|500|/owa/service.svc", "iis", "/owa/service.svc", "Default Web Site", "500", 3, now.AddHours(-4), "Das Programm der Seite ist abgestürzt", 1, "iis", "bad"])
                : Rows(ErrorHead, ["iis|2|503|/zimmer/suche", "iis", "/zimmer/suche", "Buchung", "503", 51, now.AddMinutes(-6), "Die Seite ist überlastet oder abgeschaltet", 1, "iis", "bad"], ["iis|2|500|/api/preise", "iis", "/api/preise", "Buchung", "500", 4, now.AddHours(-5), "Das Programm der Seite ist abgestürzt", 1, "iis", "bad"],
                    ["iis|1|500.19|/dokumente/upload", "iis", "/dokumente/upload", "Intranet", "500.19", 2, now.AddHours(-11), "Die Datei web.config ist fehlerhaft", 1, "iis", "bad"], ["iis|1|404|/favicon.ico", "iis", "/favicon.ico", "Intranet", "404", 26, now.AddMinutes(-40), "Diese Seite gibt es nicht", 0, "iis", "outline"])),
            ("services", Running(("W3SVC", "WWW-Publishingdienst (IIS)", true), ("WAS", "Prozessaktivierung (IIS)", true))));
    }
    private static object?[][] When(bool yes, object?[] row) => yes ? [row] : [];
    internal static string Thumb(DemoMachine m, string subject) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(m.Name + subject)));

    /// <returns>false = der gemeinsame Weg reicht.</returns>
    private static bool DataSpecial(string op, List<JsonObject> chosen, JsonObject? tables, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        string Of(string key) => values.GetValueOrDefault(key) ?? "";
        void Set(string column, int on, string state, string tone) { foreach (var r in chosen) (r[column], r["state"], r["tone"]) = (on, state, tone); }
        IEnumerable<JsonObject> Mine(string table, string instance) => (tables?[table] as JsonArray ?? []).OfType<JsonObject>().Where(r => r["instance"]?.ToString() == instance);
        void Access(string level)
        {
            foreach (var r in chosen)
            {
                var can = level == "manage" ? 1 : 0;
                (r["access"], r["accessText"], r["can"], r["tone"]) = (level, level switch { "manage" => "Ansehen und bedienen", "view" => "Nur ansehen", _ => "Kein Zugriff" }, can, level == "none" ? "warn" : "ok");
                r.Remove("note");
                foreach (var table in new[] { "databases", "jobs", "sessions", "settings" })
                    foreach (var x in Mine(table, r["id"]!.ToString()))
                    {
                        x["can"] = can;
                        if (level != "none" && x.Remove("locked")) (x["state"], x["online"], x["tone"], x["model"], x["log"], x["logSize"], x["users"]) = ("Online", 1, "warn", "Einfach protokolliert", 9, 100 * MB, 1);
                    }
            }
        }
        // Lange Aufträge stehen beim echten Gerät unter „Aufträge“.
        void Ran(string title, IEnumerable<string> targets)
        {
            if (tables is null) return;
            if (tables["runs"] is not JsonArray runs) tables["runs"] = runs = [];
            foreach (var t in targets) runs.Insert(0, Rows("id title target state start end message run tone", [$"demo{runs.Count}|{now.ToUnixTimeMilliseconds()}", title, t, "Erfolgreich", now, now.AddSeconds(38), "Dauerte 38 Sekunden.", 0, "ok"])[0]!.DeepClone());
        }
        string Name(JsonObject r) => r["title"]?.ToString() ?? "";
        switch (op)
        {
            case "access.grant": Access(Of("level")); return true;
            case "access.revoke": Access("none"); return true;
            case "backup.all": chosen = [.. chosen.SelectMany(i => Mine("databases", i["id"]!.ToString())).Where(d => d["online"]?.ToString() != "0" && d["system"]?.ToString() != "1")]; goto case "db.backup";
            case "db.backup": foreach (var r in chosen) { r["backup"] = now.ToUnixTimeMilliseconds(); if (r["tone"]?.ToString() == "warn" && r["log"]?.ToString() != "86") r["tone"] = "ok"; if (r.ContainsKey("backupBy") || r.ContainsKey("model")) r["backupBy"] = Of("copy") == "0" ? "Vollständig" : "Kopie"; } Ran("Sichern", chosen.Select(Name)); return true;
            case "db.check": foreach (var r in chosen) r["check"] = now.ToUnixTimeMilliseconds(); Ran("Auf Schäden prüfen", chosen.Select(Name)); return true;
            case "db.shrink": foreach (var r in chosen) (r["logSize"], r["log"], r["tone"]) = ((int.TryParse(Of("target"), out var mb) ? mb : 1024) * MB, 40, "ok"); return true;
            case "db.vacuum": foreach (var r in chosen) { r.Remove("dead"); r["age"] = 2; } Ran("Aufräumen", chosen.Select(Name)); return true;
            case "db.optimize": foreach (var r in chosen) r["waste"] = 0; Ran("Prüfen und optimieren", chosen.Select(Name)); return true;
            case "db.online": Set("online", 1, "Online", "ok"); return true;
            case "db.offline": Set("online", 0, "Offline", "bad"); return true;
            case "job.start": Set("running", 1, "Läuft seit wenigen Sekunden", "info"); return true;
            case "job.stop": Set("running", 0, "Abgebrochen", "warn"); return true;
            case "job.on" or "job.off": foreach (var r in chosen) (r["enabled"], r["on"]) = op == "job.on" ? (1, "An") : (0, "Aus"); return true;
            case "session.kill": foreach (var r in chosen) r.Parent?.AsArray().Remove(r); return true;
            case "session.cancel": Set("active", 0, "Ruht", "outline"); return true;
            case "user.on": Set("on", 1, "Erlaubt", "ok"); return true;
            case "user.off": Set("on", 0, "Gesperrt", "outline"); return true;
            case "setting.set": foreach (var r in chosen) { r["value"] = Of("value"); if (r.ContainsKey("shown")) r["shown"] = r["shown"]?.ToString() is "An" or "Aus" ? Of("value") == "1" ? "An" : "Aus" : Of("value"); if (r["title"]?.ToString() == "xp_cmdshell") (r["tone"], r["edit"], r["advice"]) = ("ok", 0, null); } return true;
            case "instance.restart" or "instance.reload": foreach (var r in chosen) { if (op == "instance.restart") r["started"] = now.ToUnixTimeMilliseconds(); } return true;
            case "maintenance.on": Set("maintenance", 1, "Wartung", "warn"); return true;
            case "maintenance.off": Set("maintenance", 0, "In Betrieb", "ok"); return true;
            case "db.mount": Set("mounted", 1, "Eingebunden", "ok"); return true;
            case "db.dismount": Set("mounted", 0, "Getrennt", "bad"); return true;
            case "mailbox.quota":
                foreach (var r in chosen)
                {
                    var gb = int.TryParse(Of("gb"), out var n) && n > 0 ? n : 46;
                    var used = (int)Math.Min(100, (r["size"]?.GetValue<long>() ?? 0) * 100 / (gb * GB));
                    (r["limitGb"], r["limit"], r["used"], r["state"], r["tone"]) = (gb, gb * GB, used, used >= 100 ? "Voll, kann nichts senden" : used >= 90 ? "Fast voll" : "In Ordnung", used >= 100 ? "bad" : used >= 90 ? "warn" : "ok");
                }
                return true;
            case "queue.retry": foreach (var r in chosen) r["next"] = now.ToUnixTimeMilliseconds(); return true;
            case "queue.suspend": Set("suspended", 1, "Angehalten", "warn"); return true;
            case "queue.resume": Set("suspended", 0, "Aktiv", "ok"); return true;
            case "site.start" or "site.restart" or "pool.start" or "pool.recycle":
                Set("run", 1, "Läuft", "ok");
                foreach (var r in chosen.Where(_ => op.StartsWith("pool.", StringComparison.Ordinal))) { (r["crashed"], r["started"]) = (0, now.ToUnixTimeMilliseconds()); r.Remove("reason"); foreach (var s in Mine("sites", "iis").Where(s => s["pool"]?.ToString() == Name(r) && s["run"]?.ToString() == "1")) (s["state"], s["tone"], s["poolRun"]) = ("Läuft", "ok", 1); }
                return true;
            case "site.stop" or "pool.stop":
                Set("run", 0, "Angehalten", op == "site.stop" ? "bad" : "outline");
                foreach (var r in chosen.Where(_ => op == "pool.stop")) foreach (var s in Mine("sites", "iis").Where(s => s["pool"]?.ToString() == Name(r) && s["run"]?.ToString() == "1")) (s["state"], s["tone"], s["poolRun"]) = ("Anwendungspool steht", "bad", 0);
                return true;
            default: return false;
        }
    }

    private static JsonObject? DataAnswer(ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, DateTimeOffset now)
    {
        JsonObject Found(string columns, params object?[][] rows) => new() { ["rows"] = Rows(columns, rows) };
        // Kennung eines Fehlers: Webserver, Seite, Code und Adresse.
        var (code, path) = ids.FirstOrDefault()?.Split('|', 4) is [_, _, var c, var a] ? (c, a) : ("503", "/");
        return op.Key switch
        {
            "config.check" => new() { ["facts"] = new JsonObject { ["Ergebnis"] = "In Ordnung" } },
            "access.command" => new() { ["facts"] = new JsonObject { ["Befehl"] = values.GetValueOrDefault("level") == "manage" ? "USE [master];\nIF SUSER_ID(N'NT AUTHORITY\\SYSTEM') IS NULL CREATE LOGIN [NT AUTHORITY\\SYSTEM] FROM WINDOWS;\nALTER SERVER ROLE [sysadmin] ADD MEMBER [NT AUTHORITY\\SYSTEM];" : "USE [master];\nIF SUSER_ID(N'NT AUTHORITY\\SYSTEM') IS NULL CREATE LOGIN [NT AUTHORITY\\SYSTEM] FROM WINDOWS;\nGRANT VIEW SERVER STATE TO [NT AUTHORITY\\SYSTEM];\nGRANT VIEW ANY DEFINITION TO [NT AUTHORITY\\SYSTEM];" } },
            "db.sessions" => Found("title user program count last", ["HAN-PC-01", @"METALLBAU\t.muster", "Warenwirtschaft", 4, now.AddMinutes(-2)], ["HAN-PC-02", @"METALLBAU\s.probe", "Warenwirtschaft", 3, now.AddSeconds(-12)], ["HAN-PC-HALLE", @"METALLBAU\lager", "Warenwirtschaft", 2, now.AddMinutes(-5)]),
            "job.history" => Found("title step result duration message tone", [now.AddMinutes(-15), "1, Protokolle sichern", "Fehlgeschlagen", "12 Sekunden", "Betriebssystemfehler 112 (Es steht nicht genug Speicherplatz auf dem Datenträger zur Verfügung.)", "bad"], [now.AddMinutes(-75), "1, Protokolle sichern", "Fehlgeschlagen", "11 Sekunden", "Betriebssystemfehler 112 (Es steht nicht genug Speicherplatz auf dem Datenträger zur Verfügung.)", "bad"], [now.AddHours(-3), "Ganzer Job", "Erfolgreich", "46 Sekunden", null, "ok"]),
            "mail.trace" => Found("title from to subject state way size tone", [now.AddHours(-9), "bestellung@kunde.example", "einkauf@logistik.example", "Bestellung 4711", "Zugestellt", "Angenommen\nZugestellt nach 2 Sekunden", 84_000, "ok"], [now.AddHours(-12), "rechnung@kunde.example", "einkauf@logistik.example", "Rechnung Dezember", "Abgewiesen", "Angenommen\nAnhang größer als 35 MB", 41 * MB, "bad"]),
            "queue.mails" => Found("title from to subject size error", [now.AddMinutes(-126), "o.vorlage@logistik.example", "info@partner.example", "Angebot Lagerfläche", 220_000, "421 4.4.2 Connection dropped due to SocketError"], [now.AddMinutes(-94), "einkauf@logistik.example", "auftrag@partner.example", "Bestellung 2291", 61_000, "421 4.4.2 Connection dropped due to SocketError"]),
            "error.lines" => Found("title method address code", [now.AddMinutes(-6), "GET", path, code], [now.AddMinutes(-7), "GET", path, code], [now.AddMinutes(-9), "POST", path, code]),
            _ => null,
        };
    }
}
