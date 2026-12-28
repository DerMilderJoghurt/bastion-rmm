namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    /// <summary>IIS unter Windows, nginx, Apache und Caddy unter Linux, auch in Docker-Containern (ab 0.104.0). Anwendungspools gibt es nur im IIS.</summary>
    public static readonly ServerService Web = new("web", "Webserver", "Seiten, Anwendungspools, Fehler und Zertifikate.", [C("W3SVC", "WWW-Publishingdienst (IIS)"), C("WAS", "Prozessaktivierung (IIS)")],
    [
        new("instances", "Webserver", "Kein Webserver gefunden.",
            [new("title", "Webserver"), new("product", "Version", "sub"), new("state", "Stand", "badge"), new("config", "Konfiguration", "badge"), new("sites", "Seiten", "num"), new("ports", "Ports", "mono"), new("connections", "Verbindungen", "num"), new("errors", "Serverfehler in 24 Stunden", "num"), new("started", "Läuft seit", "date"), new("source", "Installiert als"), new("path", "Konfigurationsdatei", "mono", true),
             new("problem", "Fehler in der Konfiguration", "lines", true), new("note", "Hinweis", "lines", true), Hide("type"), Hide("run"), Hide("check"), Hide("reload"), Hide("restart"), Tone]),
        new("sites", "Seiten", "Keine Seite eingerichtet.",
            [new("title", "Seite"), new("folder", "Ordner oder Datei", "sub"), new("state", "Zustand", "badge"), new("hosts", "Adressen", "links"), new("cert", "Zertifikat"), new("expires", "Zertifikat gültig bis", "day"), new("pool", "Anwendungspool"), new("errors", "Serverfehler in 24 Stunden", "num"), new("target", "Ziel", "mono"), new("log", "Protokoll", "mono", true),
             Hide("type"), Hide("run"), Hide("poolRun"), Hide("thumb"), Hide("instance"), Tone], ["state"]),
        new("pools", "Anwendungspools", "Keine Anwendungspools.",
            [new("title", "Anwendungspool"), new("state", "Zustand", "badge"), new("memory", "Arbeitsspeicher", "bytes"), new("runtime", ".NET"), new("identity", "Läuft als", "mono"), new("sites", "Seiten", "lines"), new("started", "Prozess läuft seit", "date"), new("reason", "Ursache", "lines"), new("bits", "32 Bit", "", true), Hide("run"), Hide("crashed"), Hide("instance"), Tone], ["state"]),
        new("errors", "Fehler", "In den letzten 24 Stunden gab es keine Fehler.",
            [new("title", "Adresse", "mono"), new("site", "Seite"), new("code", "Fehler", "badge"), new("count", "Anzahl", "num"), new("last", "Zuletzt", "date"), new("meaning", "Was das heißt"), Hide("server"), Hide("type"), Hide("instance"), Tone], ["site", "code"]),
    ],
    [
        new("config.check", "Konfiguration prüfen", I.Ok, "instances") { Many = false, Query = true, When = "check=1", Text = "Prüft nur und ändert nichts." },
        new("instance.reload", "Neu laden", I.Again, "instances") { Many = false, When = "reload=1", Text = "Übernimmt die Konfiguration, ohne Besucher zu trennen. Vorher prüft Bastion sie, bei einem Fehler bleibt alles, wie es ist." },
        new("instance.restart", "Komplett neu starten …", I.Again, "instances") { Many = false, When = "restart=1", Danger = true, Ok = "Neu starten", Seconds = 180, Text = "Alle Seiten sind für einige Sekunden weg, Anmeldungen in Webanwendungen gehen verloren. Bei nginx, Apache und Caddy prüft Bastion vorher die Konfiguration." },
        new("site.start", "Starten", I.Play, "sites") { Quick = true, When = "type=iis;run=0" },
        new("site.stop", "Anhalten …", I.Stop, "sites") { Quick = true, When = "type=iis;run=1", Danger = true, Ok = "Anhalten", Text = "Besucher sehen dann eine Fehlerseite, bis du die Seite wieder startest.", Fields = [Reason] },
        new("site.restart", "Neu starten", I.Again, "sites") { When = "type=iis;run=1", Text = "Die Seite ist für einen Moment weg." },
        new("pool.start", "Starten", I.Play, "pools") { Quick = true, When = "run=0" },
        new("pool.recycle", "Neu starten", I.Again, "pools") { Quick = true, When = "run=1", Text = "Der IIS startet einen frischen Prozess und beendet den alten, sobald seine Anfragen fertig sind." },
        new("pool.stop", "Anhalten …", I.Stop, "pools") { When = "run=1", Danger = true, Ok = "Anhalten", Text = "Alle Seiten in diesem Anwendungspool melden dann „Fehler 503“, bis du ihn wieder startest.", Fields = [Reason] },
        new("error.lines", "Einträge im Protokoll", I.Page, "errors") { Many = false, Quick = true, Query = true, Text = "Zeigt Zeitpunkt und Adresse der letzten Einträge. Adressen von Besuchern und Suchbegriffe kürzt der Agent weg.", Columns = [new("title", "Zeitpunkt", "date"), new("method", "Art"), new("address", "Adresse", "mono"), new("code", "Fehler")] },
    ]) { Instances = "instances" };
}
