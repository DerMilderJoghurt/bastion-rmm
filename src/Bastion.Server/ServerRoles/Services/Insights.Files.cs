using System.Globalization;
using Bastion.Shared.Contracts;
using static Bastion.Server.ServerRoles.Services.InsightBuilder;

namespace Bastion.Server.ServerRoles.Services;

public static partial class ServiceInsights
{
    private static string Files(InsightBuilder i)
    {
        var (volumes, shares, dfsr) = (i.Rows("volumes"), i.Rows("shares"), i.Rows("dfsr"));
        var visible = shares.Where(s => !On(s, "special")).ToList();
        foreach (var v in volumes.Where(v => Number(v, "used") >= 80).OrderByDescending(v => Number(v, "used")))
        {
            var used = Number(v, "used") ?? 0;
            var (title, text) = ($"Laufwerk {Text(v, "title")} ist zu {N(Math.Floor(used))} % voll", $"Es sind noch {Bytes(Number(v, "free") ?? 0)} frei. Ist es ganz voll, lässt sich dort nichts mehr speichern.");
            if (used >= 90) i.Bad(title, text, "volumes", Text(v, "id")); else i.Warn(title, text, "volumes", Text(v, "id"));
        }
        foreach (var s in visible.Where(s => Text(s, "tone") == "warn").Take(5))
            i.Warn($"In „{Text(s, "title")}“ darf jeder alles ändern", "Das gilt für die Freigabe und den Ordner. Schadsoftware an einem einzigen Arbeitsplatz könnte dort alles verschlüsseln.", "shares", Text(s, "id"));
        foreach (var s in visible.Where(s => Text(s, "tone") == "bad").Take(5))
            i.Bad($"Die Freigabe „{Text(s, "title")}“ führt ins Leere", $"Den Ordner {Text(s, "path")} gibt es nicht. Benutzer bekommen dort eine Fehlermeldung.", "shares", Text(s, "id"));
        if (i.Yes("smb1") == true) i.Bad("SMB 1 ist eingeschaltet", "Die alte Version hat bekannte Lücken, über die sich Schadsoftware von selbst verbreitet. Schalte sie unter „Rollen & Features“ aus, sobald kein altes Gerät sie mehr braucht.", "sessions");
        // Nur Laufwerke, auf denen auch etwas freigegeben ist.
        foreach (var v in volumes.Where(v => !On(v, "on") && visible.Any(s => Text(s, "path").StartsWith(Text(v, "title").Split(' ')[0], StringComparison.OrdinalIgnoreCase))).Take(3))
            i.Warn($"Keine Schattenkopien auf {Text(v, "title")}", "Benutzer können gelöschte und überschriebene Dateien nicht selbst zurückholen.", "volumes", Text(v, "id"), "shadow.setup");
        foreach (var q in i.Rows("quotas").Where(q => Text(q, "kindKey") == "hard" && Number(q, "used") >= 90).Take(5))
            i.Warn($"Das Kontingent für {Text(q, "title")} ist zu {N(Math.Floor(Number(q, "used") ?? 0))} % voll", "Bei 100 % lässt sich dort nichts mehr speichern.", "quotas", Text(q, "id"), "quota.edit");

        foreach (var f in i.Rows("dfsn").Where(f => Text(f, "tone") == "bad").Take(5))
            i.Bad($"{Text(f, "title")} ist nicht erreichbar", "Kein Ziel dahinter antwortet. Benutzer bekommen dort eine Fehlermeldung.", "dfsn", Text(f, "id"), Text(f, "type") == "folder" ? "target.add" : "");
        foreach (var t in i.Rows("dfstargets").Where(t => Text(t, "tone") == "bad" && i.Rows("dfsn").Any(f => Text(f, "id") == Text(t, "path") && Text(f, "tone") == "warn")).Take(5))
            i.Warn("Ein DFS-Ziel fehlt", $"{Text(t, "path")} zeigt auch auf {Text(t, "title")}, dort antwortet niemand. Benutzer warten dann, bis das nächste Ziel antwortet.", "dfstargets", Text(t, "id"), "target.off");
        foreach (var f in dfsr.Where(f => Text(f, "tone") == "bad").Take(5))
        {
            var since = Time(f, "last") is { } last ? i.DaysTo(last) : 0;
            var late = since <= -60 ? " Seit mehr als 60 Tagen ist nichts mehr abgeglichen, dann lehnt Windows das Fortsetzen ab." : "";
            if (On(f, "paused")) i.Bad($"Die Replikation von „{Text(f, "title")}“ steht", $"Der Server wurde nicht sauber heruntergefahren. Windows hält danach an und wartet auf eine Bestätigung.{late}", "dfsr", Text(f, "id"), "dfsr.resume");
            else i.Bad($"Die Replikation von „{Text(f, "title")}“ meldet einen Fehler", $"Der Ordner {Text(f, "path")} wird gerade nicht abgeglichen.{late}", "dfsr", Text(f, "id"));
        }
        foreach (var f in dfsr.Where(f => Text(f, "tone") == "warn" && Text(f, "state") != "Startet").Take(3)) i.Warn($"Replikation von „{Text(f, "title")}“: {Text(f, "state")}", "Bis das fertig ist, können an anderen Standorten ältere Dateien liegen.", "dfsr", Text(f, "id"));
        var waiting = dfsr.Sum(f => Number(f, "backlog") ?? 0);
        if (waiting >= 1000) i.Warn($"{N(waiting)} Dateien warten auf die Replikation", "Die andere Seite hängt so weit zurück. Sinkt die Zahl nicht, ist die Leitung zu langsam oder der Zwischenspeicher zu klein.", "dfsr");
        foreach (var f in dfsr.Where(f => Number(f, "staging") >= 90 && Text(f, "tone") != "bad").Take(3)) i.Info($"Der Zwischenspeicher von „{Text(f, "title")}“ ist fast voll", "Das bremst die Replikation. Ein größerer Wert hilft, wenn das öfter vorkommt.", "dfsr", Text(f, "id"), "dfsr.staging");

        i.Tile("Freigaben", N(visible.Count), visible.Count(s => On(s, "hidden")) is > 0 and var hidden ? $"{N(hidden)} davon versteckt" : "", table: "shares");
        var users = i.Rows("open").Select(f => Text(f, "user")).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        i.Tile("Offene Dateien", N(i.Count("open")), users > 0 ? $"von {N(users, "1 Benutzer", "Benutzern")}" : "", table: "open");
        if (volumes.OrderByDescending(v => Number(v, "used")).FirstOrDefault() is { } full) i.Tile($"Belegt auf {Text(full, "title").Split(' ')[0]}", $"{N(Math.Floor(Number(full, "used") ?? 0))} %", $"{Bytes((Number(full, "size") ?? 0) - (Number(full, "free") ?? 0))} von {Bytes(Number(full, "size") ?? 0)}", PercentTone(Number(full, "used") ?? 0), "volumes");
        i.Tile("Verbunden", N(i.Count("sessions")), "Sitzungen", table: "sessions");

        string Some(string column) => visible.Count(s => Text(s, column) == "Ja") is var n && n == 0 ? "Bei keiner Freigabe" : n == visible.Count ? "Bei allen Freigaben" : $"Bei {N(n)} von {N(visible.Count)} Freigaben";
        i.Card("Sicherheit",
        [
            F("SMB 1", i.Yes("smb1"), "An", "Aus", yesTone: "bad"),
            F("Signierung", i.Yes("signing"), "Verlangt", "Nur auf Wunsch"),
            F("Verschlüsselung", i.Yes("encrypt") is { } all ? all ? "Bei allen Freigaben" : Some("encrypted") : null),
            F("Zugriff als Gast", i.Yes("guest"), "Möglich", "Aus", yesTone: "bad"),
            visible.Count > 0 ? F("Benutzer sehen nur, was sie öffnen dürfen", Some("abe")) : null,
            F("Ressourcen-Manager für Kontingente", i.Yes("fsrm"), "Installiert", "Nicht installiert"),
        ]);
        return $"{N(visible.Count, "1 Freigabe", "Freigaben")}, {N(i.Count("open"), "1 offene Datei", "offene Dateien")}";
    }

