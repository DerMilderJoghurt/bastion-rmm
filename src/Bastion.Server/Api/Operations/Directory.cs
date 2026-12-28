using Bastion.Shared.Contracts;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagDirectory = "Active Directory und Entra Connect";
    private const string Controller = "Geht auf Domänencontrollern mit Agent.";
    private const string AdminNote = "Für Konten und Gruppen mit Macht über die ganze Domäne braucht es zusätzlich das Recht „ad.admin.accounts“.";
    private const string DirectoryIds = "Kennungen der Objekte aus „list_directory_objects“, mehrere mit Komma, höchstens 500.";

    private static Operation Directory(string method, string path, string id, string summary, string op) =>
        OnDevice(method, "/directory" + path, id, TagDirectory, summary, "Ad").Needs(ActiveDirectory.AdChanges.Permission(op)).With("op", op).Hide("password", "logoff", "data", "ids").Optional("logoff");

    private static IEnumerable<Operation> ForDirectory() =>
    [
        OnDevice("GET", "/directory", "directory_overview", TagDirectory, "Active Directory eines Domänencontrollers: Domäne, Zahlen und Auffälligkeiten", "AdOverview").Needs(P.AdView).Hint(Controller),
        OnDevice("GET", "/directory/folders", "list_directory_folders", TagDirectory, "Ordner der Domäne als Baum", "AdTree").Needs(P.AdView).Optional("all").About("all", "Auch die Systemordner von Windows zeigen."),
        OnDevice("GET", "/directory/objects", "list_directory_objects", TagDirectory, "Benutzer, Gruppen, Computer und andere Objekte der Domäne", "AdList").Needs(P.AdView).Optional("all")
            .About("folder", "Id des Ordners, ohne Angabe die Domäne selbst.").About("scope", "one = nur dieser Ordner, sub = mit Unterordnern, all = ganze Domäne.").OneOf("scope", "one", "sub", "all")
            .About("q", "Sucht in Name, Anmeldename und E-Mail.").About("query", "Fertige Abfrage: locked = gesperrt, soon = Kennwort läuft bald ab, noagent = Computer ohne Agent.").OneOf("query", "locked", "soon", "noagent").About("all", "Auch die Systemordner von Windows zeigen."),
        OnDevice("GET", "/directory/objects/{item}", "get_directory_object", TagDirectory, "Ein Objekt der Domäne aus dem gespeicherten Stand, mit Gruppen und Mitgliedern", "AdObject").Needs(P.AdView),
        OnDevice("GET", "/directory/objects/{item}/details", "get_directory_object_details", TagDirectory, "Alle Attribute eines Objekts, live vom Domänencontroller", "AdDetail").Needs(P.AdView).Hint("Kennwörter und Schlüssel gibt der Agent nicht heraus."),
        OnDevice("GET", "/directory/accounts", "check_directory_accounts", TagDirectory, "Auffällige Konten der Domäne: gesperrt, abgelaufen, lange nicht angemeldet, zu schwach geschützt", "AdAccounts").Needs(P.AdView).About("days", "Ab so vielen Tagen ohne Anmeldung fällt ein Konto auf, Vorgabe 90."),
        OnDevice("GET", "/directory/replication", "directory_replication", TagDirectory, "Domänencontroller, Replikation und Betriebsmasterrollen", "AdReplication").Needs(P.AdViewReplication),
        OnDevice("GET", "/directory/recycle-bin", "list_directory_recycle_bin", TagDirectory, "Gelöschte Objekte im Papierkorb der Domäne", "AdBin").Needs(P.AdViewBin),
        OnDevice("GET", "/directory/policies", "list_group_policies", TagDirectory, "Gruppenrichtlinien und Kennwortregeln der Domäne", "AdPolicies").Needs(P.AdViewPolicies),
        OnDevice("GET", "/directory/policies/{policy}", "get_group_policy", TagDirectory, "Eine Gruppenrichtlinie: wo sie verknüpft ist, für wen sie gilt und wo sie nicht ankommt", "AdPolicy").Needs(P.AdViewPolicies),
        OnDevice("GET", "/directory/policies/{policy}/settings", "get_group_policy_settings", TagDirectory, "Was in einer Gruppenrichtlinie steht, live vom Domänencontroller", "AdPolicyContent").Needs(P.AdViewPolicies).Hint("Den Inhalt ändern geht nur in der Gruppenrichtlinienverwaltung von Microsoft."),
        OnDevice("GET", "/directory/policies/{policy}/why/{item}", "explain_group_policy", TagDirectory, "Warum eine Gruppenrichtlinie bei einem Computer oder Benutzer ankommt oder nicht", "AdWhy").Needs(P.AdViewPolicies).About("item", "Id des Computers oder Benutzers in der Domäne."),
        OnDevice("POST", "/directory/refresh", "refresh_directory", TagDirectory, "Einen Bereich live abfragen, das Ergebnis ersetzt den gespeicherten Stand", "AdLive").Needs(P.Any.AdView).Require("kind").OneOf("kind", [.. AdKinds.All])
            .About("kind", "ad.base = Domäne und Regeln, ad.objects = Verzeichnis, ad.repl = Replikation, ad.gpos = Gruppenrichtlinien, ad.deleted = Papierkorb, gpo.result = angekommene Richtlinien am Gerät, entra.state = Entra Connect."),

        // Ändern
        Directory("POST", "/objects/unlock", "unlock_directory_accounts", "Konten der Domäne entsperren", AdOps.Unlock).Needs(P.AdPasswordUnlock).Ids(),
        Directory("PUT", "/objects/password", "reset_directory_password", "Kennwort eines Domänenkontos zurücksetzen", AdOps.Password).Needs(P.AdPasswordReset).Ids().Show("password").Require("password").Data("mustChange (bei der nächsten Anmeldung ändern) und unlock (gleich entsperren), beide true oder false.").Risky()
            .About("password", "Neues Kennwort. Bastion speichert es nicht.").Hint("Nur ein Konto je Aufruf. " + AdminNote),
        Directory("POST", "/objects/require-password-change", "require_directory_password_change", "Kennwort bei der nächsten Anmeldung ändern lassen", AdOps.MustChange).Needs(P.AdPasswordReset).Ids(),
        Directory("POST", "/objects/enable", "enable_directory_accounts", "Konten der Domäne aktivieren", AdOps.Enable).Needs(P.AdManageSwitch).Ids(),
        Directory("POST", "/objects/disable", "disable_directory_accounts", "Konten der Domäne deaktivieren", AdOps.Disable).Needs(P.AdManageSwitch).Ids().Risky(),
        Directory("POST", "/objects", "create_directory_object", "Benutzer, Gruppe, Computer, Kontakt oder Ordner in der Domäne anlegen", AdOps.Create).Needs(P.Any.AdManage).Show("password").Require("data").About("password", "Kennwort eines neuen Benutzers. Bastion speichert es nicht.")
            .Data("kind (user, group, pc, ou oder mail für einen Kontakt), name, target (Id des Ordners), sam (Anmeldename vor Windows 2000), upn (name@firma.example), fields (Attribute, je eine Liste mit Werten, zum Beispiel {\"givenName\":[\"Max\"]}), enabled, mustChange, neverExpires, groups (Ids), bei Gruppen scope (global, local, universal) und distribution."),
        Directory("PUT", "/objects/{ids}", "update_directory_object", "Eigenschaften eines Objekts der Domäne ändern", AdOps.Edit).Needs(P.Any.AdManage).Ids().Require("data").Hint("Nicht genannte Angaben bleiben, wie sie sind. " + AdminNote)
            .Data("fields (Attribute, je eine Liste mit Werten, leer = löschen), sam, upn, enabled, mustChange, neverExpires, unlock, expires (JJJJ-MM-TT, leer = nie), computers, groups und quitGroups (Ids), members und quitMembers (Ids), primary, scope, distribution, protected, boss (Id des Vorgesetzten oder Verwalters, leer = niemand)."),
        Directory("PUT", "/objects/{ids}/name", "rename_directory_object", "Objekt der Domäne umbenennen", AdOps.Rename).Needs(P.Any.AdManage).Ids().Require("data").Data("name, dazu auf Wunsch sam, upn und fields mit displayName."),
        Directory("PUT", "/objects/folder", "move_directory_objects", "Objekte in einen anderen Ordner der Domäne verschieben", AdOps.Move).Needs(P.AdManageFolders).Ids().Require("data").Data("target (Id des Ordners).").Hint("Danach gelten unter Umständen andere Gruppenrichtlinien. " + AdminNote),
        Directory("POST", "/objects/groups", "add_to_directory_groups", "Objekte in Gruppen der Domäne aufnehmen", AdOps.Join).Needs(P.AdManageMembers).Ids().Require("data").Data("groups (Liste mit Ids der Gruppen)."),
        Directory("DELETE", "/objects/groups", "remove_from_directory_groups", "Objekte aus Gruppen der Domäne entfernen", AdOps.Quit).Needs(P.AdManageMembers).Ids().Require("data").Data("groups (Liste mit Ids der Gruppen).").Risky(),
        Directory("POST", "/objects/offboard", "offboard_directory_user", "Mitarbeiter ausscheiden lassen: deaktivieren, Kennwort ersetzen, Gruppen entfernen, verschieben, abmelden", AdOps.Leave).Needs(P.AdManageLeave).Ids().Show("logoff").Require("data").Risky()
            .Data("enabled (false = Konto deaktivieren), scramble (Kennwort durch ein zufälliges ersetzen), quitAll (aus allen Gruppen entfernen), target (Id des Ordners), note (Notiz in der Beschreibung).").About("logoff", "Den Benutzer auch an allen Geräten des Kunden abmelden."),
        Directory("DELETE", "/objects", "delete_directory_objects", "Objekte der Domäne löschen", AdOps.Delete).Needs(P.AdDeleteObjects).Ids().Data("expect (beim Löschen eines Ordners die Zahl der Objekte darin, zur Sicherheit).").Risky().Hint("Wiederherstellen geht nur, wenn der Papierkorb der Domäne an ist. " + AdminNote),
        Directory("POST", "/recycle-bin/restore", "restore_directory_objects", "Gelöschte Objekte aus dem Papierkorb der Domäne wiederherstellen", AdOps.Restore).Needs(P.AdDeleteRestore).Ids("Kennungen aus „list_directory_recycle_bin“, mehrere mit Komma.").Data("target (Id des Ordners, ohne Angabe der Ordner von damals)."),
        Directory("POST", "/recycle-bin/enable", "enable_directory_recycle_bin", "Papierkorb der Domäne einschalten", AdOps.Bin).Needs(P.AdAdminAccounts).Risky().Hint("Das gilt für die ganze Gesamtstruktur und lässt sich nie wieder ausschalten."),
        Directory("POST", "/replication/sync", "sync_domain_controllers", "Alle Domänencontroller jetzt abgleichen", AdOps.Sync).Needs(P.AdManageSync),
        Directory("POST", "/replication/roles", "move_operations_master_roles", "Betriebsmasterrollen auf diesen Domänencontroller verschieben", AdOps.Roles).Needs(P.AdAdminAccounts).Require("data").Data("roles (Liste aus pdc, rid, infra, schema, naming).").Risky().Hint("Geht nur, solange der bisherige Server läuft. Eine Rolle erzwungen übernehmen kann Bastion nicht."),
        Directory("PUT", "/password-rules", "save_directory_password_rule", "Kennwortregel der Domäne anlegen oder ändern", AdOps.RuleSave).Needs(P.AdAdminAccounts).Require("data").Risky()
            .Data("rule, darin: id (leer = Regel der Domäne, „new“ = neue Regel), name, minLength, complex, maxDays (0 = nie), minDays, history, lockAfter (0 = nie), lockMinutes, windowMinutes, order und for (Ids globaler Gruppen und Benutzer). Alle Werte angeben, sie ersetzen die bisherigen."),
        Directory("DELETE", "/password-rules/{ids}", "delete_directory_password_rule", "Kennwortregel der Domäne löschen", AdOps.RuleDelete).Needs(P.AdAdminAccounts).Ids("Id der Regel aus „list_group_policies“.").Risky(),

        // Gruppenrichtlinien an Geräten
        OnDevice("POST", "/directory/policies/reload", "reload_group_policies_on_devices", TagDirectory, "Gruppenrichtlinien auf Geräten der Domäne neu laden", "AdGpoRefresh").Needs(P.AdManagePolicies).About("devices", "Ids der Geräte, ohne Angabe alle, die gerade online sind."),
        OnDevice("GET", "/group-policies", "device_group_policies", TagDirectory, "Gruppenrichtlinien, die an einem Gerät wirklich ankommen, und warum andere nicht", "Gpo").Needs(P.ServicesViewPolicies),
        OnDevice("POST", "/group-policies/reload", "reload_group_policies", TagDirectory, "Gruppenrichtlinien eines Geräts neu laden", "GpoRefresh").Needs(P.AdManagePolicies),

        // Entra Connect
        OnDevice("GET", "/entra-connect", "entra_connect_state", TagDirectory, "Entra Connect: Zustand, letzte Läufe und Objekte, die nicht ankommen", "Entra").Needs(P.EntraView),
        Entra("/sync", "start_entra_sync", "Abgleich mit Microsoft Entra jetzt starten", EntraOps.Delta).Needs(P.EntraControlSync),
        Entra("/full-sync", "start_full_entra_sync", "Vollständigen Abgleich mit Microsoft Entra starten", EntraOps.Full).Needs(P.EntraControlSync).Risky().Hint("Bei großen Domänen dauert das Stunden. Nötig ist es nur nach geänderten Regeln oder einem Fehler."),
        Entra("/stop", "stop_entra_sync", "Laufenden Abgleich mit Microsoft Entra abbrechen", EntraOps.Stop).Needs(P.EntraControlSwitch).Risky(),
        Entra("/pause", "pause_entra_sync", "Zeitplan des Abgleichs mit Microsoft Entra anhalten", EntraOps.Off).Needs(P.EntraControlSwitch).Risky(),
        Entra("/resume", "resume_entra_sync", "Zeitplan des Abgleichs mit Microsoft Entra wieder einschalten", EntraOps.On).Needs(P.EntraControlSwitch),
    ];

    private static Operation Entra(string path, string id, string summary, string op) => OnDevice("POST", "/entra-connect" + path, id, TagDirectory, summary, "Entra").Needs(P.Any.EntraControl).With("op", op);

    private static Operation Ids(this Operation o, string text = DirectoryIds) => o.Show("ids").Require("ids").About("ids", text);
    private static Operation Data(this Operation o, string text) => o.Show("data").Json("data").About("data", "Objekt mit " + text);
    /// <summary>Eine Angabe wieder zeigen, die <see cref="Directory"/> für alle Aufträge versteckt.</summary>
    private static Operation Show(this Operation o, string name) { o.Hidden.Remove(name); return o; }
}
