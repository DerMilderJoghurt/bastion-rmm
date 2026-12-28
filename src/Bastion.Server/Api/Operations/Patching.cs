using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagPatching = "Patchmanagement";
    private const string PatchDays = "Tage, die Bastion nach dem Erscheinen wartet, 0 bis 365. -1 = Verzögerung der Kategorie.";

    private static Operation Patch(string method, string path, string id, string summary, string handler) => Page(method, "/patch-management" + path, id, TagPatching, summary, "/Patching/Index", handler).Needs(method == "GET" ? P.UpdatesView : P.Any.PatchingManage);

    private static Operation PatchPolicy(Operation op)
    {
        foreach (var severity in Patching.PatchRules.Severities.Select(s => s.Key))
            op = op.OneOf(severity, "allow", "manual", "ignore").About(severity, "allow = automatisch installieren, manual = nur von Hand, ignore = nicht installieren.").About(severity + "Days", PatchDays);
        return op.About("assignments", "Ids der Zuweisungen aus list_patch_policies („targets“), mit Komma getrennt. „none“ entfernt alle.").About("priority", "Treffen mehrere Richtlinien ein Gerät, gewinnt die höhere Zahl.")
            .OneOf("mode", [.. Patching.PatchRules.Modes.Select(m => m.Key)]).About("mode", "patch = Bastion installiert, pause = vorübergehend installiert weder Bastion noch Windows etwas von selbst, windows = Windows macht es selbst mit den Einstellungen, die vorher am Gerät galten.")
            .About("pausedUntil", "Nur mit „pause“: Zeitpunkt mit Zeitzone, ab dem die Richtlinie von selbst wieder installiert, zum Beispiel 2027-01-10T22:00:00Z. „none“ = ohne Ende.")
            .About("office", "true aktualisiert auch Microsoft 365 und Office (Klick-und-Los).").OneOf("schedule", "now", "timed", "every").About("schedule", "now = sofort nach der Freigabe, timed = nur zu den Uhrzeiten in „times“, every = in dem Abstand aus „every“.")
            .About("every", "Nur mit „every“: Abstand in Minuten, 15 bis 44640. 60 = jede Stunde. Es zählen die Wochentage aus „days“.").About("fromBoot", "Nur mit „every“: true zählt den Abstand ab dem Start des Geräts, false nimmt feste Zeiten über den Tag ab 00:00.")
            .About("times", "Bis zu vier Uhrzeiten in der Ortszeit des Geräts, mit Komma getrennt und mindestens zwei Stunden auseinander, zum Beispiel 02:00,14:00.").OneOf("missed", [.. Patching.Timetable.MissedChoices])
            .About("missed", "Wenn das Gerät zur Uhrzeit aus war: skip = nicht nachholen, day = später am selben Tag, next = bis zum nächsten Termin.").About("atBoot", "true = installiert zusätzlich kurz nach jedem Neustart des Geräts.")
            .OneOf("repeat", "daily", "weekly", "monthly").About("days", "Wochentage als Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64. Monatlich mit „week“ genau einer.")
            .About("day", "Nur monatlich ohne „week“: Tag im Monat, 1 bis 28.").About("week", "Nur monatlich: der wievielte Wochentag aus „days“, 1 bis 4, 5 = der letzte. 0 = am Tag aus „day“.")
            .OneOf("restart", [.. Patching.PatchRules.Restarts]).About("restart", "never = nie (Vorgabe), ask = mit Rückfrage beim Benutzer, needed = nur wenn Windows es verlangt, neededoff = dann herunterfahren, always = immer neu starten, alwaysoff = immer herunterfahren, installed = nach jeder Installation.").About("postpone", "Nur bei „ask“: Der Benutzer darf den Neustart verschieben.").About("asks", "Nur bei „ask“: Nach so vielen Anfragen startet das Gerät neu.").About("askEvery", "Nur bei „ask“: Minuten bis zur nächsten Anfrage, 15, 30, 60, 120, 240, 360 oder 480.")
            .About("warnings", "Nur bei „ask“: So viele Minuten vor dem erzwungenen Neustart kommt je eine Vorwarnung, mit Komma getrennt. Vorgabe 30,15,5,1, höchstens sechs zwischen 1 und 240.");
    }

    private static Operation PatchBlock(Operation op) => op.OneOf("criterion", "kb", "id", "title", "category").About("criterion", "kb = KB-Nummer, id = Update-ID, title = Text im Titel, category = Name der Kategorie.")
        .OneOf("scope", "global", "customer", "assignment").About("target", "Id des Kunden oder der Zuweisung, bei „global“ leer.").OneOf("effect", "block", "manual", "allow").About("effect", "block = gar nicht installieren, manual = nur von Hand, allow = sofort erlauben.");

    private static IEnumerable<Operation> ForPatching() =>
    [
        Patch("GET", "/updates", "list_pending_windows_updates", "Ausstehende Windows-Updates auf allen Geräten mit Entscheidung, Richtlinie und Termin. Optionale („optional“) bietet Windows nur zur Auswahl an, sie zählen nicht als ausstehend.", "Updates").Needs(P.UpdatesView).About("device", "Nur die Updates dieses Geräts."),
        Patch("POST", "/plans", "plan_windows_updates", "Windows-Updates sofort, wie eine Richtlinie oder zu einem eigenen Zeitpunkt installieren", "Plan").Needs(P.Any.UpdatesInstall).Require("items").About("items", "Je Eintrag „Id des Geräts:Id des Updates“ aus list_pending_windows_updates, mit Komma getrennt.")
            .OneOf("mode", "now", "policy", "time").About("policy", "Nur bei „policy“: Id der Richtlinie, deren nächster Termin gilt. Leer = die Richtlinie, die für das Gerät gilt.").About("at", "Nur bei „time“: Zeitpunkt in der Ortszeit des Geräts, zum Beispiel 2027-01-10T22:00.")
            .OneOf("restart", "never", "needed", "always").About("restart", "never = nicht neu starten (Vorgabe), needed = nur wenn Windows es verlangt, always = immer.").Risky(),
        Patch("DELETE", "/plans", "cancel_planned_windows_updates", "Von Hand eingeplante Windows-Updates absagen", "Unplan").Needs(P.UpdatesInstallPlan).Require("ids").About("ids", "Ids der Pläne aus list_pending_windows_updates, mit Komma getrennt."),
        Patch("GET", "/categories", "list_patch_categories", "Kategorien von Windows-Updates mit Schweregrad und Verzögerung", "Categories").Needs(P.UpdatesViewRules),
        Patch("PUT", "/categories/{category}", "update_patch_category", "Schweregrad und Verzögerung einer Kategorie ändern", "Category").Needs(P.PatchingManageCategories).OneOf("severity", [Patching.PatchRules.Auto, .. Patching.PatchRules.Severities.Select(s => s.Key)]).About("severity", "auto = so wie Microsoft das einzelne Update bewertet, das gibt es nicht bei Kategorien mit own = true.").About("days", "Tage, die Bastion nach dem Erscheinen wartet, 0 bis 365."),
        Patch("GET", "/policies", "list_patch_policies", "Alle Patch-Richtlinien mit Zuweisungen, Freigaben, Zeitplan und Neustart", "Policies").Needs(P.UpdatesViewRules),
        PatchPolicy(Patch("POST", "/policies", "create_patch_policy", "Patch-Richtlinie anlegen", "SavePolicy").Needs(P.PatchingManagePolicies)).Hide("policy").Require("name"),
        PatchPolicy(Patch("PUT", "/policies/{policy}", "update_patch_policy", "Patch-Richtlinie ändern", "SavePolicy").Needs(P.PatchingManagePolicies)).Hint("Was fehlt, bleibt wie gespeichert."),
        Patch("PUT", "/policies/{policy}/enabled", "toggle_patch_policy", "Patch-Richtlinie ein- oder ausschalten", "TogglePolicy").Needs(P.PatchingManagePolicies),
        Patch("DELETE", "/policies/{policy}", "delete_patch_policy", "Patch-Richtlinie löschen", "DeletePolicy").Needs(P.PatchingManagePolicies).Risky(),
        Patch("GET", "/blocks", "list_patch_blocks", "Sperr-Regeln für Windows-Updates", "Blocks").Needs(P.UpdatesViewRules),
        PatchBlock(Patch("POST", "/blocks", "create_patch_block", "Sperr-Regel für Windows-Updates anlegen", "SaveBlock").Needs(P.PatchingManageBlocks)).Hide("block").Require("name", "criterion", "value"),
        PatchBlock(Patch("PUT", "/blocks/{block}", "update_patch_block", "Sperr-Regel für Windows-Updates ändern", "SaveBlock").Needs(P.PatchingManageBlocks)).Hint("Was fehlt, bleibt wie gespeichert."),
        Patch("PUT", "/blocks/{block}/enabled", "toggle_patch_block", "Sperr-Regel ein- oder ausschalten", "ToggleBlock").Needs(P.PatchingManageBlocks),
        Patch("DELETE", "/blocks/{block}", "delete_patch_block", "Sperr-Regel löschen", "DeleteBlock").Needs(P.PatchingManageBlocks).Risky(),
        Patch("GET", "/history", "list_windows_update_history", "Installierte, teilweise und ganz fehlgeschlagene Windows-Updates mit Auslöser und Ursache, auch solche, die nach dem Neustart wieder ausstehen", "History").Needs(P.UpdatesView).About("from", "Erster Tag. Leer = vor 30 Tagen.").About("to", "Letzter Tag. Leer = heute.").About("minor", "true = auch Virensignaturen."),
        Patch("GET", "/control", "list_update_control", "Welche Windows-Geräte Updates bekommen und wer sie installiert", "Control").Needs(P.UpdatesViewRules),
        Page("GET", "/devices/{device}/patch-rules", "device_patch_rules", TagPatching, "Patch-Richtlinien und Sperr-Regeln, die für ein Gerät gelten", "/Patching/Index", "Device").Needs(P.UpdatesView),
        Patch("GET", "/export", "export_patch_management", "Ausstehende Updates, Verlauf oder Update-Steuerung als CSV-Datei", "Export").Needs(P.UpdatesView).OneOf("what", "updates", "history", "control").File(),
    ];
}
