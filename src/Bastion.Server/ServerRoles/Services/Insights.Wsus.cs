using System.Globalization;
using Bastion.Shared.Contracts;
using static Bastion.Server.ServerRoles.Services.InsightBuilder;

namespace Bastion.Server.ServerRoles.Services;

public static partial class ServiceInsights
{
    private static string Wsus(InsightBuilder i)
    {
        var (computers, updates, syncs) = (i.Rows("computers"), i.Rows("updates"), i.Rows("syncs"));
        var last = syncs.OrderByDescending(s => Time(s, "title")).FirstOrDefault();
        var good = syncs.Where(s => Text(s, "tone") == "ok").Max(s => Time(s, "title"));
        if (last is not null && Text(last, "tone") == "bad")
            i.Bad("Die letzte Synchronisierung ist fehlgeschlagen", $"{(Text(last, "error") is { Length: > 0 } why ? why + " " : "")}{(good is { } ok ? $"Zuletzt gelungen ist sie am {At(ok)}, neuere Updates kennt der Server nicht." : "Neue Updates kennt der Server deshalb nicht.")}", "syncs", op: "sync.now");
        else if (good is { } old && i.DaysTo(old) < -7) i.Warn($"Seit {N(-i.DaysTo(old))} Tagen nicht synchronisiert", "Neuere Updates kennt der Server nicht.", "syncs", op: i.Yes("auto") == false ? "sync.plan" : "sync.now");
        if (i.Number("contentFree") is { } free && free < 10d * 1024 * 1024 * 1024) i.Bad("Für die Updates ist kaum noch Platz", $"Dort sind nur noch {Bytes(free)} frei. Ist das Laufwerk voll, kann WSUS keine Updates mehr laden.", op: "cleanup");
        if (i.Number("stale") is >= 50 and var stale) i.Warn($"{N(stale)} Updates sind überholt, aber noch freigegeben", "Aufräumen macht WSUS schneller und schafft Platz.", "updates", op: "cleanup");
        if (computers.Where(c => Number(c, "failed") > 0).ToList() is { Count: > 0 } broken) i.Warn(broken.Count == 1 ? $"Auf {Text(broken[0], "title")} sind Updates gescheitert" : $"Auf {N(broken.Count)} Computern sind Updates gescheitert", broken.Count == 1 ? "Welche es sind, zeigt „Updates“ am Gerät." : $"Betroffen: {Names(broken.Select(c => Text(c, "title")))}.", "computers");
        if (computers.Where(c => Time(c, "last") is { } at && i.DaysTo(at) < -14).ToList() is { Count: > 0 } silent) i.Warn(silent.Count == 1 ? $"{Text(silent[0], "title")} meldet sich nicht mehr" : $"{N(silent.Count)} Computer melden sich nicht mehr", silent.Count == 1 ? "Der Computer ist seit über zwei Wochen still." : $"Seit über zwei Wochen still: {Names(silent.Select(c => Text(c, "title")))}.", "computers");
        if (i.Number("waitingImportant") is > 0 and var important) i.Warn($"{N(important, "1 wichtiges Update wartet", "wichtige Updates warten")} auf Freigabe", "Sicherheitsupdates und kritische Updates bekommt kein Computer, solange sie nicht freigegeben sind.", "updates");
        i.Info("WSUS ist ein Auslaufmodell", "Microsoft entwickelt es nicht weiter und lässt die Rolle ab Windows Server 2028 weg. Bis einschließlich Server 2025 wird sie weiter unterstützt. Dieselben Geräte kannst du auch über das Patchmanagement von Bastion versorgen.");

        var (all, failed, waiting) = (i.Count("computers"), (int)(i.Number("computersFailed") ?? 0), updates.Count(u => !On(u, "approved")));
        i.Tile("Computer", N(all), $"{N(i.Number("computersOk") ?? 0)} aktuell, {N(failed)} mit Fehler", failed > 0 ? "warn" : "", "computers");
        i.Tile("Warten auf Freigabe", N(waiting), i.Number("waitingImportant") is > 0 and var n ? $"davon {N(n)} wichtig" : "", table: "updates");
        if (i.Number("contentFree") is { } left) i.Tile("Frei für Updates", Bytes(left), i.Text("content") ?? "", left < 10d * 1024 * 1024 * 1024 ? "bad" : "");
        else i.Tile("Updates", N(i.Number("updateCount") ?? 0), "kennt dieser Server");
        i.Tile("Synchronisiert", good is { } done ? Day(done) : "Nie", i.Yes("syncing") == true ? "läuft gerade" : i.Yes("auto") == true ? "läuft von selbst" : "nur von Hand", last is not null && Text(last, "tone") == "bad" ? "bad" : "", "syncs");
        i.Card("Server",
        [
            F("Version", i.Text("version"), "mono"), F("Datenbank", i.Text("database")), F("Quelle", i.Text("source")), F("Nur eine Kopie eines anderen Servers", i.Yes("replica")),
            i.Text("port") is { Length: > 0 } port ? F("Anschluss", $"{port} ({(i.Yes("ssl") == true ? "HTTPS" : "HTTP")})", "mono") : null,
            F("Verschlüsselt", i.Yes("ssl"), noTone: "warn"), F("Updates liegen unter", i.Text("content"), "mono"), F("Gibt von selbst frei", i.Text("rules") is { Length: > 0 } rules ? rules : "Nichts"),
        ]);
        i.Card("Synchronisierung", [F("Von selbst", i.Yes("auto")), i.Yes("auto") == true ? F("Erste am Tag", i.Text("autoTime")) : null, i.Yes("auto") == true ? F("So oft am Tag", i.Text("autoTimes")) : null], "sync.plan",
            new Dictionary<string, string> { ["on"] = i.Yes("auto") == true ? "1" : "0", ["time"] = i.Text("autoTime") ?? "", ["times"] = i.Text("autoTimes") ?? "" });
        return $"{N(all)} Computer, {N(waiting, "1 Update wartet", "Updates warten")}";
    }

