using Bastion.Server.Assignments;
using Bastion.Server.Library;
using C = Bastion.Server.Workflows.WorkflowCatalog;

namespace Bastion.Server.Workflows;

/// <param name="Todo">Was noch auszufüllen ist, bevor er sich einschalten lässt.</param>
public sealed record WorkflowTemplate(string Key, string Icon, string Name, string Text, string Todo, int Minutes, IReadOnlyList<string> Tags, WorkflowDefinition Definition);

/// <summary>Fertige Anfänge für häufige Abläufe. Sie nennen nie einen Job, ein Skript oder ein Feld, das wählt der Benutzer selbst.</summary>
public static class WorkflowTemplates
{
    private const string Repair = "Selbst reparieren";
    private static FilterNode All(params FilterNode[] items) => new() { Op = "and", Items = [.. items] };
    private static FilterNode Is(string field, string value, string cmp = "eq") => new() { Field = field, Cmp = cmp, Value = value };
    private static WorkflowTrigger When(string kind, params (string Key, string Value)[] with) => new() { Id = "t-" + kind, Kind = kind, With = with.ToDictionary(w => w.Key, w => w.Value) };
    private static WorkflowStep Do(string kind, params (string Key, string Value)[] with) => new() { Id = Guid.NewGuid().ToString("N")[..12], Kind = kind, With = with.ToDictionary(w => w.Key, w => w.Value) };
    private static WorkflowStep Tell(string title, string text, string collect = "now") => Do(C.Notify, ("to", "team"), ("title", title), ("text", text), ("collect", collect));
    private static WorkflowStep If(string left, string cmp, string right, List<WorkflowStep> then, List<WorkflowStep>? other = null)
    {
        var s = Do(C.Branch, ("by", "value"), ("left", left), ("cmp", cmp), ("right", right));
        (s.Then, s.Else) = (then, other ?? []);
        return s;
    }
    private static WorkflowStep Named(WorkflowStep s, string name) { s.Save = name; return s; }
    private static WorkflowStep Quiet(WorkflowStep s) { s.When = WorkflowStep.Strict; return s; }
    /// <summary>Schritt aus einer fertigen Aktion.</summary>
    private static WorkflowStep Ready(string block, params (string Key, string Value)[] values)
        => Do(C.Do + block, ("values", ScriptIndex.Write(values.ToDictionary(v => v.Key, v => new ScriptValue(ScriptValue.Fixed, v.Value)))));
    private static WorkflowStep Ask(string facts) => Named(Do(C.Ai, ("ask", C.StepOf(C.Ai)!.Fields.First(f => f.Key == "ask").Usual), ("facts", facts)), "ki");
    private static string Every(int minutes) => new WorkflowSchedule("every", minutes).Json();
    private static string Morning => new WorkflowSchedule("times", Times: ["07:00"]).Json();

