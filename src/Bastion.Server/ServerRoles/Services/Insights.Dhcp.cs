using static Bastion.Server.ServerRoles.Services.InsightBuilder;

namespace Bastion.Server.ServerRoles.Services;

public static partial class ServiceInsights
{
    private static string Dhcp(InsightBuilder i)
    {
        var scopes = i.Rows("scopes");
        var active = scopes.Where(s => On(s, "on")).ToList();
        if (i.Yes("joined") == true && i.Yes("authorized") == false)
            i.Bad("Der Server ist im Active Directory nicht zugelassen", "Er verteilt deshalb keine Adressen. Zulassen muss ihn ein Organisations-Admin, in der DHCP-Verwaltung mit Rechtsklick auf den Server.");
        foreach (var s in active.Where(s => Number(s, "used") >= 80).OrderByDescending(s => Number(s, "used")).Take(5))
        {
            var (used, free) = (Number(s, "used") ?? 0, Number(s, "free") ?? 0);
            var text = $"Noch {N(free, "1 Adresse", "Adressen")} frei. Sind alle weg, bekommen neue Geräte kein Netzwerk. Mach den Bereich größer oder die Lease-Dauer kürzer.";
            var title = free == 0 ? $"Der Bereich „{Text(s, "title")}“ ist voll" : $"Der Bereich „{Text(s, "title")}“ ist zu {N(Math.Floor(used))} % belegt";
            if (used >= 90) i.Bad(title, text, "scopes", Text(s, "id"), "scope.edit"); else i.Warn(title, text, "scopes", Text(s, "id"), "scope.edit");
        }
        var twice = i.Number("conflicts") ?? 0;
        if (twice > 0)
            i.Warn(twice == 1 ? "1 Adresse ist doppelt vergeben" : $"{N(twice)} Adressen sind doppelt vergeben", $"{Names(i.Rows("leases").Where(l => Text(l, "type") == "bad").Select(l => Text(l, "title")))}: Jemand hat sie fest eingestellt, obwohl sie zum Bereich gehören. Der Server gibt sie deshalb nicht mehr aus.", "leases");
        foreach (var f in i.Rows("failover").Where(f => Text(f, "tone") == "bad"))
            i.Bad($"Failover „{Text(f, "title")}“: {Text(f, "state")}", $"Der zweite Server ist {Text(f, "partner")}. Fällt dieser hier jetzt aus, bekommen Geräte vielleicht keine Adresse mehr.", "failover", Text(f, "id"));
        if (active.Count > 0 && i.Has("failover") && i.Rows("failover").Count == 0)
            i.Info("Kein zweiter DHCP-Server", "Fällt dieser Server aus, bekommen Geräte nach Ablauf ihrer Lease keine Adresse mehr. Ein Failover mit einem zweiten Server verhindert das.");
        if (i.Time("backup") is { } saved && i.DaysTo(saved) < -7) i.Warn("Die eigene Sicherung ist alt", $"Der DHCP-Server hat seine Einstellungen zuletzt am {Day(saved)} gesichert, sonst macht er das jede Stunde.", op: "backup");

        var leases = i.Rows("leases").Count(l => Text(l, "type") != "bad");
        var (total, inUse) = (i.Number("total") ?? 0, i.Number("inUse") ?? leases);
        i.Tile("Bereiche", N(scopes.Count), active.Count == scopes.Count ? "alle aktiv" : $"{N(active.Count)} aktiv, {N(scopes.Count - active.Count)} ausgeschaltet", table: "scopes");
        i.Tile("Vergebene Adressen", N(inUse), total > 0 ? $"von {N(total)}, also {N(Math.Round(inUse / total * 100))} %" : "", total > 0 ? PercentTone(inUse / total * 100) : "", "leases");
        var idle = i.Rows("reservations").Count(r => Text(r, "tone") != "ok");
        i.Tile("Reservierungen", N(i.Count("reservations")), idle > 0 ? $"{N(idle)} davon gerade nicht im Netz" : "", table: "reservations");
        if (i.Number("requests") is { } asked) i.Tile("Anfragen seit dem Start", N(asked), i.Number("naks") is > 0 and var no ? $"{N(no)} abgelehnt" : "keine abgelehnt");

        i.Card("Server",
        [
            i.Yes("joined") == true ? F("Im Active Directory zugelassen", i.Yes("authorized"), noTone: "bad") : null,
            F("Lauscht auf", i.Text("bindings"), "mono"),
            F("Einträge im DNS", i.Text("dnsUpdate") switch { null => null, "Never" => "Trägt der Server nicht ein", "OnClientRequest" => "Auf Wunsch des Geräts", _ => "Trägt der Server selbst ein" }),
            F("Prüft Adressen vor dem Vergeben", i.Number("conflictTries") is { } tries ? tries == 0 ? "Nein" : $"Ja, {N(tries, "1 Versuch", "Versuche")}" : null),
            F("Letzte eigene Sicherung", i.Time("backup") is { } at ? At(at) : null),
            F("Protokoll", i.Yes("audit"), "An", "Aus"),
            F("Nur erlaubte Geräte", i.Yes("allowList")),
            F("Gesperrte Geräte", i.Yes("denyList"), "Werden abgewiesen", "Sperrliste ist aus"),
            F("Läuft seit", i.Time("started") is { } start ? At(start) : null),
        ], "backup");
        return $"{N(active.Count, "1 Bereich", "Bereiche")} aktiv, {N(inUse, "1 Adresse", "Adressen")} vergeben";
    }

