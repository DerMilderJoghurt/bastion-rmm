namespace Bastion.Server.Api;

/// <summary>Etwas, das nur in der Oberfläche geht.</summary>
/// <param name="Title">Worum es geht, auf Deutsch. Steht mit <paramref name="Reason"/> unter „Einstellungen → API &amp; MCP“.</param>
/// <param name="Handlers">Handler der Seiten als „/Seite POST Name“; „*“ am Ende steht für alles, was so anfängt.</param>
public sealed record LeftOut(string Title, string Reason, params string[] Handlers);

/// <summary>Was die Oberfläche kann und die API nicht, mit dem Grund dazu. Ein Test meldet Handler, die weder hier noch in <see cref="Operations"/> stehen.</summary>
public static class ApiLeftOut
{
    /// <summary>Geht über die API gar nicht.</summary>
    public static readonly IReadOnlyList<LeftOut> Closed =
    [
        new("Kennwörter und Schlüssel ansehen", "BitLocker-Schlüssel, Admin- und RustDesk-Kennwörter, verdeckte eigene Felder und API-Keys gibt die API nie heraus, auch keinem Key mit allen Rechten. Setzen, wechseln und löschen geht.",
            "/Devices/Details POST BitLockerKey", "/Infrastructure/BitLockerArchive POST Key", "/Infrastructure/PasswordArchive POST Key", "/Infrastructure/Index POST PasswordShow", "/Infrastructure/Index POST PasswordHold", "/Infrastructure/Index POST PasswordOpen",
            "/Infrastructure/Index POST RustDeskPassword", "/Settings/FieldValue POST Reveal", "/Settings/Api POST Reveal", "/Settings/Api POST Passkey*", "/Devices/OpnSense POST Keys", "/MikroTik/Index POST Commands"),
        new("Admin-Konto bei Bedarf freischalten", "Beim Freischalten zeigt Bastion das Kennwort. Das bleibt der Oberfläche vorbehalten."),
        new("Sicherungen von OPNsense und MikroTik herunterladen", "In den Dateien stehen Kennwörter und VPN-Schlüssel. Sichern, auflisten und löschen geht.",
            "/Devices/Details GET ConfigBackupFile", "/NetDevices/MikroTik POST BackupFile"),
        new("Sicherung von Bastion herunterladen, hochladen und einspielen", "Sie enthält die ganze Datenbank mit allen Schlüsseln, und das Einspielen ersetzt alles, auch die API-Keys. Sichern, auflisten und löschen geht."),
        new("Fernwartung und RustDesk-Verbindung", "Dafür braucht es einen Menschen am Bildschirm.", "/Devices/Remote GET", "/Devices/Details POST Remote", "/Devices/Details POST RustDesk"),
        new("Terminal, Konsole und Hintergrundmodus", "Sie laufen über eine offene Verbindung zum Gerät, nicht über einzelne Aufrufe. Skripte auf Geräten gehen über KI-Befehle.",
            "/Devices/Shell*", "/Devices/Console*", "/Devices/Background*"),
        new("KI-Befehle freigeben", "Was die KI auf Geräten ausführen darf, legt ein Mensch auf der Seite „KI-Befehle“ fest. Anlegen, ändern und löschen geht, danach ist die KI-Freigabe aus.", "/AiCommands/Index POST Release"),
        new("Eigene Pakete freigeben", "Was Bastion mit vollen Rechten auf den Geräten verteilt, gibt ein Mensch auf der Seite „Eigene Pakete“ frei. Anlegen, ändern, testen und löschen geht.", "/Patching/Packages POST OwnRelease"),
        new("KI-Befehle, die etwas ändern, und eigene Skripte über die REST-API", "Dort kann niemand zustimmen. Über den MCP-Server darf die KI ein eigenes Skript vorschlagen, es läuft nach dem Ja des Benutzers oder, wenn du Änderungen ohne Plan erlaubt hast, sofort. Freigegebene KI-Befehle mit „Nur lesen“ gehen auch über die REST-API."),
        new("Dateibrowser", "Er läuft über eine offene Verbindung zum Gerät. Ordner auflisten geht.", "/Devices/Files*", "/Devices/Details POST Files", "/Devices/Remote POST FilesSession"),
        new("SSH, RDP, VPN und Webseiten im Netz des Geräts", "Sie öffnen einen Tunnel zu deinem PC oder Browser.", "/Devices/Tunnel*", "/Devices/Details POST Connect"),
        new("Mein Konto", "Profil, Passwort, 2FA, Passkeys und die eigenen Computer gehören einer Person, ein API-Key hat kein Konto. Ob ein Computer dazukommt, bestätigt immer jemand an diesem Computer. Andere Benutzer lassen sich verwalten.", "/Account/Index*"),
        new("Eigene Ansichten", "Favoriten, Filtervorlagen, Spalten, die Kacheln im Cockpit und die eigene Zeiterfassung gehören ebenfalls einer Person.", "/Favorites*", "/Cockpit POST AlarmFilter"),
        new("Anmeldung und Ersteinrichtung", "Sie laufen ab, bevor es einen API-Key gibt.", "/Login*", "/LoginTwoFactor*", "/Setup*"),
        new("KI-Programme verbinden", "Dem Zugriff muss ein Mensch in Bastion zustimmen, und nur dort lässt sich ändern, welche Programme fragen und was sie ohne Plan ändern dürfen. Auflisten, umbenennen und trennen geht.", "/McpConsent*", "/Settings/Api POST Programs", "/Settings/Api POST Direct"),
        new("Chat live mitlesen", "„Schreibt gerade“ und neue Nachrichten in Echtzeit gibt es nur im Browser. Lesen, schreiben und Dateien schicken geht."),
    ];