    /// <summary>Jedes Mal neu, denn die Schritte brauchen eigene Kennungen.</summary>
    public static IReadOnlyList<WorkflowTemplate> List() =>
    [
        new("new-pc", "pc", "Neuer PC", "Vergibt einen Tag, startet den Job für die Einrichtung, sucht nach Schwachstellen und meldet, wenn alles fertig ist.", "Wähle den Job für die Einrichtung.", 30, ["Einrichtung"], new()
        {
            Triggers = [When(C.New)], If = All(Is("class", "Workstation")),
            Then = [Do("tag", ("op", "add"), ("tag", "Neu")), Do("job", ("wait", "true"), ("minutes", "120")), Do("scan", ("what", "vuln")), Do("tag", ("op", "remove"), ("tag", "Neu")), Tell("Neuer PC ist fertig", "{Gerät} bei {Kunde} ist eingerichtet.")],
        }),
        new("dc", "pc", "Domänencontroller erkennen", "Setzt den Tag „DC“, sobald ein Server Domänencontroller ist, und nimmt ihn sonst wieder weg.", "", 1, ["Einrichtung"], new()
        {
            Triggers = [When(C.New), When(C.Role, ("op", "any"))], If = All(Is("role", "AD-Domain-Services", "contains")), PauseMinutes = 0,
            Then = [Do("tag", ("op", "add"), ("tag", "DC"))], Else = [Do("tag", ("op", "remove"), ("tag", "DC"))],
        }),
        new("retire", "bin", "PC ausmustern", "Hält Hardware, Programme und Notizen fest, fragt nach und entfernt dann Agent und Gerät. Startet nur von Hand.", "Bestätige den Schritt „Gerät entfernen“.", 15, ["Ausmustern"], new()
        {
            Triggers = [When(C.Hand)], PauseMinutes = 0, MaxDevices = 5,
            Questions = [new() { Key = "grund", Label = "Grund", Type = WorkflowQuestion.Choice, Choices = ["Defekt", "Ersetzt", "Verkauft", "Mitarbeiter ausgeschieden"] }],
            Then = [Do(C.Note, ("title", "Ausgemustert am {Datum}: {Eingabe.grund}")), Do(C.Remove, ("uninstall", "true")), Tell("PC ausgemustert", "{Gerät} bei {Kunde} ist entfernt. Grund: {Eingabe.grund}")],
        }),
        new("disk", "field", "Platte voll", "Räumt bei wenig Speicherplatz auf, prüft danach noch einmal und meldet sich nur, wenn es nicht gereicht hat.", "Bestätige den Schritt „Aufräumen“.", 20, [Repair, "Alarme"], new()
        {
            Triggers = [When(C.Alarm, ("level", "any"), ("name", "Speicher"))], PauseMinutes = 1440,
            Then = [Named(Ready("cleanup"), "putz"), Do("scan", ("what", "checks")), Do(C.Wait, ("minutes", "15"), ("again", "false")), Tell("Platte immer noch voll", "{Gerät} bei {Kunde}: {Meldung}. Das Aufräumen hat ergeben: {Ergebnis.putz.meldung}")],
        }),
        new("fix-updates", "again", "Updates scheitern", "Setzt Windows Update zurück, repariert Windows und versucht die Updates danach noch einmal. Klappt es wieder nicht, kommt eine Meldung.", "Bestätige den Schritt „Updates installieren“.", 30, [Repair, "Updates"], new()
        {
            Triggers = [When(C.UpdateFail)], If = All(Is("os", "Windows", "contains")), PauseMinutes = 4320,
            Then = [Named(Ready("repair", ("updateDienst", "true")), "reparatur"), Again()],
        }),
        new("fix-services", "gear", "Wichtige Dienste laufen lassen", "Sieht stündlich nach, ob deine Dienste laufen, und startet, was steht.", "Trage die Dienste ein, wähle die Geräte und bestätige den Schritt.", 5, [Repair], new()
        {
            Triggers = [When(C.Schedule, ("plan", Every(60)), ("for", "devices"))], If = All(Is("class", "Server")), PauseMinutes = 0, MaxDevices = 500, Then = [Ready("services")],
        }),
        new("isolate", "shield", "Verdächtiges Gerät isolieren", "Kommen eine Meldung des Virenscanners und ein neuer Administrator am selben Gerät zusammen, fragt er nach und trennt es dann vom Netz. Bastion bleibt erreichbar.", "Trage ein, wie der Alarm deines Virenscanners heißt, und bestätige den Schritt „Gerät isolieren“.", 30, ["Sicherheit"], new()
        {
            Triggers = [When(C.Alarm, ("level", "any"), ("name", "Defender")), When(C.Admin)], Together = 60, PauseMinutes = 240, MaxDevices = 3,
            Then = [Do(C.Approve, ("text", "{Gerät} bei {Kunde} vom Netz trennen? {Meldung}"), ("hours", "4")), Ready("isolate", ("minuten", "240")), Tell("Gerät isoliert", "{Gerät} bei {Kunde} ist vom Netz getrennt. Es endet nach vier Stunden von selbst.")],
        }),
        new("explain", "bell", "Alarm erklären lassen", "Die KI fasst einen kritischen Alarm zusammen und schlägt eine Lösung vor. Sie führt nichts aus.", "Richte zuerst den KI-Chat ein.", 10, ["Alarme"], new()
        {
            Triggers = [When(C.Alarm, ("level", "critical"))], PauseMinutes = 60, OnError = WorkflowStep.Continue,
            Then = [Ask("{Gerät} ({Betriebssystem}): {Auslöser}\n{Meldung}"), Tell("Alarm mit Vorschlag", "{Gerät} bei {Kunde}: {Meldung}\n\n{Ergebnis.ki}")],
        }),
        new("mail", "bell", "E-Mail wird zur Meldung", "Bekommt Bastion eine E-Mail von einem bekannten Absender, landet sie als Meldung beim Team.", "Trage die Absender ein.", 5, ["E-Mail"], new()
        {
            Triggers = [When(C.Mail, ("device", "false"))], PauseMinutes = 0, Then = [Tell("{Mail.Betreff}", "Von {Mail.Von}: {Mail.Text}")],
        }),
        new("service", "gear", "Dienst steht", "Startet den Dienst neu. Beim dritten Mal am selben Tag gibt es stattdessen eine Meldung.", "Trage den Namen des Dienstes ein und bestätige den Schritt.", 10, [Repair, "Alarme"], new()
        {
            Triggers = [When(C.Alarm, ("level", "any"), ("name", "Dienst"))], PauseMinutes = 5,
            Then = [If("{Lauf.HeuteAmGerät}", "lt", "3", [Do("service", ("op", "restart"))], [Tell("Dienst steht schon wieder", "{Gerät} bei {Kunde}: zum {Lauf.HeuteAmGerät}. Mal heute. {Meldung}")])],
        }),
        new("vuln", "shield", "Kritische Lücke schließen", "Aktualisiert das betroffene Programm in Wellen: erst wenige Geräte, dann der Rest. Bei einem Fehler hält er an.", "Bestätige den Schritt „Updates installieren“.", 15, ["Sicherheit"], Waves()),
        new("setup", "pc", "Neues Gerät einrichten", "Setzt einen Tag, füllt ein Feld und startet einen Job, sobald sich ein Agent zum ersten Mal meldet.", "Wähle Feld und Job.", 20, ["Einrichtung"], new()
        {
            Triggers = [When(C.New)], Then = [Do("tag", ("op", "add"), ("tag", "Neu")), Do("field", ("empty", "true")), Do("job", ("wait", "true"), ("minutes", "60"))],
        }),
        new("offline", "bell", "Server offline", "Wartet zehn Minuten und meldet sich nur, wenn der Server dann noch weg ist.", "", 5, ["Alarme"], new()
        {
            Triggers = [When(C.Offline, ("delay", "10"), ("ignore", "true"))], If = All(Is("class", "Server")), Then = [Tell("Server offline", "{Gerät} bei {Kunde} ist seit mehr als 10 Minuten weg.")],
        }),
        new("tags", "tag", "Tags nach Bedingung", "Setzt oder entfernt alle paar Stunden einen Tag, je nachdem, was zutrifft.", "Wähle Bedingungen und Tag.", 1, ["Tags"], new()
        {
            Triggers = [When(C.Schedule, ("plan", Every(360)), ("for", "devices"))], If = All(Is("os", "Windows Server", "contains")), PauseMinutes = 0, MaxDevices = 500,
            Then = [Do("tag", ("op", "add"))], Else = [Do("tag", ("op", "remove"))],
        }),
        new("fields", "field", "Leere Felder füllen", "Trägt in ein eigenes Feld einen Wert ein, wenn noch nichts darin steht.", "Wähle das Feld und den Wert.", 1, ["Felder"], new()
        {
            Triggers = [When(C.New), When(C.Schedule, ("plan", Every(1440)), ("for", "devices"))], PauseMinutes = 0, MaxDevices = 500, Then = [Do("field", ("empty", "true"))],
        }),
        new("retry", "job", "Job noch einmal versuchen", "Startet einen fehlgeschlagenen Job nach einer Pause einmal neu, danach kommt eine Meldung.", "Wähle den Job, zweimal denselben.", 10, ["Jobs"], new()
        {
            Triggers = [When(C.Job, ("result", "failed"))], PauseMinutes = 720, OnError = WorkflowStep.Continue,
            Then = [Do(C.Wait, ("minutes", "30"), ("again", "false")), Retry()],
        }),
        new("n8n", "web", "Alarm an n8n", "Ruft bei einem kritischen Alarm eine Webadresse auf, mit Gerät, Kunde und Meldung.", "Trage die Webadresse ein.", 5, ["n8n"], new()
        {
            Triggers = [When(C.Alarm, ("level", "critical"))], PauseMinutes = 0, Then = [Do(C.Web, ("method", "POST"))],
        }),
        new("admin", "user", "Neuer Administrator", "Meldet sofort, wenn an einem Gerät ein lokaler Administrator dazukommt.", "", 5, ["Sicherheit"], new()
        {
            Triggers = [When(C.Admin)], PauseMinutes = 0, Then = [Tell("Neuer lokaler Administrator", "{Gerät} bei {Kunde}: {Name}")],
        }),
        new("restart", "again", "Neustart nachholen", "Startet Geräte neu, die auf einen Neustart warten, aber nur in ihrer Wartung.", "Bestätige den Schritt „Neu starten“.", 5, ["Updates"], new()
        {
            Triggers = [When(C.Restart)], PauseMinutes = 1440, Then = [Quiet(Do("power", ("op", "restart"), ("delay", "300"), ("message", "Der PC startet in fünf Minuten neu, um Updates fertigzustellen."), ("back", "true")))],
        }),
        new("unseen", "clock", "Lange nicht gesehen", "Sammelt Geräte, die 30 Tage weg waren, in einer Meldung am Morgen.", "", 5, ["Aufräumen"], new()
        {
            Triggers = [When(C.Unseen, ("days", "30"))], MaxDevices = 200, Then = [Do("tag", ("op", "add"), ("tag", "Verschollen")), Tell("Lange nicht gesehen", "{Gerät} bei {Kunde}", "day")],
        }),
        new("warranty", "cal", "Garantie läuft ab", "Erinnert 30 Tage vor dem Datum in einem eigenen Feld.", "Wähle das Feld mit dem Datum.", 5, ["Aufräumen"], new()
        {
            Triggers = [When(C.Date, ("days", "30"))], MaxDevices = 200, Then = [Tell("Garantie läuft ab", "{Gerät} bei {Kunde}: {Auslöser}", "day")],
        }),
        new("found", "net", "Unbekanntes Gerät im Netz", "Meldet Geräte, die ein Netzwerkscan zum ersten Mal findet.", "", 5, ["Netzwerk"], new()
        {
            Triggers = [When(C.Schedule, ("plan", Morning), ("for", "devices")), When(C.Found)], If = All(new FilterNode { Field = "tags", Cmp = "contains", Value = "Netzwerkscan" }), PauseMinutes = 0,
            Then = [If("{Gefunden.IP}", "empty", "", [Do("netScan")], [Tell("Neues Gerät im Netz", "Bei {Kunde}: {Name}, {Gefunden.IP}", "hour")])],
        }),
        new("printer", "hand", "Drucker reparieren", "Knopf im Agent-Fenster: Der Benutzer startet die Warteschlange selbst neu.", "Bestätige den Schritt „Dienst“.", 10, ["Benutzer"], new()
        {
            Triggers = [When(C.Button, ("label", "Drucker reparieren"), ("hint", "Startet die Druckerwarteschlange neu. Offene Druckaufträge bleiben erhalten."))], If = All(Is("os", "Windows", "contains")), PauseMinutes = 10,
            Then = [Do("service", ("op", "restart"), ("name", "Spooler")), Do("message", ("title", "Drucker"), ("text", "Die Warteschlange ist neu gestartet. Versuche es jetzt noch einmal."), ("later", "false"))],
        }),
        new("joiner", "user", "Neuer Mitarbeiter", "Fragt Name, Anmeldename und Startkennwort ab und legt das Konto in der Domäne an.", "Wähle Domänencontroller und Ordner und bestätige den Schritt.", 15, ["Mitarbeiter"], new()
        {
            Triggers = [When(C.Hand)], PauseMinutes = 0, MaxDevices = 1,
            Questions = [new() { Key = "vorname", Label = "Vorname" }, new() { Key = "nachname", Label = "Nachname" }, new() { Key = "anmeldename", Label = "Anmeldename" }, new() { Key = "kennwort", Label = "Startkennwort", Type = WorkflowQuestion.Password }],
            Then = [Do("adNew", ("first", "{Eingabe.vorname}"), ("last", "{Eingabe.nachname}"), ("user", "{Eingabe.anmeldename}"), ("password", "{Eingabe.kennwort}")), Tell("Neuer Mitarbeiter", "{Eingabe.vorname} {Eingabe.nachname} hat jetzt ein Konto.")],
        }),
        new("leaver", "user", "Mitarbeiter scheidet aus", "Sperrt das Konto, entfernt es aus allen Gruppen und meldet es überall ab.", "Wähle den Domänencontroller und bestätige den Schritt.", 15, ["Mitarbeiter"], new()
        {
            Triggers = [When(C.Hand)], PauseMinutes = 0, MaxDevices = 1, Questions = [new() { Key = "anmeldename", Label = "Anmeldename" }],
            Then = [Do("adLeave", ("user", "{Eingabe.anmeldename}"), ("groups", "true"), ("logoff", "true"), ("note", "Ausgeschieden am {Datum}")), Tell("Mitarbeiter ausgeschieden", "Das Konto {Eingabe.anmeldename} ist gesperrt.")],
        }),
    ];

