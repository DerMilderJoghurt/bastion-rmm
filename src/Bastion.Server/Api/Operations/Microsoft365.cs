using Bastion.Server.Microsoft365;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagM365 = "Microsoft 365", M365Page = "/M365/Details";

    /// <summary>Was Bastion in einem Microsoft 365 ändert. Die Antwort nennt jeden Schritt mit seinem Ergebnis.</summary>
    private static Operation InTenant(string method, string path, string id, string summary, string handler, string right) => Page(method, "/m365/{id}" + path, id, TagM365, summary, M365Page, handler).Needs(right)
        .Hint("Geht nur, wenn „Verwalten“ für dieses Microsoft 365 eingeschaltet ist. Konten mit Admin-Rolle ändert Bastion nicht. Steht state auf running, zeigt m365_change, wie es weitergeht.");
    private static Operation Users(this Operation o) => o.Require("users").About("users", "Ids der Benutzer aus m365_area users, mit Komma getrennt.");
    private static Operation Mailbox(this Operation o) => o.Require("user").About("user", "Anmeldename oder Id des Kontos, dem das Postfach gehört.");

    private static Operation AtTenant(string method, string path, string id, string summary, string handler) => Page(method, "/customers/{id}" + path, id, TagM365, summary, Customer, handler);

    private static IEnumerable<Operation> ForMicrosoft365() =>
    [
        Query("/m365", "list_m365", TagM365, "Alle verbundenen Microsoft 365 im Vergleich: Benutzer, Lizenzen, Sicherheitsbewertung und Benutzer ohne Mehrfaktor", ApiQueries.M365Async).Needs(P.M365View),
        Page("GET", "/m365/{id}", "get_m365", TagM365, "Ein Microsoft 365 mit dem Wichtigsten aus jedem Bereich", M365Page, "State").Needs(P.M365View),
        Page("GET", "/m365/{id}/areas/{area}", "m365_area", TagM365, "Ein Bereich eines Microsoft 365 mit allem, was Bastion zuletzt gelesen hat", M365Page, "Area").Needs(P.M365View).OneOf("area", [.. M365Areas.All.Select(a => a.Key)])
            .About("area", "users = Benutzer (synced = aus dem Active Directory), Gruppen und Admin-Rollen, security = Mehrfaktor, Regeln, Risiken und Bewertung, alerts = Meldungen von Defender, audit = wer im Tenant was geändert hat, licenses = Lizenzen und Abos, mailboxes = Postfächer mit Stand ihres Backups, Weiterleitungen und verdächtige Regeln (rules), storage = OneDrive, SharePoint und Teams, devices = Geräte aus Entra und Intune, apps = Apps mit Rechten und Schlüsseln, health = Störungen und Ankündigungen, domains = Domains mit SPF, DKIM und DMARC."),
        AtTenant("POST", "/m365", "connect_m365", "Microsoft 365 eines Kunden mit einer von Hand angelegten App verbinden", "M365ByHand").Needs(P.M365Connect).Hide("tenant").Require("directory", "app", "secret").M365Secret(),
        AtTenant("PUT", "/m365/{tenant}/manage", "manage_m365", "Verwalten für ein Microsoft 365 ein- oder ausschalten", "M365Manage").Needs(P.M365Connect).About("on", "true = Bastion darf hier ändern, false = nur lesen.").Hint("Einschalten geht nur, wenn die App beim Kunden die Rechte zum Ändern schon hat. Sonst muss jemand in der Oberfläche neu verbinden."),
        AtTenant("PUT", "/m365/{tenant}/connection", "reconnect_m365", "Verbindung eines Microsoft 365 mit einem neuen Geheimnis erneuern", "M365ByHand").Needs(P.M365Connect).Require("directory", "app", "secret").M365Secret(),
        AtTenant("PUT", "/m365/{tenant}", "update_m365", "Microsoft 365 umbenennen oder ändern, wie oft Bastion es liest", "M365Edit").Needs(P.M365Connect).About("hours", "Alle so viele Stunden neu lesen: 1, 3, 6, 12 oder 24."),
        AtTenant("POST", "/m365/{tenant}/read", "read_m365", "Microsoft 365 jetzt neu lesen", "M365Read").Needs(P.M365Read),
        AtTenant("DELETE", "/m365/{tenant}", "disconnect_m365", "Microsoft 365 trennen, alles Gelesene und seine Checks verschwinden", "M365Disconnect").Needs(P.M365Disconnect).Risky()
            .Hint("Beim Kunden ändert sich nichts. Seine App „Bastion RMM“ oder „Bastion RMM (nur lesen)“ muss dort jemand von Hand löschen."),

        // Nachsehen
        Page("GET", "/m365/{id}/changes", "m365_changes", TagM365, "Was Bastion in einem Microsoft 365 zuletzt geändert hat, mit jedem Schritt", M365Page, "Runs").Needs(P.M365View),
        Page("GET", "/m365/{id}/changes/{run}", "m365_change", TagM365, "Wie weit eine Änderung in einem Microsoft 365 ist", M365Page, "Run").Needs(P.M365View),
        Page("GET", "/m365/{id}/choices", "m365_choices", TagM365, "Lizenzen, Gruppen, Domains und Vorlagen, die sich in einem Microsoft 365 zuweisen lassen", M365Page, "Choices").Needs(P.M365View),
        Page("GET", "/m365/{id}/users/{user}", "m365_user", TagM365, "Lizenzen, Gruppen und Admin-Rollen eines Benutzers, live bei Microsoft gelesen", M365Page, "Person").Needs(P.M365View).About("user", "Id des Benutzers aus m365_area users."),
        Page("GET", "/m365/{id}/mailbox", "m365_mailbox", TagM365, "Abwesenheit, Weiterleitung und Zugriffe eines Postfachs, live bei Microsoft gelesen", M365Page, "Mailbox").Needs(P.M365View).Mailbox().Hint("Keine E-Mails, nur die Einstellungen."),

        // Benutzer
        InTenant("POST", "/users", "create_m365_user", "Benutzer in einem Microsoft 365 anlegen, mit Lizenzen und Gruppen", "UserCreate", P.M365Users).Require("name", "upn", "password").About("upn", "Anmeldename, zum Beispiel max.muster@firma.example.").About("password", "Kennwort zum Start. Bastion speichert es nicht.")
            .About("must", "true = bei der ersten Anmeldung ändern.").About("location", "Land mit zwei Buchstaben, Vorgabe DE.").About("skus", "Ids der Lizenzen aus m365_choices, mit Komma getrennt.").About("groups", "Ids der Gruppen aus m365_choices, mit Komma getrennt."),
        InTenant("PUT", "/users/blocked", "block_m365_users", "Benutzer eines Microsoft 365 sperren oder entsperren", "UserBlock", P.M365Users).Users().Risky().About("block", "true = sperren und überall abmelden, false = entsperren.")
            .About("directory", "true = Konten aus dem Active Directory auch dort sperren oder entsperren.").Hint("Ohne directory gilt das bei Konten aus dem Active Directory nur bis zum nächsten Abgleich."),
        InTenant("POST", "/users/sign-out", "sign_out_m365_users", "Benutzer eines Microsoft 365 überall abmelden", "UserSignOut", P.M365Users).Users().Risky(),
        InTenant("PUT", "/users/{user}/password", "reset_m365_password", "Kennwort eines Benutzers in einem Microsoft 365 zurücksetzen", "UserPassword", P.M365Passwords).Require("password").Risky().About("password", "Neues Kennwort. Bastion speichert es nicht.").About("must", "true = bei der nächsten Anmeldung ändern.")
            .Hint("Bei Konten aus dem Active Directory ändert Bastion es dort, wenn auf dem Domänencontroller ein Agent läuft."),
        InTenant("DELETE", "/users/mfa", "reset_m365_mfa", "Mehrfaktor von Benutzern eines Microsoft 365 zurücksetzen", "UserMfa", P.M365Passwords).Users().Risky().Hint("Sicherheitsschlüssel und Windows Hello bleiben."),
        InTenant("PUT", "/users/licenses", "set_m365_licenses", "Lizenzen zuweisen oder entziehen", "UserLicenses", P.M365Licenses).Users().Risky().About("add", "Ids der Lizenzen, die dazukommen, mit Komma getrennt.").About("remove", "Ids der Lizenzen, die wegfallen, mit Komma getrennt.").About("location", "Land für Konten ohne Land, Vorgabe DE.")
            .Hint("Ohne Lizenz löscht Microsoft ein eigenes Postfach nach 30 Tagen."),
        InTenant("PUT", "/users/groups", "set_m365_groups", "Benutzer in Gruppen aufnehmen oder herausnehmen", "UserGroups", P.M365Licenses).Users().Risky().About("add", "Ids der Gruppen, in die sie kommen, mit Komma getrennt.").About("remove", "Ids der Gruppen, aus denen sie gehen, mit Komma getrennt."),
        InTenant("POST", "/users/{user}/leave", "offboard_m365_user", "Mitarbeiter geht: sperren, abmelden, Postfach übergeben und Lizenzen freigeben", "UserLeave", P.M365Users).Risky().About("block", "true = Anmeldung sperren.").About("signOut", "true = überall abmelden.").About("shared", "true = Postfach in ein freigegebenes umwandeln.")
            .About("forward", "Neue E-Mails an diese Adresse weiterleiten.").About("keep", "true = beim Weiterleiten eine Kopie behalten.").About("access", "Id des Benutzers, der Zugriff auf das Postfach bekommt.").About("reply", "Text der Abwesenheit.").About("groups", "true = aus allen Gruppen nehmen.").About("licenses", "true = Lizenzen freigeben.").About("directory", "true = Konto im Active Directory deaktivieren und sein Kennwort durch ein zufälliges ersetzen.").About("directoryGroups", "true = es dort auch aus allen Gruppen nehmen."),

        // Sicherheit
        Page("GET", "/m365/{id}/users/{user}/links", "m365_user_links", TagM365, "Was in Bastion zu einem Benutzer gehört: sein Konto im Active Directory und seine Geräte", M365Page, "Links").Needs(P.M365View).About("user", "Id des Benutzers aus m365_area users."),
        Page("GET", "/m365/{id}/users/{user}/inspection", "inspect_m365_user", TagM365, "Konto gehackt? Regeln, Weiterleitung, Anmeldungen, Mehrfaktor und Apps eines Benutzers, live bei Microsoft gelesen", M365Page, "Hacked").Needs(P.M365View).About("user", "Id des Benutzers aus m365_area users."),
        InTenant("POST", "/users/{user}/secure", "secure_m365_user", "Gehacktes Konto sichern: sperren, abmelden, neues Kennwort, Regeln und Weiterleitung aus", "UserHacked", P.M365Users).Risky().About("block", "true = Anmeldung sperren.").About("signOut", "true = überall abmelden.").About("password", "Neues Kennwort, leer = bleibt. Bastion speichert es nicht.")
            .About("must", "true = bei der nächsten Anmeldung ändern.").About("mfa", "true = Mehrfaktor zurücksetzen.").About("rules", "Ids der Regeln aus inspect_m365_user, die ausgehen, mit Komma getrennt.").About("forward", "true = Weiterleitung am Postfach beenden.").About("directory", "true = auch im Active Directory sperren, wenn das Konto von dort kommt."),
        InTenant("DELETE", "/users", "delete_m365_users", "Gäste und gesperrte Benutzer ohne Postfach löschen", "UserDelete", P.M365Delete).Users().Risky().Hint("Microsoft stellt sie 30 Tage lang wieder her, im Entra Admin Center unter „Gelöschte Benutzer“."),
        InTenant("PUT", "/mailbox/rules", "change_m365_rules", "Regeln im Posteingang ausschalten oder löschen", "MailRule", P.M365Mailboxes).Require("rules").Risky().About("rules", "Aus m365_area mailboxes: user und id der Regel mit Doppelpunkt, mehrere mit Komma getrennt.").About("delete", "true = löschen, false = nur ausschalten."),
        Page("GET", "/m365/{id}/target", "m365_target", TagM365, "Sollzustand eines Microsoft 365: was abweicht und wo man es einstellt", M365Page, "Target").Needs(P.M365View),
        Page("PUT", "/m365/{id}/target", "set_m365_target", TagM365, "Festlegen, welche Punkte des Sollzustands für ein Microsoft 365 zählen", M365Page, "TargetSave").Needs(P.M365Protect).About("off", "Kennungen der Punkte aus m365_target, die nicht zählen, mit Komma getrennt. Leerer Text = alle zählen.").About("min", "So viele globale Administratoren mindestens.").About("max", "So viele höchstens."),
        Page("PUT", "/m365/{id}/emergency", "set_m365_emergency_admin", TagM365, "Konto als Notfall-Admin markieren, Bastion meldet dann jede Anmeldung damit", M365Page, "Emergency").Needs(P.M365Protect).Require("user").About("user", "Id des Kontos aus m365_area users.").About("on", "true = markieren, false = nicht mehr."),
        Page("PUT", "/m365/{id}/backup", "set_m365_backup_note", TagM365, "Eintragen, womit die Postfächer gesichert werden", M365Page, "BackupNote").Needs(P.M365Protect).About("note", "Freier Text, leer = Bastion sieht selbst nach."),

        // Nachverfolgung
        Page("GET", "/m365/{id}/trace", "trace_m365_mail", TagM365, "E-Mail nicht angekommen? Zeigt, was Microsoft mit E-Mails eines Absenders oder Empfängers gemacht hat", M365Page, "Trace").Needs(P.M365Trace).About("sender", "Adresse des Absenders.").About("recipient", "Adresse des Empfängers. Eine der beiden Adressen muss da sein.").About("from", "Ab wann, Vorgabe vor zwei Tagen. Höchstens 90 Tage zurück und 10 Tage auf einmal.").About("until", "Bis wann, Vorgabe jetzt."),
        Page("GET", "/m365/{id}/trace/{message}", "trace_m365_mail_steps", TagM365, "Der Weg einer E-Mail Schritt für Schritt, mit dem Grund, wenn sie nicht ankam", M365Page, "TraceSteps").Needs(P.M365Trace).Require("recipient").About("message", "Id aus trace_m365_mail.").About("recipient", "Adresse des Empfängers."),

        // Postfächer
        InTenant("PUT", "/mailbox/reply", "set_m365_auto_reply", "Abwesenheit eines Postfachs ein- oder ausschalten", "MailReply", P.M365Mailboxes).Mailbox().OneOf("audience", "all", "contactsOnly", "none").About("inside", "Text für die eigene Firma.").About("outside", "Text für alle anderen, leer = derselbe.").About("audience", "Wer außerhalb eine Antwort bekommt."),
        InTenant("PUT", "/mailbox/forward", "set_m365_forwarding", "Weiterleitung eines Postfachs setzen oder beenden", "MailForward", P.M365Mailboxes).Mailbox().Risky().About("to", "Dorthin gehen neue E-Mails, leer = keine Weiterleitung mehr.").About("keep", "true = eine Kopie bleibt im Postfach."),
        InTenant("PUT", "/mailbox/access", "set_m365_mailbox_access", "Zugriff auf ein Postfach geben oder nehmen", "MailAccess", P.M365Mailboxes).Mailbox().Require("who").Risky().About("who", "Anmeldename dessen, der den Zugriff bekommt oder verliert.").About("full", "true = öffnen dürfen, false = nicht mehr, leer = so lassen.")
            .About("send", "true = in seinem Namen senden dürfen, false = nicht mehr, leer = so lassen.").About("map", "true = das Postfach erscheint von selbst in Outlook."),
        InTenant("PUT", "/mailbox/type", "set_m365_mailbox_type", "Postfach in ein freigegebenes oder wieder in ein eigenes umwandeln", "MailType", P.M365Mailboxes).Mailbox().Risky().About("shared", "true = freigegeben, false = eigenes."),

        // Geräte
        InTenant("POST", "/devices/actions", "m365_device_action", "Geräte über Intune abgleichen, sperren oder zurücksetzen", "Device", P.M365Devices).Require("devices", "action").Risky().About("devices", "Feld intune der Geräte aus m365_area devices, mit Komma getrennt.").OneOf("action", "sync", "lock", "retire", "wipe")
            .About("action", "sync = abgleichen, lock = Bildschirm sperren, retire = Firmendaten entfernen, wipe = auf Werkseinstellungen, alle Daten weg."),

        // Vorlagen
        Page("POST", "/m365/{id}/templates", "create_m365_template", TagM365, "Vorlage für neue Mitarbeiter anlegen", M365Page, "TemplateSave").Needs(P.M365Templates).Hide("template").Template(),
        Page("PUT", "/m365/{id}/templates/{template}", "update_m365_template", TagM365, "Vorlage für neue Mitarbeiter ändern", M365Page, "TemplateSave").Needs(P.M365Templates).Template().Hint("Nicht genannte Angaben werden leer."),
        Page("DELETE", "/m365/{id}/templates/{template}", "delete_m365_template", TagM365, "Vorlage für neue Mitarbeiter löschen", M365Page, "TemplateDelete").Needs(P.M365Templates).Risky(),
        .. ChecksOf("m365", M365Page, "m365_", "Microsoft-365-Tenant", packages: false),
    ];

    private static Operation Template(this Operation o) => o.Require("name").About("skus", "Ids der Lizenzen aus m365_choices, mit Komma getrennt.").About("groups", "Ids der Gruppen aus m365_choices, mit Komma getrennt.").About("location", "Land mit zwei Buchstaben, Vorgabe DE.");
    private static Operation M365Secret(this Operation o) => o.About("directory", "Verzeichnis-ID (Mandant) des Kunden.").About("app", "Anwendungs-ID (Client) der App.").About("secret", "Wert des Geheimnisses. Bastion speichert ihn verschlüsselt und gibt ihn nie heraus.")
        .About("until", "Bis wann das Geheimnis gilt, zum Beispiel 2027-12-31.").About("exchange", "true = auch Weiterleitungen aus Exchange lesen. Dafür braucht die App die Rolle „Globaler Leser“.").About("manage", "true = Bastion darf dort auch ändern. Dafür braucht die App die Rechte zum Schreiben.").About("keys", "true = BitLocker-Schlüssel aus Entra am Gerät zeigen. Über die API gibt Bastion sie nie heraus.");
}