    private static string Print(InsightBuilder i)
    {
        var (printers, jobs, drivers) = (i.Rows("printers"), i.Rows("jobs"), i.Rows("drivers"));
        foreach (var j in jobs.Where(j => Text(j, "state") == "Hängt").Take(5))
        {
            var behind = jobs.Count(o => Text(o, "printer") == Text(j, "printer")) - 1;
            var hours = Time(j, "at") is { } at ? (i.Now - at).TotalHours : 0;
            i.Bad($"Ein Auftrag blockiert „{Text(j, "printer")}“{(hours >= 1 ? $" seit {N(Math.Floor(hours), "1 Stunde", "Stunden")}" : "")}", $"„{Text(j, "title")}“ von {Text(j, "user")} hängt{(behind > 0 ? $", {N(behind, "1 weiterer Auftrag wartet", "weitere Aufträge warten")} dahinter" : "")}.", "jobs", Text(j, "id"), "job.fix");
        }
        foreach (var p in printers.Where(p => Text(p, "tone") is "bad" or "warn" && Text(p, "state") != "Auftrag hängt").OrderByDescending(p => Number(p, "jobs")).Take(8))
        {
            var text = Number(p, "jobs") is > 0 and var n ? $"{N(n, "1 Auftrag wartet", "Aufträge warten")}. Das geht nur am Gerät selbst." : "Es wartet gerade kein Auftrag.";
            if (Text(p, "tone") == "bad" && Number(p, "jobs") > 0) i.Bad($"„{Text(p, "title")}“: {Text(p, "state")}", text, "printers", Text(p, "id")); else i.Warn($"„{Text(p, "title")}“: {Text(p, "state")}", text, "printers", Text(p, "id"));
        }
        if (i.Yes("adminDrivers") == false) i.Bad("Jeder darf Druckertreiber installieren", "Darüber kann sich ein normaler Benutzer zum Administrator machen. Die Gruppenrichtlinie dazu sollte weg.");
        var unused = drivers.Where(d => Text(d, "state") == "Unbenutzt").ToList();
        if (unused.Count > 0) i.Info(unused.Count == 1 ? "Einen Treiber benutzt kein Drucker mehr" : $"{N(unused.Count)} Treiber benutzt kein Drucker mehr", $"Alte Druckertreiber sind ein beliebtes Ziel für Angriffe. Ohne Folgen entfernen lässt sich: {Names(unused.Select(d => Text(d, "title")))}.", "drivers");

        var (trouble, paused) = (printers.Count(p => Text(p, "tone") is "bad" or "warn"), printers.Count(p => On(p, "paused")));
        i.Tile("Drucker", N(printers.Count), string.Join(", ", new[] { trouble > 0 ? $"{N(trouble)} mit Problem" : "", paused > 0 ? $"{N(paused)} angehalten" : "" }.Where(t => t.Length > 0)), trouble > 0 ? "warn" : "", "printers");
        var oldest = jobs.Select(j => Time(j, "at")).Min();
        i.Tile("Wartende Aufträge", N(i.Count("jobs")), oldest is { } first ? $"der älteste seit {At(first)}" : "", jobs.Any(j => Text(j, "tone") == "bad") ? "bad" : "", "jobs");
        if (i.Number("pagesToday") is { } pages) i.Tile("Gedruckt heute", N(pages), "Seiten über diesen Server");
        i.Tile("Treiber", N(drivers.Count), unused.Count > 0 ? $"{N(unused.Count)} davon unbenutzt" : "", table: "drivers");
        i.Card("Server",
        [
            F("Treiber installieren dürfen", i.Yes("adminDrivers"), "Nur Administratoren", "Alle", noTone: "bad"),
            F("Warteschlangen im Netz sichtbar", i.Yes("remote")),
            F("Ordner für Aufträge", i.Text("spool"), "mono"),
            F("Belegt davon", i.Number("spoolBytes") is { } bytes ? Bytes(bytes) : null),
            F("Protokoll der Ausdrucke", i.Yes("log"), "An", "Aus"),
        ], "spooler.clean");
        return $"{N(printers.Count, "1 Drucker", "Drucker")}, {N(i.Count("jobs"), "1 Auftrag wartet", "Aufträge warten")}";
    }

