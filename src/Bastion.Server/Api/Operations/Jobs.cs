using Bastion.Server.Jobs;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagJobs = "Jobs";
    private const string JobItems = "Je Eintrag „Job:Gerät“, zwei Ids mit Doppelpunkt dazwischen. Beide stehen in list_job_alarms.";
    private const string JobDevices = "Ids von Geräten, mit Komma getrennt.";

    private static Operation Job(string method, string path, string id, string summary, string handler, string? permission = null)
        => Page(method, "/jobs" + path, id, TagJobs, summary, "/Jobs/Index", handler).Needs(permission ?? (method == "GET" ? P.JobsView : P.Any.JobsManage));

    private static Operation JobFields(Operation op) => op.OneOf("kind", [.. JobKinds.All.Select(k => k.Key)])
        .About("kind", "cmd = CMD-Befehl, power = neu starten oder herunterfahren, service = Dienste, uninstall = Programme deinstallieren, wol = Wake-on-LAN, notice = Nachricht an Benutzer, maintenance = Wartungsmodus, scan = Schwachstellen-Scan, script = Skript aus der Bibliothek, install = Software installieren, block = fertige Aktion von Bastion. Jede Art braucht zusätzlich ihr eigenes Recht.")
        .About("options", "Was der Job tut, ersetzt alles Bisherige. cmd: script, seconds. power: op (restart, shutdown), users (ask, warn, skip), warn (Minuten), asks, askEvery (Minuten), when (always, needed, uptime), days, force. service: op (restart, start, stop), services [{name,label}], onlyRunning. "
            + "uninstall: source (windows, winget, brew, apt, dnf, flatpak, snap, own), programs [{id,name}], below (nur ältere Versionen). wol: macs (leer = die Geräte des Jobs), verify. notice: title, text, hours, close, reply. maintenance: title, minutes, quiet. scan: files. script: scriptId, values. install: source (aus list_job_choices, „packageSources“), programs [{id,name}], upgrade (Vorhandenes aktualisieren), runAs (system, user). "
            + "block: block und values {\"name\": {\"mode\": \"fixed\", \"value\": \"…\"}}, beides aus list_job_choices („blocks“).")
        .About("plan", "Zeitplan in der Ortszeit der Geräte, ersetzt alles Bisherige. schedule: timed, every, once, device (einmal je Gerät, auch auf späteren) oder none. timed: times [\"03:00\"], repeat (daily, weekly, monthly, quarterly, yearly), days (Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64), "
            + "day, week (1 bis 4, 5 = der letzte), month. every: every (Minuten, ab 15), fromBoot, days. once: at. device: first, from, to. Dazu atBoot, bootDelay (Sekunden) und catchUp (Minuten, 0 = Verpasstes nicht nachholen).")
        .About("assignments", "Ids der Zuweisungen aus list_job_choices („targets“). Eine leere Liste entfernt alle. Das braucht die Rechte für alle Kunden.").About("devices", "Ids einzelner Geräte. Eine leere Liste entfernt alle.")
        .OneOf("alarm", [.. JobRules.Alarms.Select(a => a.Key)]).About("alarm", "Alarm, wenn der Job scheitert: none, warn oder bad.").OneOf("warnAlarm", [.. JobRules.Alarms.Select(a => a.Key)]).About("warnAlarm", "Alarm, wenn der Job mit einer Warnung endet: none, warn oder bad. Skripte und Befehle enden mit Exit-Code 0 = OK, 1 = Fehler, 2 = Warnung.").About("retry", "Nach so vielen Minuten noch einmal versuchen, 0 = nicht.")
        .About("holidays", "Leer = egal, skip = an Feiertagen nicht, only = nur an Feiertagen. Welche Tage das sind, steht in den Vorgaben für Jobs.")
        .About("secure", "Vorher absichern: leer = nein, point = Wiederherstellungspunkt von Windows, snapshot = Snapshot der virtuellen Maschine. Geht das nicht, läuft der Job nicht.")
        .About("inWaves", "true = in Wellen, false = alle Geräte auf einmal.").About("waves", "devices (Testgeräte, sonst nimmt Bastion „first“ Geräte), first, percent (zweite Welle in Prozent), pause (Minuten dazwischen), stop (ab so viel Prozent Fehlern hält Bastion an).");

    private static IEnumerable<Operation> ForJobs() =>
    [
        Job("GET", "", "list_jobs", "Alle Jobs mit Art, Zeitplan, nächstem Termin und Fehlern", "Jobs").Needs(P.JobsView),
        Job("GET", "/choices", "list_job_choices", "Was beim Anlegen eines Jobs zur Wahl steht: Arten, Zuweisungen und Geräte", "Choices", P.JobsManageEdit),
        Job("GET", "/find", "find_job_items", "Dienste oder Programme aus dem Inventar suchen, für die Angaben eines Jobs", "Find").Needs(P.JobsView).Require("what").OneOf("what", "services", "programs").OneOf("source", [.. JobRules.Sources.Select(s => s.Key)]).About("source", "Nur bei Programmen, Vorgabe windows.").About("q", "Jedes Wort muss vorkommen."),
        Job("GET", "/{id}", "get_job", "Ein Job mit allen Geräten, ihrem letzten Lauf und seinen Einstellungen", "Job").Needs(P.JobsView),
        JobFields(Job("POST", "", "create_job", "Job anlegen", "Save").Needs(P.JobsManageEdit)).Hide("job").Require("name", "kind", "plan").Risky().Hint("Er läuft ab dem nächsten Termin von selbst auf allen passenden Geräten."),
        JobFields(Job("PUT", "/{job}", "update_job", "Job ändern", "Save").Needs(P.JobsManageEdit)).Into<Guid>("job", "job").Risky().Hint("Was fehlt, bleibt wie gespeichert. „options“ und „plan“ gelten immer im Ganzen, vorher mit get_job lesen („form“)."),
        JobFields(Job("POST", "/preview", "preview_job", "Nachsehen, welche Geräte ein Job treffen würde und wann er liefe, ohne ihn zu speichern", "Preview").Needs(P.JobsManageEdit)).Hide("name", "description", "enabled").About("job", "Id eines vorhandenen Jobs, dann ergänzt er, was fehlt."),
        Job("PUT", "/enabled", "toggle_jobs", "Jobs ein- oder ausschalten, das gilt für alle ihre Geräte", "Toggle").Needs(P.JobsManageSwitch).Require("jobs"),
        Job("POST", "/{job}/cancel", "cancel_job", "Einen Job für ein einzelnes Gerät abbrechen, alle weiteren Termine entfallen", "Cancel").Needs(P.JobsManageSwitch).Risky(),
        Job("DELETE", "", "delete_jobs", "Jobs mit allen Läufen und Alarmen löschen", "Delete").Needs(P.JobsManageDelete).Require("jobs").Risky(),
        Job("POST", "/run", "run_jobs", "Jobs sofort ausführen, der Zeitplan bleibt", "Run", P.JobsRunStart).Require("jobs").About("devices", "Nur auf diesen Geräten, Ids mit Komma getrennt. Leer = auf allen des Jobs.").About("outside", "true = auch auf genannten Geräten, die nicht zum Job gehören, ein einziges Mal.").Risky(),

        Job("GET", "/{id}/compare", "compare_job_results", "Den letzten fertigen Lauf je Gerät vergleichen, mit den Rückgaben als Spalten", "Compare").Needs(P.JobsView),
        Job("GET", "/{id}/compare/file", "download_job_results", "Den Vergleich eines Jobs als CSV-Tabelle", "CompareFile").Needs(P.JobsView).File(),
        Job("GET", "/runs", "list_job_runs", "Läufe von Jobs mit Ergebnis, die neuesten zuerst", "Runs").Needs(P.JobsView),
        Job("GET", "/runs/{id}", "get_job_run", "Ein Lauf mit Ursache in einfachen Worten, Fehlercode, Ausgabe und Ablauf", "Run").Needs(P.JobsView),
        Job("GET", "/runs/{id}/text", "download_job_run", "Alles zu einem Lauf als Textdatei", "RunText").Needs(P.JobsView).File(),
        Job("POST", "/runs/{run}/cancel", "cancel_job_run", "Einen wartenden oder laufenden Lauf abbrechen", "CancelRun", P.JobsRunCancel),
        Job("DELETE", "/devices/{device}/runs", "delete_device_runs", "Verlauf von Jobs und Skripten auf einem Gerät löschen, einzelne Läufe oder alle", "Forget").Needs(P.JobsManageHistory).Risky().About("runs", "Ids von Läufen aus list_job_runs, mit Komma getrennt.").About("scripts", "Ids von Läufen aus list_script_runs, mit Komma getrennt.")
            .OneOf("all", "jobs", "scripts", "both").About("all", "Statt einzelner Ids alles auf diesem Gerät: jobs, scripts oder both.").Hint("Der Zeitplan bleibt, gelöschte Läufe werden nicht nachgeholt. Das Protokoll behält seine Einträge."),
        Job("GET", "/devices/{device}", "list_device_jobs", "Jobs, die auf einem Gerät laufen, samt Verlauf", "Device").Needs(P.JobsView),

        Job("GET", "/alarms", "list_job_alarms", "Je Job und Gerät der letzte Lauf und ob ein Alarm offen ist", "Alarms").Needs(P.JobsView),
        Job("POST", "/alarms/confirm", "confirm_job_alarms", "Alarme von Jobs bestätigen", "Confirm", P.JobsRunConfirm).Require("items").About("items", JobItems),
        Job("POST", "/alarms/snooze", "snooze_job_alarms", "Alarme von Jobs bis zu einem Zeitpunkt zurückstellen", "Snooze", P.JobsRunConfirm).Require("items", "until").About("items", JobItems),
        Job("POST", "/alarms/reopen", "reopen_job_alarms", "Bestätigte oder zurückgestellte Alarme von Jobs wieder öffnen", "Reopen", P.JobsRunConfirm).Require("items").About("items", JobItems),
        Job("POST", "/alarms/done", "acknowledge_job_failures", "Fehler von Jobs als erledigt markieren, der Alarm wird geschlossen", "Acknowledge", P.JobsRunConfirm).Require("items").Optional("older").About("items", JobItems)
            .About("run", "Nur mit einem einzelnen Eintrag: dieser Lauf statt des letzten Fehlers.").About("older", "true = auch die älteren Fehler dieses Jobs auf diesem Gerät."),

        Job("GET", "/restarts", "list_restarts", "Je Gerät die Laufzeit seit dem Start, ob ein Neustart nötig ist und wann einer geplant ist", "Restarts").Needs(P.JobsView),
        Job("POST", "/restarts", "plan_restart", "Neustart sofort oder zu einem Zeitpunkt planen, daraus wird ein einmaliger Job", "PlanRestart").Needs(P.JobsManageRestarts).Require("devices").About("devices", JobDevices).About("at", "Ortszeit des Geräts, zum Beispiel 2027-01-10T22:00. Leer = sofort.")
            .OneOf("users", JobRules.Ask, JobRules.Warn, JobRules.Skip).About("users", "Angemeldete Benutzer: ask = fragen, warn = nur vorwarnen, skip = nicht neu starten, solange jemand angemeldet ist.").About("warn", "Vorwarnzeit in Minuten.")
            .About("asks", "Nur mit „ask“: So oft darf der Benutzer verschieben.").About("force", "true = Programme zwangsweise schließen, nicht gespeicherte Arbeit geht verloren.").About("catchUp", "Einen verpassten Neustart bis zu so viele Minuten später nachholen, 0 = nicht.").Risky(),
        Job("POST", "/restarts/cancel", "cancel_restart", "Einmalig geplante Neustarts absagen", "CancelRestart").Needs(P.JobsManageRestarts).Require("devices").About("devices", JobDevices),
        Read("jobs", "get_job_settings", TagSettings, "Vorgaben für Jobs", "Jobs").Needs(P.SettingsJobsView),
        Page("PUT", "/settings/jobs", "set_job_settings", TagSettings, "Vorgaben für Jobs: Verzögerung nach dem Systemstart, Nachholen, Alarm und Verlauf", "/Settings/Jobs", "").Needs(P.SettingsJobs).Merge()
            .About("bootDelay", "Sekunden nach dem Start des Geräts.").About("catchUp", "Minuten, nur für neue Jobs.").OneOf("alarm", [.. JobRules.Alarms.Select(a => a.Key)]).OneOf("warnAlarm", [.. JobRules.Alarms.Select(a => a.Key)]).About("warnAlarm", "Alarm bei einer Warnung, nur für neue Jobs.").About("days", "So viele Tage bleibt der Verlauf, 0 = unbegrenzt.")
            .OneOf("region", [.. JobHolidays.Regions.Select(r => r.Key)]).About("region", "Feiertage dieser Region, leer = nur die eigenen.").About("ownDays", "Eigene freie Tage, je Zeile „24.12.“ oder „24.12.2027“."),
    ];
}
