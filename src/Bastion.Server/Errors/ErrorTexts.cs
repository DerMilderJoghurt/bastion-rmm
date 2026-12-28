namespace Bastion.Server.Errors;

/// <summary>Ein Fehler in einfachen Worten.</summary>
/// <param name="Text">Was passiert ist und was es bedeutet.</param>
/// <param name="Advice">Was man tun kann.</param>
public sealed record ErrorExplained(string Title, string Text, string Advice);

/// <summary>Übersetzt Fehlercodes und Ausnahmen in das, was ein Mensch wissen will (ab 0.98.0).</summary>
public static class ErrorTexts
{
    private const string Report = "Das ist ein Fehler in Bastion, an deinen Geräten musst du nichts ändern. Kopier die Angaben und melde ihn.";
    private const string Again = "Meist klappt es beim nächsten Versuch. Kommt der Fehler immer wieder, kopier die Angaben und melde ihn.";

    public static ErrorExplained Of(ServerErrorEntity e) => ByCode(e.Code) ?? ByException(e) ?? ByStatus(e);

    private static ErrorExplained? ByCode(string code) => code switch
    {
        ErrorFact.OldForm => new("Das Formular war abgelaufen", "Die Seite war lange offen oder jemand hat sich in einem anderen Tab neu angemeldet. Bastion hat zur Sicherheit nichts gespeichert.", "Die Seite neu laden und die Änderung noch einmal machen."),
        ErrorFact.DatabaseGone => new("Die Datenbank war nicht erreichbar", "Bastion hat keine Antwort von PostgreSQL bekommen, zum Beispiel weil der Container gerade neu gestartet ist.", "Prüf, ob der Container der Datenbank läuft und noch Speicherplatz frei ist. Nach einem Update oder Neustart ist der Fehler normal und hört von selbst auf."),
        "22001" => new("Ein Wert ist zu lang für die Datenbank", "Ein Text war länger, als das Feld in der Datenbank erlaubt. Deshalb wurde dieser Teil nicht gespeichert.", Report),
        "22021" or "22P05" => new("Ein Text enthält unerlaubte Zeichen", "Die Datenbank hat einen Text wegen eines Zeichens abgelehnt, das sie nicht speichern kann.", Report),
        "23505" => new("Diesen Eintrag gibt es schon", "Zwei Vorgänge wollten gleichzeitig denselben Eintrag anlegen. Der erste ist gespeichert, der zweite nicht.", Again),
        "23503" => new("Ein zugehöriger Eintrag fehlt", "Der Vorgang bezieht sich auf etwas, das inzwischen gelöscht ist oder das noch gebraucht wird.", "Die Seite neu laden und nachsehen, ob es den Eintrag noch gibt."),
        "40001" or "40P01" => new("Zwei Vorgänge kamen sich in die Quere", "Beide wollten zur selben Zeit dieselben Daten ändern. Die Datenbank hat einen davon abgebrochen.", Again),
        "53100" => new("Der Speicherplatz der Datenbank ist voll", "PostgreSQL konnte nichts mehr schreiben. Solange das so ist, speichert Bastion nichts.", "Auf dem Server Speicherplatz schaffen. Wie viel frei ist, steht unter Einstellungen → Wartung."),
        "57014" => new("Eine Abfrage hat zu lange gedauert", "Die Datenbank hat die Abfrage abgebrochen, weil sie zu lange lief.", "Ist der Server gerade stark ausgelastet, später noch einmal versuchen. " + Again),
        "42P01" or "42703" => new("In der Datenbank fehlt eine Tabelle oder Spalte", "Das Update der Datenbank ist nicht vollständig durchgelaufen, oder ein älterer Server greift auf eine neuere Datenbank zu.", "Bastion neu starten, dann holt es fehlende Schritte nach. Bleibt der Fehler, kopier die Angaben und melde ihn."),
        { Length: 5 } => new("Die Datenbank hat einen Vorgang abgelehnt", "PostgreSQL konnte die Daten so nicht annehmen. Dieser Teil wurde nicht gespeichert.", Report),
        _ => null,
    };

