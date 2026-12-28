using System.Globalization;
using Bastion.Server.ServerRoles.Services;
using Bastion.Shared.Contracts;
using static Bastion.Server.ServerRoles.Services.InsightBuilder;
using Row = System.Collections.Generic.IReadOnlyDictionary<string, object?>;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>SQL Server, PostgreSQL, MySQL und MariaDB, Exchange und Webserver (ab 0.104.0).</summary>
public static partial class ServiceInsights
{
    private const double GB = 1L << 30;
    private static string Id(Row r) => Text(r, "id");
    private static string Of(Row r) => Text(r, "instance");
    private static string Title(Row r) => Text(r, "title");
    private static DateTimeOffset? Date(string day) => DateTimeOffset.TryParse(day, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>Alles, was über eine Instanz bekannt ist, so wie es die Beschreibung aufzählt.</summary>
    private static void InstanceCard(InsightBuilder i, ServerService service, string table, string instances)
    {
        foreach (var row in i.Rows(table))
            i.Card(Title(row), service.Table(table)!.Columns.Where(c => c.Key != "title" && c.Type != "hidden").Select(c => F(c.Type == "sub" ? "Version" : c.Title, c.Type switch
            {
                "date" => Time(row, c.Key) is { } at ? At(at) : null, "day" => Time(row, c.Key) is { } day ? Day(day) : null,
                "bytes" => Number(row, c.Key) is { } bytes ? Bytes(bytes) : null, "num" => Number(row, c.Key) is { } n ? N(n) : null, _ => Text(row, c.Key),
            }, c.Type is "mono" or "badge" ? c.Type : "", c.Type == "badge" ? CardTone(row, c.Key) : "")), instance: instances.Length > 0 ? Id(row) : "");
    }
    private static string CardTone(Row row, string column) => column switch
    {
        "accessText" => Text(row, "access") == "manage" ? "ok" : Text(row, "access") == "view" ? "info" : "warn",
        "config" => Text(row, "problem").Length > 0 ? "bad" : "ok",
        "state" when Number(row, "run") == 1 && Text(row, "state") == "Läuft" => "ok",
        _ => Text(row, "tone"),
    };

    /// <summary>Ende der Unterstützung durch den Hersteller.</summary>
    private static void Support(InsightBuilder i, string product, DateTimeOffset? until, string table, string id, string instance)
    {
        if (until is not { } end) return;
        var days = i.DaysTo(end);
        if (days < 0) i.Bad($"{product} bekommt keine Sicherheitsupdates mehr", $"Der Hersteller hat die Unterstützung am {Day(end)} beendet. Plane den Umstieg auf eine neuere Version.", table, id, instance: instance);
        else if (days < 180) i.Warn($"{product} bekommt nur noch bis {Day(end)} Sicherheitsupdates", "Plane den Umstieg auf eine neuere Version.", table, id, instance: instance);
    }

    private static string Ago(InsightBuilder i, DateTimeOffset at) => (i.Now - at).TotalHours switch { < 1 => "vor weniger als einer Stunde", < 2 => "vor einer Stunde", < 48 and var h => $"vor {N(Math.Floor(h))} Stunden", var h => $"vor {N(Math.Floor(h / 24))} Tagen" };

    /// <summary>Datenbanken ohne frische Sicherung. Eine Meldung für alle, sonst steht bei vielen Datenbanken alles voll.</summary>
    private static string Backups(InsightBuilder i, IReadOnlyList<Dictionary<string, object?>> all, string instance)
    {
        if (all.Count == 0) return "";
        var never = all.Where(d => Time(d, "backup") is null).ToList();
        var old = all.Where(d => Time(d, "backup") is { } at && i.Now - at > TimeSpan.FromDays(2)).OrderBy(d => Time(d, "backup")).ToList();
        if (never.Count > 0) i.Bad(never.Count == 1 ? $"„{Title(never[0])}“ wurde noch nie gesichert" : $"{N(never.Count)} Datenbanken wurden noch nie gesichert", $"{(never.Count == 1 ? "" : Names(never.Select(Title)) + ". ")}Fällt der Server aus, sind diese Daten weg. Sicherungen der ganzen virtuellen Maschine tauchen hier nur auf, wenn sie die Datenbank mit einbeziehen.", "databases", never.Count == 1 ? Id(never[0]) : "", never.Count == 1 ? "db.backup" : "", instance);
        if (old.Count > 0)
        {
            var (text, bad) = ($"{(old.Count == 1 ? "" : Names(old.Select(Title)) + ". ")}Die älteste ist von {At(Time(old[0], "backup")!.Value)}.", i.Now - Time(old[0], "backup") > TimeSpan.FromDays(7));
            var title = old.Count == 1 ? $"Die Sicherung von „{Title(old[0])}“ ist alt" : $"Die Sicherungen von {N(old.Count)} Datenbanken sind alt";
            if (bad) i.Bad(title, text, "databases", old.Count == 1 ? Id(old[0]) : "", old.Count == 1 ? "db.backup" : "", instance); else i.Warn(title, text, "databases", old.Count == 1 ? Id(old[0]) : "", old.Count == 1 ? "db.backup" : "", instance);
        }
        var oldest = all.Select(d => Time(d, "backup")).OfType<DateTimeOffset>().DefaultIfEmpty().Min();
        i.Tile("Älteste Sicherung", oldest == default ? "Keine" : Ago(i, oldest), never.Count > 0 ? $"{N(never.Count)} ohne Sicherung" : "alle Datenbanken gesichert", never.Count > 0 ? "bad" : old.Count > 0 ? "warn" : "", "databases", instance);
        return never.Count + old.Count == 0 ? ", alle gesichert" : "";
    }

    private static void Blocked(InsightBuilder i, IReadOnlyList<Dictionary<string, object?>> sessions, string instance)
    {
        // Kurzes Warten ist normal. Erst wenn jemand seit Minuten steht, lohnt sich ein Eingriff.
        var waiting = sessions.Where(s => Number(s, "blockedBy") > 0 && Time(s, "since") is { } at && i.Now - at > TimeSpan.FromMinutes(2)).ToList();
        foreach (var root in sessions.Where(s => Number(s, "blocks") > 0 && Number(s, "blockedBy") is null or 0 && waiting.Any(w => Number(w, "blockedBy") == Number(s, "title"))).Take(3))
            i.Warn($"Sitzung {Title(root)} hält andere auf", $"{(Text(root, "user") is { Length: > 0 } user ? $"Benutzer {user}" : "Jemand")}{(Text(root, "device") is { Length: > 0 } from ? $" ({from})" : "")} sperrt Daten, auf die {N(Number(root, "blocks") ?? 1, "1 andere Sitzung wartet", "andere Sitzungen warten")}.", "sessions", Id(root), "session.kill", instance);
    }

    // ---- SQL Server ----
    /// <summary>Ende des erweiterten Supports je Hauptversion.</summary>
    private static readonly Dictionary<string, string> MssqlEnd = new() { ["10"] = "2019-07-09", ["11"] = "2022-07-12", ["12"] = "2024-07-09", ["13"] = "2026-07-14", ["14"] = "2027-10-12", ["15"] = "2030-01-08", ["16"] = "2033-01-11", ["17"] = "2036-01-06" };

    private static string Mssql(InsightBuilder i)
    {
        var (said, backed) = (new List<string>(), "");
        foreach (var x in i.Rows("instances"))
        {
            var (id, major) = (Id(x), Text(x, "build").Split('.')[0]);
            List<Dictionary<string, object?>> Mine(string table) => [.. i.Rows(table).Where(r => Of(r) == id)];
            var product = string.Join(' ', Text(x, "product").Split(' ').Take(3));
            Support(i, product, MssqlEnd.TryGetValue(major, out var end) ? Date(end) : null, "instances", id, id);
            var (dbs, jobs, sessions) = (Mine("databases"), Mine("jobs"), Mine("sessions"));
            var own = dbs.Where(d => !On(d, "system")).ToList();
            var access = Text(x, "access") is "view" or "manage";
            if (On(x, "run") && !access)
                i.Info("Bastion darf in diesen SQL Server noch nicht hinein", "Bis dahin siehst du nur Dienst, Version und Dateien. Richte den Zugriff einmal ein, dann kommen Sicherungen, Jobs und Sitzungen dazu.", "instances", id, "access.grant", id);
            i.Tile("Datenbanken", N(own.Count), $"zusammen {Bytes(own.Sum(d => Number(d, "size") ?? 0))}", own.Any(d => Text(d, "tone") == "bad" && Text(d, "state") != "Offline") ? "bad" : "", "databases", id);
            foreach (var d in own.Where(d => Text(d, "tone") == "bad" && Text(d, "state") != "Offline").Take(5))
                i.Bad($"Die Datenbank „{Title(d)}“ ist nicht erreichbar", $"Zustand: {Text(d, "state")}. Prüfe zuerst, ob ihre Dateien noch da sind und auf dem Laufwerk Platz ist.", "databases", Id(d), instance: id);
            if (access)
            {
                if (i.State.Errors?.ContainsKey("backup") != true) backed = Backups(i, [.. own.Where(d => On(d, "online"))], id);
                foreach (var d in dbs.Where(d => On(d, "full") && Number(d, "log") >= 80 && Number(d, "logSize") >= GB).Take(3))
                    i.Warn($"Das Protokoll von „{Title(d)}“ ist zu {N(Number(d, "log") ?? 0)} % voll", "Es wächst, bis der Datenträger voll ist. Bei „Vollständig protokolliert“ leeren es nur Sicherungen des Protokolls. Braucht ihr die nicht, stell im Management Studio auf „Einfach“ um.", "databases", Id(d), instance: id);
                // Express hört bei dieser Größe auf zu speichern. Das Protokoll zählt nicht mit.
                if (On(x, "express"))
                    foreach (var d in own.Where(d => (Number(d, "size") - Number(d, "logSize")) / GB >= (major is "17" ? 50 : 10) * 0.85))
                        i.Bad($"„{Title(d)}“ erreicht bald die Grenze der Express-Ausgabe", $"Sie ist {Bytes((Number(d, "size") - Number(d, "logSize")) ?? 0)} groß, erlaubt sind {(major is "17" ? 50 : 10)} GB. Danach lässt sich nichts mehr speichern.", "databases", Id(d), instance: id);
                var unchecked_ = own.Count(d => On(d, "online") && !(Time(d, "check") is { } at && i.Now - at < TimeSpan.FromDays(35)));
                if (unchecked_ > 0) i.Info(unchecked_ == 1 ? "1 Datenbank wurde lange nicht auf Schäden geprüft" : $"{N(unchecked_)} Datenbanken wurden lange nicht auf Schäden geprüft", "Einmal im Monat ist üblich. Schäden fallen sonst erst auf, wenn auch die Sicherungen sie schon enthalten.", "databases", instance: id);
                var failed = jobs.Where(j => On(j, "enabled") && Text(j, "tone") == "bad").ToList();
                foreach (var j in failed.Take(3))
                    i.Warn($"Der Job „{Title(j)}“ ist fehlgeschlagen", $"{(Number(j, "fails") > 1 ? $"{N(Number(j, "fails")!.Value)} Mal hintereinander. " : "")}{Text(j, "message")}", "jobs", Id(j), "job.history", id);
                if (!On(x, "agent") && jobs.Any(j => On(j, "enabled") && Time(j, "next") is not null)) i.Warn("Der SQL Server-Agent läuft nicht", "Ohne ihn startet kein Job, auch keine Sicherung nach Zeitplan.", "services", instance: id);
                if (jobs.Count > 0) i.Tile("Agent-Jobs", N(jobs.Count), failed.Count > 0 ? $"{N(failed.Count)} fehlgeschlagen" : jobs.Count(j => On(j, "running")) is > 0 and var busy ? $"{N(busy)} laufen gerade" : "keine Fehler", failed.Count > 0 ? "warn" : "", "jobs", id);
                Blocked(i, sessions, id);
                i.Tile("Sitzungen", N(sessions.Count), sessions.Count(s => Number(s, "blockedBy") > 0) is > 0 and var stuck ? $"{N(stuck)} warten auf andere" : "", table: "sessions", instance: id);
                foreach (var s in Mine("settings"))
                    if (Id(s).EndsWith("|xp_cmdshell", StringComparison.Ordinal) && Text(s, "value") == "1") i.Warn("„xp_cmdshell“ ist an", "Damit kann der SQL Server Befehle in Windows ausführen. Angreifer nutzen das gern. Schalte es aus, wenn kein Programm es braucht.", "settings", Id(s), "setting.set", id);
                    else if (Id(s).EndsWith("|max server memory (MB)", StringComparison.Ordinal) && Text(s, "tone") == "warn") i.Info("Der SQL Server darf den ganzen Arbeitsspeicher nehmen", $"Für Windows und andere Programme kann es dann eng werden.{(Text(s, "advice") is { Length: > 0 } advice ? $" Vorschlag: {advice}." : "")}", "settings", Id(s), "setting.set", id);
                    else if (Id(s).EndsWith("|sa", StringComparison.Ordinal) && Text(s, "tone") == "warn") i.Info("Das Konto „sa“ ist an", "Jeder Angreifer kennt diesen Namen. Schalte es im Management Studio aus, wenn es kein Programm benutzt.", "settings", Id(s), instance: id);
            }
            if (Number(x, "free") is { } free && free < 5 * GB) i.Warn("Auf dem Laufwerk für Sicherungen ist kaum noch Platz", $"Frei sind {Bytes(free)}.", "instances", id, instance: id);
            said.Add($"{product}, {N(own.Count, "1 Datenbank", "Datenbanken")}");
        }
        InstanceCard(i, ServerServices.Mssql, "instances", "instances");
        return said.Count == 1 ? said[0] + backed : $"{N(said.Count)} Instanzen, {N(i.Rows("databases").Count(d => !On(d, "system")), "1 Datenbank", "Datenbanken")}";
    }

    // ---- PostgreSQL, MySQL, MariaDB ----
    private static string Postgres(InsightBuilder i) => OpenDb(i, ServerServices.Postgres);
    private static string Mysql(InsightBuilder i) => OpenDb(i, ServerServices.Mysql);

    private static string OpenDb(InsightBuilder i, ServerService service)
    {
        var said = new List<string>();
        foreach (var x in i.Rows("instances"))
        {
            var (id, product) = (Id(x), Text(x, "product"));
            List<Dictionary<string, object?>> Mine(string table) => [.. i.Rows(table).Where(r => Of(r) == id)];
            var name = product.Split(' ')[0] is { Length: > 0 } brand ? brand : service.Title;
            if (!On(x, "run")) i.Bad($"{name} läuft nicht", $"„{Title(x)}“ ist gestoppt. Programme, die diese Datenbanken brauchen, stehen still.", "instances", id, "instance.restart", id);
            else if (!On(x, "can") && Text(x, "note") is { Length: > 0 } why) i.Info($"Bastion sieht nur einen Teil von „{Title(x)}“", why, "instances", id, instance: id);
            Support(i, string.Join(' ', product.Split(' ').Take(2)), Time(x, "support"), "instances", id, id);
            var (dbs, sessions) = (Mine("databases"), Mine("sessions"));
            if (Number(x, "max") is > 0 and var max && Number(x, "used") is { } used)
            {
                var percent = Math.Floor(used / max * 100);
                i.Tile("Verbindungen", N(used), $"von höchstens {N(max)}", PercentTone(percent), "sessions", id);
                if (percent >= 80) (percent >= 95 ? (Func<string, string, string, string, string, string, InsightBuilder>)i.Bad : i.Warn)($"Fast alle Verbindungen von „{Title(x)}“ sind belegt", $"{N(used)} von {N(max)}. Sind alle weg, bekommen Programme nur noch Fehler.", "sessions", "", "", id);
            }
            if (Number(x, "free") is { } free && free < 5 * GB) i.Warn("Auf dem Laufwerk der Datenbanken ist kaum noch Platz", $"Frei sind {Bytes(free)}. Ist es voll, nimmt {name} nichts mehr an.", "instances", id, instance: id);
            if (On(x, "can"))
            {
                i.Tile("Datenbanken", N(dbs.Count), $"zusammen {Bytes(dbs.Sum(d => Number(d, "size") ?? 0))}", table: "databases", instance: id);
                var saved = dbs.Select(d => Time(d, "backup")).OfType<DateTimeOffset>().ToList();
                if (saved.Count > 0) i.Tile("Gesichert über Bastion", Ago(i, saved.Max()), $"{N(saved.Count)} von {N(dbs.Count)} Datenbanken", table: "databases", instance: id);
                foreach (var d in dbs.Where(d => Number(d, "age") >= 60).Take(3))
                    i.Bad($"„{Title(d)}“ muss aufgeräumt werden", $"Die Zählung der Transaktionen ist zu {N(Math.Floor(Number(d, "age")!.Value))} % verbraucht. Am Ende nimmt PostgreSQL nichts mehr an.", "databases", Id(d), "db.vacuum", id);
                Blocked(i, sessions, id);
                var open = Mine("users").Where(u => Text(u, "tone") == "bad").ToList();
                if (open.Count > 0) i.Warn(open.Count == 1 ? $"Der Benutzer „{Title(open[0])}“ ist unsicher" : $"{N(open.Count)} Benutzer sind unsicher", $"{(open.Count == 1 ? "" : Names(open.Select(Title)) + ". ")}Sie dürfen alles und kommen ohne Kennwort oder von überall hinein.", "users", instance: id);
            }
            foreach (var r in Mine("replication").Where(r => Text(r, "tone") is "bad" or "warn").Take(3))
                (Text(r, "tone") == "bad" ? (Func<string, string, string, string, string, string, InsightBuilder>)i.Bad : i.Warn)($"Replikation mit „{Title(r)}“: {Text(r, "state")}", Text(r, "error") is { Length: > 0 } error ? error : Text(r, "lag") is { Length: > 0 } lag ? $"Rückstand: {lag}." : "Der Partner bekommt gerade keine neuen Daten.", "replication", Id(r), "", id);
            if (On(x, "pending")) i.Info("Eine Einstellung wartet auf einen Neustart", $"„{Title(x)}“ benutzt den neuen Wert erst nach dem nächsten Neustart.", "instances", id, "instance.restart", id);
            said.Add(dbs.Count > 0 ? $"{product}, {N(dbs.Count, "1 Datenbank", "Datenbanken")}" : product);
        }
        InstanceCard(i, service, "instances", "instances");
        return said.Count == 1 ? said[0] : $"{N(said.Count)} Instanzen, {N(i.Rows("databases").Count, "1 Datenbank", "Datenbanken")}";
    }

    // ---- Exchange ----
    private static string Exchange(InsightBuilder i)
    {
        var (server, dbs, boxes, queues) = (i.Rows("server").FirstOrDefault(), i.Rows("databases"), i.Rows("mailboxes"), i.Rows("queues"));
        var maintenance = server is not null && On(server, "maintenance");
        if (server is not null)
        {
            var name = string.Join(' ', Text(server, "product").Split(' ').Take(2));
            Support(i, name, name switch { "Exchange 2013" => Date("2023-04-11"), "Exchange 2016" or "Exchange 2019" => Date("2025-10-14"), _ => null }, "server", Id(server), "");
            if (maintenance) i.Warn("Der Wartungsmodus ist an", "Dieser Server nimmt keine Mails an und Outlook erreicht ihn nicht. Schalte ihn aus, sobald die Arbeiten fertig sind.", "server", Id(server), "maintenance.off");
            if (Time(server, "updated") is { } built && i.Now - built > TimeSpan.FromDays(240)) i.Warn("Exchange wurde lange nicht aktualisiert", $"Der Programmstand ist vom {Day(built)}. Prüfe, ob Sicherheitsupdates fehlen, Exchange ist ein beliebtes Ziel.", "server", Id(server));
            if (Text(server, "protection") == "Aus") i.Warn("Extended Protection ist aus", "Sie verhindert, dass Angreifer eine abgefangene Anmeldung weiterverwenden. Microsoft empfiehlt sie für alle Exchange-Server.", "server", Id(server));
            // Unter etwa 5 GB nimmt der Transport von selbst keine Mails mehr an.
            if (Number(server, "free") is { } left && left < 10 * GB) (left < 5 * GB ? (Func<string, string, string, string, string, string, InsightBuilder>)i.Bad : i.Warn)("Auf dem Laufwerk der Warteschlangen ist kaum noch Platz", $"Frei sind {Bytes(left)}. Wird es zu eng, nimmt Exchange von selbst keine Mails mehr an.", "server", Id(server), "", "");
        }
        if (!maintenance)
            foreach (var c in i.Rows("components").Where(c => Text(c, "tone") == "bad").Take(4)) i.Warn($"„{Title(c)}“ ist ausgeschaltet", $"{Text(c, "text")}.{(Text(c, "by") is { Length: > 0 } by ? $" Ausgeschaltet durch: {by}." : "")}", "components", Id(c));
        foreach (var d in dbs.Where(d => !On(d, "mounted"))) i.Bad($"Die Datenbank „{Title(d)}“ ist getrennt", $"{N(Number(d, "mailboxes") ?? 0, "1 Postfach ist", "Postfächer sind")} nicht erreichbar.", "databases", Id(d), "db.mount");
        foreach (var d in dbs.Where(d => On(d, "mounted") && Text(d, "tone") == "warn")) i.Warn($"„{Title(d)}“: {Text(d, "state")}", Text(d, "copies").Replace("\n", ", ", StringComparison.Ordinal), "databases", Id(d));
        foreach (var d in dbs.Where(d => Number(d, "free") is { } f && f < Math.Max(10 * GB, 0.05 * (Number(d, "size") ?? 0))).Take(3)) i.Warn($"Für „{Title(d)}“ ist kaum noch Platz", $"Auf dem Laufwerk sind {Bytes(Number(d, "free") ?? 0)} frei. Ist es voll, trennt Exchange die Datenbank.", "databases", Id(d));
        var backed = Backups(i, dbs, "");
        foreach (var d in dbs.Where(d => Number(d, "logs") > 5000).Take(3)) i.Warn($"„{Title(d)}“ hat {N(Number(d, "logs") ?? 0)} Protokolle angesammelt", $"Sie belegen {Bytes(Number(d, "logSize") ?? 0)}. Erst eine vollständige Sicherung, die Exchange kennt, räumt sie weg.", "databases", Id(d));

        var full = boxes.Where(b => Text(b, "tone") == "bad").ToList();
        if (full.Count > 0) i.Warn(full.Count == 1 ? $"Das Postfach „{Title(full[0])}“ ist voll" : $"{N(full.Count)} Postfächer sind voll", $"{(full.Count == 1 ? "" : Names(full.Select(Title)) + ". ")}Von dort lässt sich nichts mehr senden.", "mailboxes", full.Count == 1 ? Id(full[0]) : "", full.Count == 1 ? "mailbox.quota" : "");
        var outside = boxes.Where(b => On(b, "outside")).ToList();
        if (outside.Count > 0) i.Warn(outside.Count == 1 ? $"„{Title(outside[0])}“ leitet Mails nach außen weiter" : $"{N(outside.Count)} Postfächer leiten Mails nach außen weiter", $"{(outside.Count == 1 ? $"An {Text(outside[0], "forward")}." : Names(outside.Select(Title)) + ".")} Prüfe, ob das gewollt ist. Nach einem Einbruch richten Angreifer das gern heimlich ein.", "mailboxes", outside.Count == 1 ? Id(outside[0]) : "");
        foreach (var q in queues.Where(q => Text(q, "tone") == "bad" && Number(q, "count") > 0).OrderByDescending(q => Number(q, "count")).Take(3))
            i.Warn(Number(q, "count") == 1 ? $"1 Mail wartet auf „{Title(q)}“" : $"{N(Number(q, "count") ?? 0)} Mails warten auf „{Title(q)}“", Text(q, "error") is { Length: > 0 } error ? error : Time(q, "oldest") is { } at ? $"Die älteste liegt dort seit {At(at)}." : "", "queues", Id(q), On(q, "retry") ? "queue.retry" : "");

        var waiting = queues.Where(q => On(q, "can")).Sum(q => Number(q, "count") ?? 0);
        i.Tile("Postfächer", N(i.Count("mailboxes")), full.Count > 0 ? $"{N(full.Count)} voll" : boxes.Count(b => Text(b, "tone") == "warn") is > 0 and var nearly ? $"{N(nearly)} fast voll" : "", full.Count > 0 ? "warn" : "", "mailboxes");
        i.Tile("Datenbanken", N(dbs.Count), $"zusammen {Bytes(dbs.Sum(d => Number(d, "size") ?? 0))}", dbs.Any(d => !On(d, "mounted")) ? "bad" : "", "databases");
        i.Tile("Wartende Mails", N(waiting), waiting == 0 ? "alles zugestellt" : "", queues.Any(q => Text(q, "tone") == "bad" && Number(q, "count") > 0) ? "warn" : "", "queues");
        if (server is not null && Number(server, "mailsIn") is { } today) i.Tile("Mails heute", N(today), $"{N(Number(server, "failed") ?? 0)} abgewiesen", table: "server");
        InstanceCard(i, ServerServices.Exchange, "server", "");
        return $"{N(i.Count("mailboxes"), "1 Postfach", "Postfächer")}, {(waiting == 0 ? "keine Mail wartet" : N(waiting, "1 Mail wartet", "Mails warten"))}{backed}";
    }

    // ---- Webserver ----
    private static string Web(InsightBuilder i)
    {
        var (all, sites, pools) = (i.Rows("instances"), i.Rows("sites"), i.Rows("pools"));
        foreach (var x in all)
        {
            // Den Dienst vom IIS meldet schon die Liste der Windows-Dienste.
            if (!On(x, "run") && Text(x, "type") != "iis") i.Bad($"{Title(x)} läuft nicht", "Alle Seiten darauf sind nicht erreichbar.", "instances", Id(x), On(x, "restart") ? "instance.restart" : "", Id(x));
            if (Text(x, "problem") is { Length: > 0 } problem) i.Bad($"Die Konfiguration von {Title(x)} ist fehlerhaft", $"Der laufende Webserver merkt das erst beim nächsten Neustart, dann startet er nicht mehr. {problem}", "instances", Id(x), On(x, "check") ? "config.check" : "", Id(x));
        }
        foreach (var p in pools.Where(p => !On(p, "run") && Text(p, "tone") == "bad" && (On(p, "crashed") || Text(p, "sites").Length > 0)).Take(4))
            i.Bad($"Der Anwendungspool „{Title(p)}“ ist angehalten", $"{Text(p, "reason")} {(Text(p, "sites") is { Length: > 0 } on ? $"Betroffen: {on.Replace("\n", ", ", StringComparison.Ordinal)}." : "")}".Trim(), "pools", Id(p), "pool.start", Of(p));
        foreach (var s in sites.Where(s => Text(s, "tone") == "bad" && Text(s, "state") != "Anwendungspool steht" && all.Any(x => Id(x) == Of(s) && On(x, "run"))).Take(4))
            i.Warn($"Die Seite „{Title(s)}“: {Text(s, "state")}", "Besucher sehen dort gerade nur eine Fehlermeldung.", "sites", Id(s), Text(s, "type") == "iis" && !On(s, "run") ? "site.start" : "", Of(s));
        foreach (var s in sites.Where(s => Text(s, "thumb").Length > 0 || Text(s, "cert").Length > 0))
            if (Time(s, "expires") is { } end && i.DaysTo(end) < 30)
            {
                var days = i.DaysTo(end);
                var title = days < 0 ? $"Das Zertifikat von „{Title(s)}“ ist abgelaufen" : $"Das Zertifikat von „{Title(s)}“ läuft in {N(days, "1 Tag", "Tagen")} ab";
                (days < 7 ? (Func<string, string, string, string, string, string, InsightBuilder>)i.Bad : i.Warn)(title, $"Gültig bis {At(end)}. Danach warnen Browser vor der Seite.", "sites", Id(s), "", Of(s));
            }
            else if (Text(s, "cert") == "Fehlt auf dem Server") i.Bad($"Das Zertifikat von „{Title(s)}“ fehlt", "Die Seite ist über https nicht erreichbar. Ordne ihr im IIS-Manager ein vorhandenes Zertifikat zu.", "sites", Id(s), instance: Of(s));
        foreach (var s in sites.Where(s => Number(s, "errors") >= 50).OrderByDescending(s => Number(s, "errors")).Take(3)) i.Warn($"„{Title(s)}“ hatte {N(Number(s, "errors")!.Value)} Serverfehler in 24 Stunden", "Unter „Fehler“ siehst du, welche Adressen betroffen sind.", "errors", instance: Of(s));

        foreach (var x in all.Where(x => Text(x, "type") != "other"))
        {
            var mine = sites.Where(s => Of(s) == Id(x)).ToList();
            i.Tile("Seiten", N(mine.Count), mine.Count(s => Text(s, "tone") == "bad") is > 0 and var down ? $"{N(down)} mit Problemen" : "alle erreichbar", mine.Any(s => Text(s, "tone") == "bad") ? "bad" : "", "sites", Id(x));
            if (Number(x, "errors") is { } errors) i.Tile("Serverfehler in 24 Stunden", N(errors), errors == 0 ? "" : "Fehler 500 und höher", errors >= 50 ? "warn" : "", "errors", Id(x));
            if (Number(x, "connections") is { } open) i.Tile("Verbindungen", N(open), "gerade offen", instance: Id(x));
            if (mine.Select(s => Time(s, "expires")).OfType<DateTimeOffset>().DefaultIfEmpty().Min() is var next && next != default) i.Tile("Nächstes Zertifikat läuft ab", Day(next), $"in {N(Math.Max(0, i.DaysTo(next)), "1 Tag", "Tagen")}", i.DaysTo(next) < 7 ? "bad" : i.DaysTo(next) < 30 ? "warn" : "", "sites", Id(x));
        }
        InstanceCard(i, ServerServices.Web, "instances", "instances");
        var names = all.Select(x => Title(x)).ToList();
        return $"{Names(names)}, {N(sites.Count, "1 Seite", "Seiten")}";
    }
}
