using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bastion.Server.Languages;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Backups;

/// <summary>Was hinter der Meldung eines Backup-Programms steckt, in einfachen Worten.</summary>
/// <param name="Cause">Ein Satz für Listen, sonst null: Dann steht dort die Meldung selbst.</param>
/// <param name="Text">Was das bedeutet.</param>
/// <param name="Steps">Was hilft.</param>
public sealed record BackupHelp(string? Cause, string? Text, [property: JsonIgnore] IReadOnlyList<string> Steps)
{
    /// <summary>In der Sprache des Benutzers. Einzelne Texte übersetzt die Ausgabe selbst, Listen nicht.</summary>
    [JsonPropertyName("steps")] public IEnumerable<string> Spoken => Steps.Select(s => Texts.Say(s));
}

/// <summary>
/// Übersetzt die Meldungen von Veeam, Proxmox, Windows und den anderen Programmen in Ursache und Abhilfe (ab 0.102.0). Die Meldung im Wortlaut bleibt immer daneben stehen,
/// denn erkannt wird nur, was hier steht.
/// </summary>
public static partial class BackupAdvice
{
    private const string Again = "Danach die Sicherung noch einmal starten.";

    private sealed record Rule(Regex Match, Func<string?, BackupHelp> Help);

    private static BackupHelp Of(string cause, string text, params string[] steps) => new(cause, text, steps);
    private static string Target(string? target, string with, string without) => target is { Length: > 0 } ? with.Replace("{0}", target, StringComparison.Ordinal) : without;

    /// <summary>Die erste passende Regel gilt, das Genaue steht deshalb vor dem Allgemeinen.</summary>
    private static readonly Rule[] Rules =
    [
        new(Damaged(), _ => Of("Sicherungen sind beschädigt.", "Die beschädigten Sicherungen lassen sich wahrscheinlich nicht vollständig zurückspielen. Alle anderen sind davon nicht betroffen.",
            "Die betroffenen Systeme bald neu sichern.", "Die Festplatten am Ziel prüfen, oft ist eine defekt.", "Die Prüfung danach noch einmal starten.")),
        new(Stopped(), _ => Of("Der Lauf wurde abgebrochen.", "Jemand hat ihn angehalten, oder das Gerät ist währenddessen neu gestartet.", "War das nicht gewollt, die Sicherung noch einmal starten.")),
        new(Owner(), _ => Of("Der Besitzer der Sicherungen am Ziel passt nicht.", "Der Abgleich darf nur Sicherungen ändern, die seinem eigenen Konto gehören. Diese Gruppe hat er ausgelassen.",
            "Am Ziel unter „Inhalt“ den Besitzer der Gruppe auf das Konto des Abgleichs ändern.", "Oder im Auftrag den passenden Besitzer eintragen.")),
        new(Full(), t => Of(Target(t, "Auf dem Ziel „{0}“ ist nicht genug Platz.", "Am Ziel ist nicht genug Platz."), "Ohne freien Platz kann das Programm keine neue Sicherung ablegen.",
            "Am Ziel Platz schaffen oder den Speicher vergrößern.", "Prüfen, ob alte Sicherungen aufgeräumt werden und wie viele das Programm aufheben soll.", Again)),
        new(Low(), t => Of(Target(t, "Auf dem Ziel „{0}“ wird der Platz knapp.", "Am Ziel wird der Platz knapp."), "Die Sicherung hat noch geklappt. Ist der Platz zu Ende, schlägt die nächste fehl.",
            "Am Ziel bald Platz schaffen oder weniger alte Sicherungen aufheben.")),
        new(Certificate(), _ => Of("Das Zertifikat des Ziels passt nicht mehr.", "Der Backup-Server hat ein anderes Zertifikat als bei der Einrichtung, zum Beispiel nach einer Erneuerung.",
            "Den neuen Fingerabdruck am Backup-Server ansehen.", "Ihn dort eintragen, wo das Ziel eingerichtet ist, in Proxmox VE unter „Rechenzentrum → Storage“.", Again)),
        new(Locked(), _ => Of("Das System ist gesperrt.", "Meist läuft dort noch eine andere Sicherung, oder eine frühere hat die Sperre nicht aufgehoben.",
            "Prüfen, ob gerade eine andere Sicherung oder ein Snapshot läuft.", "Läuft nichts, die Sperre am Host aufheben, bei Proxmox VE mit „qm unlock“ oder „pct unlock“.", Again)),
        new(Snapshot(), _ => Of("Windows konnte keinen Schnappschuss (VSS) anlegen.", "Ohne Schnappschuss lassen sich geöffnete Dateien und Datenbanken nicht sichern.",
            "Auf dem betroffenen System mit „vssadmin list writers“ nachsehen, was einen Fehler meldet, und den Dienst dazu neu starten.", "Prüfen, ob auf allen Laufwerken genug Platz frei ist.", "Hilft das nicht, das System neu starten.")),
        new(Truncate(), _ => Of("Das Transaktionsprotokoll ließ sich nicht kürzen.", "Die Sicherung selbst ist da. Das Protokoll der Datenbank wächst aber weiter, bis die Platte voll ist.",
            "In den Einstellungen des Auftrags das Konto für SQL Server prüfen. Es braucht das Recht, Protokolle zu sichern.", "Prüfen, ob die Datenbank gerade eingebunden ist.")),
        new(Disk(), _ => Of("Eine Platte liefert Lesefehler.", "Ein Teil der Daten ließ sich nicht lesen. Dahinter steckt oft eine Festplatte, die kaputtgeht.",
            "Die Festplatten des Systems und des Hosts bald prüfen.", "Wichtige Daten vorsichtshalber von Hand kopieren.", Again)),
        new(Guest(), _ => Of("Im gesicherten System läuft der Gast-Agent nicht.", "Die Sicherung hat geklappt, Datenbanken und offene Dateien darin sind aber vielleicht nicht ganz auf Stand.",
            "Im System den QEMU Guest Agent installieren und starten.")),
        new(License(), _ => Of("Die Lizenz reicht nicht oder ist abgelaufen.", "Das Programm sichert nur noch einen Teil oder gar nichts mehr.", "Die Lizenz in der Konsole des Backup-Programms ansehen und verlängern.")),
        new(Login(), t => Of(Target(t, "Die Anmeldung am Ziel „{0}“ hat nicht geklappt.", "Die Anmeldung hat nicht geklappt."), "Meist hat sich ein Kennwort geändert, oder dem Konto fehlt ein Recht.",
            "Im Backup-Programm Benutzer und Kennwort prüfen und neu eintragen.", "Prüfen, ob das Konto noch aktiv ist und dort schreiben darf.", Again)),
        new(Machine(), _ => Of("Der gesicherte Rechner war nicht erreichbar.", "Zur Zeit der Sicherung war er aus, nicht im Netz oder hat die Verbindung blockiert.",
            "Prüfen, ob der Rechner an ist und im Netz antwortet.", "Seine Firewall prüfen.", Again)),
        new(Unreachable(), t => Of(Target(t, "Das Ziel „{0}“ war nicht erreichbar.", "Das Ziel war nicht erreichbar."), "Das Backup-Programm kam nicht auf seinen Speicher, deshalb wurde nichts gesichert.",
            "Prüfen, ob das Ziel an ist und der Server es im Netz erreicht.", "Im Backup-Programm Adresse, Benutzer und Kennwort für das Ziel prüfen.", Again)),
        new(Slow(), _ => Of("Das Programm hat zu lange gewartet.", "Ein System oder das Ziel hat nicht rechtzeitig geantwortet, oft wegen hoher Last.", "Prüfen, ob zur gleichen Zeit viel anderes läuft, und die Sicherung sonst verschieben.", Again)),
    ];

