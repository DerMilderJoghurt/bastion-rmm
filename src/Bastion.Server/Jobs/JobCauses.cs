using System.Text.RegularExpressions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Jobs;

/// <summary>Warum ein Lauf scheiterte, in einfachen Worten, und was hilft. Bekannt ist nur, was Windows zu seinen Fehlernummern schreibt oder was Bastion selbst meldet, sonst bleibt es offen.</summary>
public static partial class JobCauses
{
    /// <summary>Fehler von Windows beim Steuern von Diensten.</summary>
    private static InstallCause? Service(int code) => code switch
    {
        5 => new("denied", "Windows erlaubt das bei diesem Dienst nicht.", "Manche Dienste schützt Windows selbst, zum Beispiel die von Defender. Sie lassen sich nicht von außen steuern."),
        1051 => new("dependents", "Andere laufende Dienste brauchen diesen Dienst.", "Nimm sie im Job mit dazu oder wähle „Neu starten“ statt „Beenden“."),
        1052 or 1061 => new("busy", "Der Dienst nimmt gerade keinen Auftrag an.", "Meist startet oder stoppt er noch. Versuche es in ein paar Minuten noch einmal."),
        1053 => new("slow", "Der Dienst hat nicht rechtzeitig geantwortet.", "Oft hilft ein Neustart des Geräts. Bleibt es dabei, steht der Grund meist in der Ereignisanzeige unter „System“."),
        1058 => new("disabled", "Der Dienst ist auf diesem Gerät deaktiviert.", "Stelle am Gerät unter „Dienste“ den Starttyp auf „Manuell“ oder „Automatisch“ und führe den Job noch einmal aus."),
        1060 => new("missing", "Diesen Dienst gibt es auf dem Gerät nicht.", "Prüfe den Namen im Job. Es zählt der kurze Name, zum Beispiel „Spooler“."),
        1067 => new("crashed", "Der Dienst ist gleich nach dem Start abgestürzt.", "Den Grund nennt meist die Ereignisanzeige unter „Anwendung“. Oft fehlt eine Datei oder die Konfiguration stimmt nicht."),
        1068 => new("depends", "Ein anderer Dienst, den er braucht, läuft nicht.", "Sieh am Gerät unter „Dienste“ nach, wovon er abhängt, und starte diese Dienste. Danach den Job noch einmal ausführen."),
        1069 => new("login", "Der Dienst kann sich mit seinem Konto nicht anmelden.", "Meist hat sich das Kennwort des Dienstkontos geändert. Trage es am Gerät beim Dienst neu ein."),
        1079 => new("account", "Der Dienst läuft unter einem anderen Konto als die übrigen Dienste im selben Prozess.", "Stelle am Gerät beim Dienst wieder das übliche Konto ein."),
        _ => null,
    };

    /// <summary>Der Agent schreibt statt der Nummer schon einen Text (ServiceActions.WmiError im Agent).</summary>
    private static readonly (string Text, int Code)[] Said =
        [("Zugriff verweigert", 5), ("abhängige Dienste laufen noch", 1051), ("nimmt die Steuerung gerade nicht an", 1061), ("nicht rechtzeitig reagiert", 1053), ("nicht innerhalb von 30 Sekunden", 1053),
         ("Dienst ist deaktiviert", 1058), ("Anmeldung des Dienstes fehlgeschlagen", 1069), ("Fehlercode 13", 1068), ("Fehlercode 22", 1079)];

    [GeneratedRegex(@"\b(1\d{3})\b")]
    private static partial Regex Number();