    private static string Rds(InsightBuilder i)
    {
        var (sessions, profiles) = (i.Rows("sessions"), i.Rows("profiles"));
        var away = sessions.Where(s => Text(s, "stateKey") == "disconnected").ToList();
        var licensed = i.Text("licenseServer") is { Length: > 0 };
        if (!licensed && i.Number("grace") is { } left)
        {
            if (left <= 0) i.Bad("Die Übergangsfrist ist abgelaufen", "Es ist kein Lizenzserver eingetragen. Anmelden können sich nur noch Administratoren.", op: "license");
            else if (left <= 30) i.Bad($"Noch {N(left, "1 Tag", "Tage")} bis zum Ende der Übergangsfrist", $"Es ist kein Lizenzserver eingetragen. Ab dem {Day(i.Now.AddDays(left))} kann sich niemand mehr anmelden, außer Administratoren.", op: "license");
            else i.Warn("Es ist kein Lizenzserver eingetragen", $"Die Übergangsfrist endet am {Day(i.Now.AddDays(left))}. Danach können sich nur noch Administratoren anmelden.", op: "license");
        }
        if (i.Text("drain") is "reboot" or "always" or "off") i.Warn("Neue Anmeldungen sind gesperrt", i.Text("drain") == "reboot" ? "Das gilt bis zum nächsten Neustart. Wer angemeldet ist, arbeitet weiter." : "Das gilt, bis du sie wieder erlaubst. Wer angemeldet ist, arbeitet weiter.", op: "drain.off");
        if (away.Count > 0 && away.Sum(s => Number(s, "memory") ?? 0) is >= 1024d * 1024 * 1024 and var held)
            i.Warn(away.Count == 1 ? $"1 getrennte Sitzung belegt {Bytes(held)} Arbeitsspeicher" : $"{N(away.Count)} getrennte Sitzungen belegen {Bytes(held)} Arbeitsspeicher", $"{Names(away.Select(s => Text(s, "title")))}: getrennt, die Programme laufen aber weiter.", "sessions");
        if (i.Time("certUntil") is { } until && i.DaysTo(until) < 60)
        {
            var days = i.DaysTo(until);
            if (days < 0) i.Bad("Das Zertifikat ist abgelaufen", "Der Remotedesktop warnt jetzt alle Benutzer beim Verbinden."); else i.Info($"Das Zertifikat läuft in {N(days, "1 Tag", "Tagen")} ab", "Danach warnt der Remotedesktop alle Benutzer beim Verbinden.");
        }
        // Bis Agent 0.103.0 zählten die eingebauten Pakete ohne Obergrenze mit, jedes mit 4.294.967.295 Lizenzen.
        var packs = i.Number("licenses") is >= uint.MaxValue ? null : i.Number("licenses");
        if (packs is > 0 and var all && i.Number("licensesUsed") >= all) i.Bad("Alle Lizenzen sind vergeben", $"Der Lizenzserver hat {N(all)} Lizenzen, keine ist mehr frei.");
        foreach (var p in profiles.Where(p => Number(p, "used") >= 80).OrderByDescending(p => Number(p, "used")).Take(5))
            i.Warn($"Das Profil von {Text(p, "title")} ist zu {N(Math.Floor(Number(p, "used") ?? 0))} % voll", "Ist es ganz voll, stürzen Programme ab und Einstellungen gehen verloren.", "profiles", Text(p, "id"));
        var orphans = profiles.Where(p => Text(p, "state") == "Konto gelöscht").ToList();
        if (orphans.Count > 0) i.Info(orphans.Count == 1 ? "1 Profil gehört zu einem gelöschten Konto" : $"{N(orphans.Count)} Profile gehören zu gelöschten Konten", $"Zusammen {Bytes(orphans.Sum(p => Number(p, "size") ?? 0))}. Bastion löscht sie nicht von selbst.", "profiles");

        i.Tile("Angemeldet", N(sessions.Count), $"{N(sessions.Count - away.Count)} aktiv, {N(away.Count)} getrennt", table: "sessions");
        if (i.Number("memory") is > 0 and var total && i.Number("memoryFree") is { } free) i.Tile("Arbeitsspeicher", $"{N(Math.Round((total - free) / total * 100))} %", $"{Bytes(total - free)} von {Bytes(total)}", PercentTone((total - free) / total * 100));
        if (i.Number("cpu") is { } cpu) i.Tile("Prozessor", $"{N(Math.Round(cpu))} %", "beim Abfragen", PercentTone(cpu));
        if (!licensed && i.Number("grace") is { } rest) i.Tile("Übergangsfrist", rest <= 0 ? "Vorbei" : N(rest, "1 Tag", "Tage"), "danach geht nichts mehr", rest <= 30 ? "bad" : "warn");
        else i.Tile("Profile", N(i.Count("profiles")), Bytes(profiles.Sum(p => Number(p, "size") ?? 0)), table: "profiles");

        static string After(double? minutes) => minutes switch { null or 0 => "Nie", < 60 => $"Nach {N(minutes.Value, "1 Minute", "Minuten")}", < 1440 => $"Nach {N(minutes.Value / 60, "1 Stunde", "Stunden")}", _ => $"Nach {N(minutes.Value / 1440, "1 Tag", "Tagen")}" };
        string Whole(string fact) => ((long)(i.Number(fact) ?? 0)).ToString(CultureInfo.InvariantCulture);
        i.Card("Regeln für Sitzungen",
        [
            F("Getrennte Sitzung beenden", After(i.Number("disconnected"))), F("Untätige Sitzung trennen", After(i.Number("idle"))), F("Aktive Sitzung begrenzen", After(i.Number("active"))),
            F("Laufwerke der Benutzer", i.Yes("drives"), "Erlaubt", "Gesperrt"), F("Gemeinsame Zwischenablage", i.Yes("clipboard"), "Erlaubt", "Gesperrt"),
            i.Yes("limitPolicy") == true ? F("Vorgegeben durch", "Gruppenrichtlinie") : null,
            F("Neue Anmeldungen", i.Text("drain") switch { "open" => true, null => null, _ => false }, "Erlaubt", "Gesperrt", "ok", "warn"),
        ], "limits", new Dictionary<string, string> { ["disconnected"] = Whole("disconnected"), ["idle"] = Whole("idle"), ["active"] = Whole("active"), ["drives"] = i.Yes("drives") == false ? "0" : "1", ["clipboard"] = i.Yes("clipboard") == false ? "0" : "1" });
        i.Card("Lizenzen",
        [
            F("Lizenzserver", licensed ? i.Text("licenseServer")!.Replace("\n", ", ") : "Keiner", licensed ? "mono" : "badge", licensed ? "" : "bad"),
            F("Art der Lizenzen", i.Number("licenseMode") switch { 2 => "Je Gerät", 4 => "Je Benutzer", null => null, _ => "Nicht festgelegt" }),
            !licensed && i.Number("grace") is { } g ? F("Übergangsfrist", g <= 0 ? "Abgelaufen" : $"Noch {N(g, "1 Tag", "Tage")}") : null,
            i.Yes("licensePolicy") == true ? F("Vorgegeben durch", "Gruppenrichtlinie") : null,
            i.Yes("licenseHost") == true ? F("Lizenzen auf diesem Server", packs is > 0 and var count ? $"{N(count)}, davon {N(i.Number("licensesUsed") ?? 0)} vergeben" : "Keine installiert") : null,
            packs is > 0 ? F("Gültig für", i.Text("licenseKinds")) : null,
        ], "license", new Dictionary<string, string> { ["server"] = i.Text("licenseServer")?.Split('\n')[0] ?? "", ["mode"] = i.Number("licenseMode") == 2 ? "2" : "4" });
        i.Card("Anmeldung", [F("Verbindungsbroker", i.Text("broker") ?? "Keiner", i.Text("broker") is null ? "" : "mono"), F("Zertifikat", i.Text("certName"), "mono"), F("Gültig bis", i.Time("certUntil") is { } end ? Day(end) : null)]);
        return $"{N(sessions.Count, "1 Sitzung", "Sitzungen")}, {N(sessions.Count - away.Count)} aktiv";
    }
}