    /// <summary>Vor der eigentlichen Meldung nennt der Agent, wie viele es trifft: „1 von 9 fehlgeschlagen: DO-EX-01, …“.</summary>
    [GeneratedRegex(@"^(\d+ von \d+ fehlgeschlagen: [^,]{1,100}|[^\s,]{1,63}), (?=\S)")] private static partial Regex Whose();

    /// <param name="note">Meldung, wie sie im Verlauf steht.</param>
    /// <param name="tone">warn oder bad, bei allem anderen gibt es nichts zu erklären.</param>
    public static BackupHelp? For(string? note, string? tone, string? target = null)
    {
        if (string.IsNullOrWhiteSpace(note) || tone is not ("warn" or "bad")) return null;
        foreach (var rule in Rules)
            if (rule.Match.IsMatch(note))
            {
                var help = rule.Help(target);
                // Beschädigte Sicherungen zählt der Agent schon selbst auf.
                if (rule == Rules[0]) return help with { Cause = null };
                return Whose().Match(note) is { Success: true } m && help.Cause is { } cause ? help with { Cause = $"{m.Groups[1].Value}. {cause}" } : help;
            }
        return null;
    }

    /// <summary>Warum sich ein Programm nicht abfragen lässt.</summary>
    public static BackupHelp ForFault(string? fault, string product) => fault switch
    {
        BackupAreas.FaultDenied => new($"{product} lässt den Bastion-Agent nicht hinein.", "Der Agent läuft als Konto SYSTEM. Dieses Konto hat dort noch keine Rolle.",
            ["In der Veeam-Konsole „Users and Roles“ öffnen.", "SYSTEM mit der Rolle „Veeam Backup Administrator“ eintragen. Ist die Anmeldung in zwei Schritten eingeschaltet, dort „Disable MFA for this account“ wählen.", "Hier auf „Live abfragen“ klicken."]),
        BackupAreas.FaultShell => new("Auf diesem Server fehlt PowerShell 7.", "Dieses Veeam lässt sich nur damit abfragen. Die vorhandene Windows PowerShell 5.1 reicht nicht.",
            ["PowerShell 7 auf dem Server installieren, ein Neustart ist nicht nötig. Ist es unter „Einstellungen → Agent → Zusatzprogramme“ freigegeben, lädt es der Agent auch von selbst.", "Danach hier auf „Live abfragen“ klicken."]),
        BackupAreas.FaultLogin => new($"{product} verlangt eine Anmeldung.", "Das Programm gibt seine Aufträge nur einem eigenen Benutzer heraus. Die Anmeldung bleibt verschlüsselt auf dem Gerät, Bastion speichert sie nicht.",
            ["In NAKIVO einen Benutzer mit Leserechten anlegen, zum Starten und Abbrechen braucht er mehr.", "Ihn hier über „Anmeldung hinterlegen“ eintragen."]),
        _ => new($"{product} lässt sich gerade nicht abfragen.", "Das Programm ist da, hat aber mit einem Fehler geantwortet.", ["Prüfen, ob seine Dienste laufen.", "Danach hier auf „Live abfragen“ klicken."]),
    };

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"beschädigt|verification failed|could not be verified|chunks? .{0,40}corrupt|corrupted", Any)] private static partial Regex Damaged();
    [GeneratedRegex(@"\babort(ed)?\b|interrupted|cancell?ed|stopped by|terminated by user|got signal|received interrupt|abgebrochen|vom Benutzer beendet", Any)] private static partial Regex Stopped();
    [GeneratedRegex(@"owner check failed|Besitzer passt nicht", Any)] private static partial Regex Owner();
    [GeneratedRegex(@"no space left|not enough (free )?(disk )?space|insufficient (disk )?space|disk (is )?full|quota exceeded|ENOSPC|out of (disk )?space|nicht genug (freier )?(Speicherplatz|Platz)|nicht genügend Speicherplatz|Datenträger voll|storage .{0,40}full", Any)] private static partial Regex Full();
    [GeneratedRegex(@"low (on )?(free |disk )?space|free (disk )?space .{0,40}(low|below|less)|(is )?running low|only .{0,20}free|Platz (wird )?knapp|wird der Platz knapp|noch \d+ ?% frei|below the (specified )?threshold", Any)] private static partial Regex Low();
    [GeneratedRegex(@"fingerprint|certificate|SSL (error|handshake)|TLS (error|handshake)|Zertifikat", Any)] private static partial Regex Certificate();
    [GeneratedRegex(@"\bis locked\b|can't (acquire )?lock|got (no )?lock|unable to (acquire|lock)|lock file|locked \(|gesperrt", Any)] private static partial Regex Locked();
    [GeneratedRegex(@"\bVSS\b|shadow ?copy|0x8004230|0x8004231|\bwriter\b|Schattenkopie|Volumeschatten", Any)] private static partial Regex Snapshot();
    [GeneratedRegex(@"truncate|transaction log|Transaktionsprotokoll", Any)] private static partial Regex Truncate();
    [GeneratedRegex(@"input/output error|\bI/O (device )?error|\bread error|cyclic redundancy|\bCRC\b|bad (block|sector)|medium error|Lesefehler|E/A-Gerätefehler|Datenfehler", Any)] private static partial Regex Disk();
    [GeneratedRegex(@"guest agent is not running|QEMU guest agent|guest-agent .{0,30}(fail|timeout)|guest-fsfreeze", Any)] private static partial Regex Guest();
    [GeneratedRegex(@"licen[sc]e|Lizenz", Any)] private static partial Regex License();
    [GeneratedRegex(@"access (is )?denied|logon failure|log ?in failed|authenticat|unauthori[sz]ed|\b40[13]\b|(user ?name|password) .{0,30}(incorrect|invalid|wrong)|(incorrect|invalid|wrong) .{0,20}(user ?name|password|credential)|permission (check failed|denied)|credentials? .{0,30}(expired|invalid|rejected)|Zugriff verweigert|Anmeldung .{0,60}(abgelaufen|fehlgeschlagen|abgelehnt)|Kennwort .{0,20}falsch", Any)] private static partial Regex Login();
    [GeneratedRegex(@"RPC[- ]server|failed to connect to (the )?(guest|agent|host|computer)|(host|computer|machine|guest|client|agent) .{0,60}(unreachable|not (be )?reach|is offline|not available|not respond)|offline seit|nicht erreichbar, das Gerät|RPC-Server", Any)] private static partial Regex Machine();
    [GeneratedRegex(@"network (path|name)|unreachable|no route to host|connection (was )?(refused|reset|closed|lost)|unable to connect|(can(no|')t|could not|failed to) connect|target .{0,40}not available|not available|not online|mount .{0,40}(fail|error)|Name or service not known|could not (be )?resolve|nicht erreichbar|Netzwerkpfad|Netzwerkname|konnte nicht gefunden werden", Any)] private static partial Regex Unreachable();
    [GeneratedRegex(@"timed? ?out|timeout|Zeitüberschreitung|nicht rechtzeitig", Any)] private static partial Regex Slow();
}