    /// <summary>null = der Lauf ging gut, oder die Meldung sagt schon alles.</summary>
    public static InstallCause? Of(JobEntity? job, JobRunEntity run)
    {
        if (run.State is not (JobRunEntity.Failed or JobRunEntity.Warning or JobRunEntity.Expired)) return null;
        var (m, code) = (run.Message, run.Code);
        if (run.State == JobRunEntity.Expired) return new("offline", "Der Job lief zu diesem Termin nicht.", "Schalte im Job „Verpassten Lauf nachholen“ ein oder verlängere die Zeit, dann läuft er, sobald das Gerät wieder da ist.");
        if (m is AgentActionService.Offline or AgentActionService.Lost || m.StartsWith("Keine Rückmeldung", StringComparison.Ordinal) || m.StartsWith("Bastion wurde", StringComparison.Ordinal))
            return new("lost", "Das Gerät hat sich während des Laufs nicht mehr gemeldet.", "Prüfe, ob es online ist, und führe den Job dann noch einmal aus.");
        if (m.StartsWith("Dafür braucht das Gerät mindestens Agent", StringComparison.Ordinal) || m.Contains("ist zu alt", StringComparison.Ordinal)) return new("agent", "Der Agent auf dem Gerät ist zu alt für diesen Job.", "Aktualisiere den Agent am Gerät und führe den Job dann noch einmal aus.");
        if (m.StartsWith("Das Terminal ist", StringComparison.Ordinal)) return new("locked", "Eine Regel sperrt das Terminal für dieses Gerät.", "Ändere die Sperre unter Einstellungen → Fernzugriff oder nimm das Gerät aus dem Job.");
        switch (job?.Kind)
        {
            case JobKinds.Service:
                if (run.State == JobRunEntity.Warning || m.Contains("gibt es auf diesem Gerät nicht", StringComparison.Ordinal)) return Service(1060);
                var said = $"{m}\n{run.Errors}";
                return code is { } c && Service(c) is { } known ? known : Said.Where(x => said.Contains(x.Text, StringComparison.Ordinal)).Select(x => Service(x.Code)).FirstOrDefault() is { } by ? by : Number().Matches(run.Errors).Select(x => Service(int.Parse(x.Value))).FirstOrDefault(x => x is not null)
                    ?? new("service", "Windows konnte den Dienst nicht steuern.", "Die Fehlerausgabe unten nennt den genauen Grund. Oft hilft ein Neustart des Geräts.");
            case JobKinds.Uninstall:
                var step = JobService.StepOf(run).Items?.FirstOrDefault(i => i.Ok == false);
                if (m.Contains("Keine Rückmeldung", StringComparison.Ordinal) || step?.Message?.StartsWith("Keine Rückmeldung", StringComparison.Ordinal) == true) return InstallCauses.All["timeout"];
                return InstallCauses.All.GetValueOrDefault(step?.Cause ?? InstallCauses.Unknown);
            case JobKinds.Power:
                if (m.Contains("1271", StringComparison.Ordinal)) return new("screen", "Der Bildschirm ist gesperrt, und es ist noch jemand angemeldet.", "Windows startet dann nur neu, wenn im Job „Programme zwangsweise schließen“ an ist. Oder nimm „Überspringen, solange jemand angemeldet ist“.");
                if (m.Contains("verhindert", StringComparison.Ordinal) || m.Contains("aufgehalten", StringComparison.Ordinal)) return new("blocked", "Ein offenes Programm hat Windows aufgehalten, meist mit der Frage, ob es speichern soll.", "Schließe das Programm am Gerät oder schalte im Job „Programme zwangsweise schließen“ ein. Nicht gespeicherte Arbeit geht dabei verloren.");
                if (m.Contains("ließ sich nicht abmelden", StringComparison.Ordinal)) return new("signout", "Der Agent konnte einen Benutzer nicht abmelden, deshalb hat er nicht neu gestartet.", "Melde den Benutzer am Gerät ab und führe den Job dann noch einmal aus. Mit „Programme zwangsweise schließen“ geht es auch so, nicht gespeicherte Arbeit ist dann aber weg.");
                if (m.Contains("nicht wieder da", StringComparison.Ordinal)) return new("away", "Das Gerät ist herunter-, aber nicht wieder hochgefahren.", "Prüfe es vor Ort oder über die Fernwartungskarte. Vielleicht wartet es beim Start auf eine Eingabe, etwa für BitLocker.");
                return null;
            case JobKinds.Wol:
                if (m.StartsWith("Kein anderes Gerät", StringComparison.Ordinal)) return new("helper", "Ein Weckpaket muss aus demselben Netz kommen, dort ist gerade kein Gerät mit Agent online.", "Lass am Standort ein Gerät durchlaufen, zum Beispiel einen Server.");
                if (m.Contains("MAC", StringComparison.Ordinal)) return new("mac", "Ohne MAC-Adresse lässt sich das Gerät nicht wecken.", "Lies das Inventar einmal ein, solange das Gerät online ist.");
                return new("asleep", "Das Weckpaket ging hinaus, das Gerät ist aber nicht aufgewacht.", "Schalte Wake-on-LAN im BIOS und beim Netzwerkadapter ein. Über WLAN und nach einem Stromausfall klappt es oft nicht.");
            case JobKinds.Cmd:
                if (m.Contains("nicht rechtzeitig", StringComparison.Ordinal)) return new("timeout", "Der Befehl lief länger als die Höchstdauer im Job.", "Vielleicht wartet er auf eine Eingabe, die es dort nicht gibt. Sonst stelle im Job eine längere Höchstdauer ein.");
                return code switch
                {
                    9009 or 1 when run.Errors.Contains("nicht gefunden", StringComparison.Ordinal) || run.Errors.Contains("not recognized", StringComparison.Ordinal) || code == 9009 => new("unknown", "Windows kennt diesen Befehl nicht.", "Prüfe die Schreibweise oder gib den ganzen Pfad zum Programm an."),
                    5 => new("denied", "Dem Befehl fehlen Rechte.", "Er läuft als SYSTEM. Auf Netzlaufwerke und Dateien eines Benutzers kommt er so oft nicht."),
                    { } => new("exit", $"Der Befehl selbst meldet mit Code {code} einen Fehler.", "Was der Code bedeutet, bestimmt das Programm. Die Ausgabe unten nennt meist den Grund."),
                    _ => null,
                };
            default: return null;
        }
    }
}