    /// <summary>Hilfen der Oberfläche, etwa Vorschläge und Auswahllisten. Ihren Inhalt liefert die API an anderer Stelle.</summary>
    public static readonly string[] Helpers =
    [
        "/AiCommands/Index GET Device", "/Alarms GET*", "/ApiDocs GET", "/Assignments/Edit GET Export", "/Assignments/Edit GET Suggest", "/Assignments/Edit POST Action*", "/Audit/Index GET Values", "/Backups GET", "/Certificates GET", "/Audit/Times GET Values", "/CheckPackages/Edit GET Suggest", "/Cockpit GET*", "/Customers/Index GET",
        "/Demo GET", "/Devices/Autostart GET", "/Devices/Details GET", "/Devices/Details GET AdPick", "/Devices/Details GET AdFree", "/Devices/Details GET AdMove", "/Devices/Details GET AdWait", "/Devices/Events GET", "/Devices/Log GET*", "/Devices/Network GET", "/Devices/OpnSense GET", "/Devices/Registry GET", "/Index GET*", "/Infrastructure/Groups GET", "/Infrastructure/Index GET*",
        "/Defender GET", "/Infrastructure/Index POST Groups", "/Infrastructure/Index POST Values", "/Infrastructure/Search GET", "/Install*", "/Jobs/Index GET", "/Maintenances/Index GET", "/Maintenances/Index GET Options", "/Map GET", "/MikroTik/Index GET", "/NetDevices/Details GET", "/NetDevices/Form GET", "/NetDevices/MikroTik GET", "/NetDevices/Vmware GET", "/OpnSense/Index GET", "/Patching/Index GET", "/Patching/Packages GET", "/Patching/Packages GET Values", "/Patching/Packages GET Choices", "/Patching/Packages GET OwnMissing", "/Patching/Packages GET OwnReach", "/Security GET*",
        "/Security POST Folders", "/Settings/Api GET", "/Settings/Api POST Create", "/Settings/Api POST Update", "/Settings/Api POST Revoke", "/Settings/Api POST Delete", "/Settings/Api POST Disconnect", "/Settings/Api POST Rename", "/Settings/Branding GET Colors",
        "/Settings/Checks GET", "/Settings/Extensions POST CheckFile", "/Settings/FieldValue GET", "/Settings/Fields GET*", "/Settings/Fields POST Reach", "/Settings/Index GET", "/Settings/Inventory GET", "/Settings/Jobs GET Preview", "/Settings/Maintenance POST StoreTry", "/Settings/MaintenanceLog GET", "/Settings/PackageStorage GET", "/Settings/PackageStorage POST Try", "/Settings/Roles POST News", "/Settings/Sensors GET*", "/Settings/Tags GET*", "/Settings/Vulnerabilities GET", "/Settings/Vulnerabilities GET Feeds", "/Sites/Details GET",
        "/Sites/Outages GET Export", "/SoftwareTakeover GET", "/Start GET", "/Topology GET", "/Users/Index*",
    ];

    public static bool Knows(string handler) => Closed.SelectMany(c => c.Handlers).Concat(Helpers).Any(p => p.EndsWith('*') ? handler.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase) : handler.Equals(p, StringComparison.OrdinalIgnoreCase));
}