    private static WorkflowDefinition Waves()
    {
        var each = Do(C.Each, ("max", "100"), ("wave", "5"), ("stop", "true"));
        (each.If, each.Then) = (All(Is("class", "Workstation")), [Do("updates", ("what", "critical"))]);
        return new() { Triggers = [When(C.Schedule, ("plan", new WorkflowSchedule("times", Times: ["12:00"], Days: 31).Json()), ("for", "none")), When(C.Hand)], PauseMinutes = 0, Then = [each, Tell("Kritische Lücken", "Alle Wellen sind durch.")] };
    }

    private static WorkflowStep Again()
    {
        var updates = Do("updates", ("what", "system"));
        (updates.OnError, updates.Failed) = (WorkflowStep.Other, [Tell("Updates scheitern weiter", "{Gerät} bei {Kunde}: {Fehler}. Die Reparatur hat ergeben: {Ergebnis.reparatur.meldung}")]);
        return updates;
    }

    private static WorkflowStep Retry()
    {
        var job = Do("job", ("wait", "true"), ("minutes", "120"));
        (job.OnError, job.Failed) = (WorkflowStep.Other, [Tell("Job schlägt weiter fehl", "{Gerät} bei {Kunde}: {Name}. {Fehler}")]);
        return job;
    }
}