    private static string Ca(InsightBuilder i)
    {
        var (issued, open, crls) = (i.Rows("issued"), i.Rows("requests").Where(r => On(r, "open")).ToList(), i.Rows("crls"));
        // Mit abgelaufener Sperrliste lehnen WLAN, VPN und Smartcards alle Zertifikate der Stelle ab. Änderungslisten folgen der vollständigen.
        var full = crls.Where(c => Text(c, "kind") == "Vollständig" && Time(c, "until") is not null).OrderByDescending(c => Time(c, "until")).FirstOrDefault();
        var lasts = full is null ? (TimeSpan?)null : Time(full, "until")!.Value - i.Now;
        string Hours(TimeSpan t) => t.TotalHours < 48 ? N(Math.Max(0, Math.Floor(t.TotalHours)), "1 Stunde", "Stunden") : N(Math.Floor(t.TotalDays), "1 Tag", "Tage");
        if (lasts is { } rest && rest.TotalHours < 48)
            if (rest < TimeSpan.Zero) i.Bad("Die Sperrliste ist abgelaufen", $"Sie galt bis {At(Time(full!, "until")!.Value)}. Geräte lehnen jetzt Zertifikate dieser Stelle ab, zum Beispiel für WLAN und VPN.", "crls", op: "crl.publish");
            else i.Bad($"Die Sperrliste gilt nur noch {Hours(rest)}", $"Sie läuft am {At(Time(full!, "until")!.Value)} ab. Danach lehnen Geräte Zertifikate dieser Stelle ab, zum Beispiel für WLAN und VPN.", "crls", op: "crl.publish");
        if (i.Time("until") is { } until && i.DaysTo(until) < 365)
            if (i.DaysTo(until) < 0) i.Bad("Das eigene Zertifikat der Stelle ist abgelaufen", "Alle Zertifikate, die sie ausgestellt hat, sind damit ungültig."); else if (i.DaysTo(until) < 90) i.Bad($"Das eigene Zertifikat der Stelle läuft in {N(i.DaysTo(until), "1 Tag", "Tagen")} ab", "Danach sind alle Zertifikate ungültig, die sie ausgestellt hat."); else i.Warn($"Das eigene Zertifikat der Stelle läuft in {N(i.DaysTo(until), "1 Tag", "Tagen")} ab", "Neue Zertifikate gelten nie länger als die Stelle selbst. Jetzt ist ein guter Zeitpunkt, es zu erneuern.");
        foreach (var t in i.Rows("templates").Where(t => On(t, "on") && Text(t, "tone") == "bad").Take(5)) i.Bad($"Vorlage „{Text(t, "title")}“ ist gefährlich eingestellt", Text(t, "why"), "templates", Text(t, "id"));
        foreach (var t in i.Rows("templates").Where(t => On(t, "on") && Text(t, "tone") == "warn").Take(3)) i.Info($"Vorlage „{Text(t, "title")}“ lässt den Namen frei", Text(t, "why"), "templates", Text(t, "id"));
        if (open.Count > 0) i.Warn(N(open.Count, "1 Anfrage wartet auf dich", "Anfragen warten auf dich"), open.Min(r => Time(r, "at")) is { } first ? $"Die älteste ist vom {At(first)}." : "", "requests");
        var soon = issued.Where(c => Time(c, "until") is { } u && u > i.Now && i.DaysTo(u) < 30).ToList();
        var alone = soon.Count(c => Text(c, "renew").StartsWith("Ja", StringComparison.Ordinal));
        if (soon.Count > 0)
        {
            var (title, text) = (N(soon.Count, "1 Zertifikat läuft in den nächsten 30 Tagen ab", "Zertifikate laufen in den nächsten 30 Tagen ab"), alone == soon.Count ? "Windows verlängert alle von selbst." : alone == 0 ? "Keins davon verlängert Windows von selbst." : $"{N(alone)} davon verlängert Windows von selbst.");
            if (alone < soon.Count) i.Warn(title, text, "issued"); else i.Info(title, text, "issued");
        }
        if (i.Time("backup") is { } saved && i.DaysTo(saved) < -30) i.Warn($"Seit {N(-i.DaysTo(saved))} Tagen nicht gesichert", "Fällt der Server aus, fehlen alle Zertifikate, die seitdem ausgestellt wurden.");

        if (i.Time("until") is { } end) i.Tile("Eigenes Zertifikat", i.DaysTo(end) >= 730 ? $"{N(i.DaysTo(end) / 365)} Jahre" : N(Math.Max(0, i.DaysTo(end)), "1 Tag", "Tage"), $"bis {Day(end)}", i.DaysTo(end) < 90 ? "bad" : i.DaysTo(end) < 365 ? "warn" : "");
        i.Tile("Gültige Zertifikate", N(Math.Max(0, i.Count("issued") - issued.Count(c => Time(c, "until") <= i.Now))), soon.Count > 0 ? $"{N(soon.Count, "1 läuft", "laufen")} bald ab" : "", soon.Count > alone ? "warn" : "", "issued");
        i.Tile("Sperrliste", lasts is not { } time ? "Unbekannt" : time < TimeSpan.Zero ? "Abgelaufen" : Hours(time), lasts > TimeSpan.Zero ? "noch gültig" : "", lasts is { TotalHours: < 48 } ? "bad" : "", "crls");
        // Windows schreibt den Zeitpunkt nur bei manchen Sicherungen mit. Fehlt er, heißt das nicht, dass es keine gibt.
        if (i.Time("backup") is { } at) i.Tile("Letzte Sicherung", Day(at), "der Datenbank", i.DaysTo(at) < -30 ? "warn" : "");
        else i.Tile("Gesperrt", N(i.Count("revoked")), "noch nicht abgelaufen", table: "revoked");
        i.Card("Stelle", [F("Name", i.Text("name")), F("Art", i.Text("kind")), F("Schlüssel und Verfahren", i.Text("algorithm")), F("Sperrliste liegt unter", i.Text("crlUrls"), "mono"), F("Letzte Sicherung", i.Time("backup") is { } b ? At(b) : "Nicht bekannt")], "ca.cert");
        return $"{N(i.Count("issued"), "1 Zertifikat", "Zertifikate")}, {N(open.Count, "1 offene Anfrage", "offene Anfragen")}";
    }
}