    private static ErrorExplained? ByException(ServerErrorEntity e) => e.Exception switch
    {
        "DbUpdateConcurrencyException" => new("Jemand hat gleichzeitig gespeichert", "Derselbe Eintrag wurde in der Zwischenzeit geändert oder gelöscht. Damit nichts verloren geht, hat Bastion die zweite Änderung verworfen.", "Die Seite neu laden und die Änderung noch einmal machen."),
        "NpgsqlException" => ByCode("57014"),
        "HttpRequestException" => new("Eine Adresse im Netz hat nicht geantwortet", "Bastion wollte Daten von einem anderen Server holen und kam nicht durch oder bekam eine Absage.", "Prüf, ob der Bastion-Server ins Internet kommt und ob eine Firewall die Adresse sperrt. Bastion versucht es von selbst wieder."),
        "TimeoutException" or "TaskCanceledException" => new("Eine Antwort kam nicht rechtzeitig", "Bastion hat auf ein Gerät oder einen anderen Server gewartet und dann aufgegeben.", "Prüf, ob das Gerät eingeschaltet und verbunden ist, und versuch es noch einmal."),
        "UnauthorizedAccessException" => new("Auf eine Datei war kein Zugriff möglich", "Bastion durfte eine Datei oder einen Ordner auf dem Server nicht öffnen.", "Prüf die Rechte am Datenverzeichnis von Bastion. Es muss dem Benutzer gehören, unter dem der Container läuft."),
        // So meldet es SignalR. Ab 0.107.1 steht es nicht mehr hier, ältere Einträge bleiben.
        "IOException" when e.Detail.Contains("' disconnected.", StringComparison.Ordinal) => new("Die Verbindung zu einem Gerät ist abgebrochen", "Das Gerät hat sich getrennt, während Bastion auf seine Antwort gewartet hat, zum Beispiel bei einem Neustart oder beim Update des Agents.", "Ist das Gerät wieder online, ist nichts zu tun."),
        "IOException" when e.Source != ErrorSources.Agent => new("Eine Datei ließ sich nicht lesen oder schreiben", "Beim Zugriff auf eine Datei oder eine Verbindung ist etwas schiefgegangen, zum Beispiel weil der Datenträger voll ist.", "Prüf den freien Speicherplatz des Servers unter Einstellungen → Wartung."),
        "JsonException" => new("Daten hatten ein falsches Format", "Bastion konnte Daten nicht lesen, weil sie anders aufgebaut waren als erwartet.", Report),
        "BadHttpRequestException" when e.Status is 400 or 408 => new("Die Anfrage kam nicht vollständig an", "Die Verbindung ist mitten im Senden abgebrochen oder war zu langsam.", "Noch einmal versuchen. Kommt es öfter vor, prüf die Verbindung und den Reverse Proxy."),
        _ => null,
    };