    private static string Dns(InsightBuilder i)
    {
        var (zones, forwarders) = (i.Rows("zones"), i.Rows("forwarders"));
        foreach (var z in zones.Where(z => Text(z, "tone") is "bad" or "warn"))
            if (Text(z, "tone") == "bad") i.Bad($"Die Zone „{Text(z, "title")}“ ist nicht geladen", "Der Server beantwortet keine Fragen dazu. Meist kommt er an die Zone im Active Directory oder an den anderen Server nicht heran.", "zones", Text(z, "id"));
            else i.Warn($"Die Zone „{Text(z, "title")}“ ist angehalten", "Der Server beantwortet keine Fragen dazu, bis du sie fortsetzt.", "zones", Text(z, "id"), "zone.resume");
        var dead = forwarders.Where(f => Text(f, "tone") == "bad").ToList();
        if (dead.Count > 0 && dead.Count == forwarders.Count) i.Bad("Keine Weiterleitung antwortet", $"{Names(dead.Select(f => Text(f, "title")))} antworten nicht. {(i.Yes("rootHints") == true ? "Der Server fragt dann die Stammserver im Internet, das dauert länger." : "Namen aus dem Internet lösen damit nicht mehr auf.")}", "forwarders");
        else foreach (var f in dead) i.Warn($"Die Weiterleitung {Text(f, "title")} antwortet nicht", "Namen aus dem Internet lösen dadurch langsamer auf.", "forwarders", Text(f, "id"), "forwarder.delete");
        var stale = i.Number("stale") ?? 0;
        var aging = zones.Any(z => Text(z, "type") == "Primary" && On(z, "agingOn"));
        if (stale > 0 && i.Yes("scavenging") != true) i.Warn($"{N(stale, "1 veralteter Eintrag bleibt", "veraltete Einträge bleiben")} stehen", "Die Geräte dazu haben sich lange nicht gemeldet. Der Server räumt nicht von selbst auf.", op: "scavenging");
        else if (i.Yes("controller") == true && !aging) i.Info("Alte Einträge werden nie aufgeräumt", "Einträge von Geräten, die es nicht mehr gibt, bleiben für immer stehen. Das Aufräumen lässt sich hier einschalten.", op: "scavenging");
        if (zones.Any(z => Text(z, "dynamic").StartsWith("Alle", StringComparison.Ordinal)))
            i.Warn("Jedes Gerät darf Einträge ändern", $"{Names(zones.Where(z => Text(z, "dynamic").StartsWith("Alle", StringComparison.Ordinal)).Select(z => Text(z, "title")))}: Dort nimmt der Server auch unsichere Einträge an. Ein fremdes Gerät könnte sich so als Server ausgeben.", "zones");

        i.Tile("Zonen", N(zones.Count), zones.Count(z => Text(z, "ad").StartsWith("Ja", StringComparison.Ordinal)) is > 0 and var ad ? $"{N(ad)} im Active Directory" : "", table: "zones");
        i.Tile("Einträge", N(zones.Sum(z => Number(z, "records") ?? 0)), stale > 0 ? $"{N(stale)} davon veraltet" : "", stale > 0 ? "warn" : "", "records");
        i.Tile("Weiterleitungen", N(forwarders.Count), forwarders.Count == 0 ? "fragt die Stammserver" : dead.Count == 0 ? "alle antworten" : $"{N(dead.Count)} ohne Antwort", dead.Count > 0 ? dead.Count == forwarders.Count ? "bad" : "warn" : "", "forwarders");
        if (i.Number("queries") is { } asked) i.Tile("Anfragen seit dem Start", N(asked), i.Time("started") is { } since && i.Now > since ? $"{N(Math.Round(asked / Math.Max(1, (i.Now - since).TotalMinutes)))} je Minute" : "");

        i.Card("Server",
        [
            F("Lauscht auf", i.Text("addresses"), "mono"),
            F("Fragen ins Internet", i.Yes("recursion") is { } ask ? !ask ? "Beantwortet der Server nicht" : forwarders.Count > 0 ? "Über Weiterleitungen" + (i.Yes("rootHints") == true ? ", sonst Stammserver" : "") : "Direkt bei den Stammservern" : null),
            F("Domänencontroller", i.Yes("controller")),
            F("Aufräumen alter Einträge", i.Yes("scavenging") is { } on ? on ? $"An, alle {N(i.Number("scavengeDays") ?? 0)} Tage" : "Aus" : null),
            F("Zuletzt aufgeräumt", i.Time("scavenged") is { } last ? At(last) : null),
            F("Protokoll aller Anfragen", i.Yes("queryLog"), "An", "Aus"),
            F("Läuft seit", i.Time("started") is { } start ? At(start) : null),
        ], "scavenging", new Dictionary<string, string> { ["on"] = i.Yes("scavenging") == true ? "1" : "0", ["days"] = i.Number("scavengeDays") is >= 1 and var d ? ((int)d).ToString(System.Globalization.CultureInfo.InvariantCulture) : "7" });
        return $"{N(zones.Count, "1 Zone", "Zonen")}, alles in Ordnung";
    }
}