    private static ErrorExplained ByStatus(ServerErrorEntity e) => e.Status switch
    {
        400 when e.Address.StartsWith("/api/v1", StringComparison.Ordinal) => new("Angaben im API-Aufruf passen nicht", "Im Aufruf fehlt eine Angabe oder sie hat das falsche Format. Bastion hat nichts geändert.", "Den Aufruf mit der Beschreibung in Swagger vergleichen."),
        400 => new("Die Angaben waren unvollständig oder ungültig", "Bastion konnte mit der Anfrage nichts anfangen und hat nichts geändert.", "Die Seite neu laden und noch einmal versuchen. " + Again),
        403 => new("Dafür fehlt ein Recht", "Der Benutzer oder der API-Key darf das mit seiner Rolle nicht. Bastion hat nichts geändert.", "Soll er es dürfen, gib seiner Rolle unter Einstellungen → Rollen & Rechte das passende Recht."),
        405 => new("Diese Adresse nimmt den Aufruf so nicht an", "Die Adresse gibt es, aber nicht für diese Art von Aufruf, zum Beispiel POST statt GET.", "Bei eigenen Programmen den Aufruf mit der Beschreibung in Swagger vergleichen. Sonst ist nichts zu tun."),
        408 => new("Eine Antwort kam nicht rechtzeitig", "Die Anfrage hat zu lange gedauert und wurde abgebrochen.", Again),
        409 => new("Der Vorgang passt nicht zum jetzigen Stand", "Der Eintrag hat sich in der Zwischenzeit geändert, oder etwas anderes läuft gerade noch.", "Die Seite neu laden und noch einmal versuchen."),
        410 => new("Das gibt es nicht mehr", "Der Link oder die Verbindung war abgelaufen oder wurde beendet.", "Auf der Seite in Bastion neu öffnen."),
        413 => new("Die Datei ist zu groß", "Die Anfrage war größer, als Bastion an dieser Stelle erlaubt.", "Eine kleinere Datei nehmen. Die Grenze steht neben dem Feld zum Hochladen."),
        415 => new("Dieses Format kennt Bastion hier nicht", "Der Inhalt der Anfrage hatte ein Format, das diese Adresse nicht annimmt.", "Bei eigenen Programmen den Aufruf mit der Beschreibung in Swagger vergleichen."),
        429 => new("Zu viele Anfragen in kurzer Zeit", "Von dieser Adresse oder mit diesem Key kamen mehr Anfragen, als Bastion in einer Minute annimmt. Die übrigen hat es abgewiesen.", "Bei eigenen Programmen seltener anfragen. Kennst du die Adresse nicht, kannst du sie unter Einstellungen → Zugriff sperren."),
        >= 400 and < 500 => new("Bastion hat die Anfrage abgelehnt", "Die Anfrage passte nicht zu dem, was Bastion an dieser Stelle erwartet.", Again),
        502 => new("Ein anderer Server hat falsch geantwortet", "Bastion hat die Anfrage weitergereicht und keine brauchbare Antwort bekommen.", Again),
        503 => new("Bastion war gerade nicht bereit", "Der Server ist noch gestartet oder war mit etwas anderem beschäftigt.", "Einen Moment warten und noch einmal versuchen."),
        504 => new("Das Gerät hat nicht rechtzeitig geantwortet", "Bastion hat das Gerät gefragt, aber keine Antwort bekommen.", "Prüf, ob das Gerät eingeschaltet und verbunden ist, und versuch es noch einmal."),
        _ when e.Source == ErrorSources.Agent => new("Eine Meldung vom Gerät ließ sich nicht verarbeiten", "Das Gerät hat etwas geschickt, und beim Speichern ist ein Fehler aufgetreten. Dieser Teil fehlt in Bastion oder ist veraltet.", Report),
        _ when e.Source == ErrorSources.Task && e.Exception.Length == 0 => new("Eine Aufgabe im Hintergrund ist gescheitert", "Bastion konnte etwas nicht erledigen, das es von selbst macht. Was genau, steht unter „Adresse“.", Again),
        _ when e.Source == ErrorSources.Task => new("Absturz in einer Aufgabe im Hintergrund", "Bastion erledigt manches von selbst, ohne dass jemand klickt. Dabei ist ein Fehler aufgetreten. Beim nächsten Mal versucht es Bastion wieder.", Again),
        _ => new("In Bastion ist ein Fehler aufgetreten", "Beim Bearbeiten der Anfrage ist etwas passiert, womit Bastion nicht gerechnet hat.", Report),
    };

    /// <summary>Kurze Angabe zum Status, 0 ist keiner.</summary>
    public static string StatusOf(ServerErrorEntity e) => e.Status > 0 ? e.Status.ToString(System.Globalization.CultureInfo.InvariantCulture) : e.Exception.Length > 0 ? "Absturz" : "Fehler";
    public static string Badge(ServerErrorEntity e) => e.Status is >= 400 and < 500 ? "warn" : "bad";
    /// <summary>Kleine Zeile unter dem Titel: Ausnahme und Code oder der Grund.</summary>
    public static string Kind(ServerErrorEntity e) => e.Exception.Length > 0 ? e.Code.Length == 5 ? $"{e.Exception} {e.Code}" : e.Exception : e.Status > 0 ? e.Message : "";
    /// <summary>Was in der Spalte „Adresse“ steht.</summary>
    public static string Place(ServerErrorEntity e) => e.Source == ErrorSources.Task && e.Message.Length > 0 ? e.Message : e.Address;
    public static string Way(ServerErrorEntity e) => e.Source switch { ErrorSources.Agent => "Agent-Verbindung", ErrorSources.Task => "Hintergrund", _ => e.Method };
    public static string Who(ErrorWho who) => who.Kind switch { ErrorWho.Key => $"API-Key „{who.Name}“", ErrorWho.Program => $"KI-Programm „{who.Name}“", _ => who.Name };
}
