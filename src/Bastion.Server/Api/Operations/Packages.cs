using System.Text.Json.Nodes;
using Bastion.Server.OwnPackages;
using Bastion.Server.Packages;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagSoftwarePackages = "Programmpakete";
    private const string PackageSources = "winget, brew, apt, dnf, flatpak (Flathub), snap, own für eigene Pakete oder die Kennung einer weiteren Paketquelle.";
    private const string PackageIdHelp = "Kennung aus search_packages („id“), zum Beispiel winget:Mozilla.Firefox, „package“ aus list_own_packages oder „package“ aus list_software_sets.";
    private const string SetItemsHelp = "JSON-Liste, die alle Programme ersetzt, auch aus verschiedenen Quellen: [{\"id\":\"winget:Mozilla.Firefox\",\"name\":\"Mozilla Firefox\"},{\"id\":\"cask:firefox\",\"name\":\"Firefox\"}].";

    private static Operation Pack(string method, string path, string id, string summary, string handler)
        => Page(method, "/packages" + path, id, TagSoftwarePackages, summary, "/Patching/Packages", handler).Needs(method == "GET" ? P.UpdatesView : P.Any.PatchingManage);

    private static Operation PackConfig(Operation op) => op.About("source", PackageSources).About("assignments", "Ids der Zuweisungen aus list_package_configs („targets“), mit Komma getrennt. „none“ entfernt alle.")
        .About("auto", "true = Bastion verteilt nach dem Zeitplan.").About("kiosk", "true = Benutzer installieren die Pakete selbst im Agent-Fenster.").About("kioskRemove", "Nur mit „kiosk“: Benutzer dürfen die Pakete dort auch deinstallieren.")
        .OneOf("runAs", PackageRules.System, PackageRules.User).About("runAs", "system = Dienstkonto, user = angemeldeter Benutzer mit erhöhten Rechten (nur Windows).")
        .OneOf("what", [.. PackageRules.Kinds.Select(k => k.Key)]).About("what", "keep = installieren und aktuell halten, update = nur aktualisieren, wo es schon installiert ist, all = alles aktualisieren, was über diese Quelle geht. „all“ geht nicht zusammen mit dem Kiosk.")
        .About("packages", "JSON-Liste, die alle Pakete ersetzt: [{\"id\":\"winget:Mozilla.Firefox\",\"name\":\"Mozilla Firefox\",\"version\":\"\",\"parameters\":\"\",\"installedAs\":\"\"}]. Ohne „version“ gilt die neueste. „parameters“ braucht das Recht für die Remote-Shell. "
            + "„installedAs“ ist der Name in der Programmliste, wenn er vom Paketnamen abweicht, Sterne stehen für beliebigen Text. Ein Softwarepaket steht mit „package“ aus list_software_sets als „id“ in der Liste.")
        .About("tags", "Tags zum Ordnen und Suchen, mit Komma getrennt. „none“ entfernt alle.")
        .OneOf("schedule", "timed", "every", "once", "none").About("schedule", "timed = zu den Uhrzeiten in „times“, every = in dem Abstand aus „every“, once = einmal zum Zeitpunkt in „once“, none = nur beim Systemstart.")
        .About("times", "Bis zu zwölf Uhrzeiten in der Ortszeit des Geräts, mit Komma getrennt, zum Beispiel 09:00,12:30,16:00.").About("every", "Nur mit „every“: Abstand in Minuten, 15 bis 44640. 60 = jede Stunde.")
        .About("fromBoot", "Nur mit „every“: true zählt den Abstand ab dem Start des Geräts, false nimmt feste Zeiten ab Mitternacht.").About("once", "Nur mit „once“: Zeitpunkt in der Ortszeit des Geräts, zum Beispiel 2027-01-10T22:00.")
        .OneOf("missed", [.. Patching.Timetable.MissedChoices]).About("missed", "Wenn das Gerät zum Termin aus war: skip = nicht nachholen, day = später am selben Tag, next = sobald es wieder da ist.")
        .About("atBoot", "true = läuft zusätzlich kurz nach jedem Systemstart.").OneOf("repeat", "daily", "weekly", "monthly")
        .About("days", "Wochentage als Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64. Monatlich mit „week“ genau einer.")
        .About("day", "Nur monatlich ohne „week“: Tag im Monat, 1 bis 28.").About("week", "Nur monatlich: der wievielte Wochentag aus „days“, 1 bis 4, 5 = der letzte. 0 = am Tag aus „day“.");

    private static IEnumerable<Operation> ForPackages() =>
    [
        Pack("GET", "/{source}/catalog", "search_packages", "Pakete einer Quelle suchen: WinGet, Homebrew, APT, DNF, Flathub, Snap oder eine weitere Paketquelle", "Catalog").Needs(P.UpdatesViewCatalog).About("source", "winget, brew, apt, dnf oder die Kennung einer weiteren Paketquelle.").About("q", "Jedes Wort muss vorkommen. Leer = alle Pakete.")
            .OneOf("within", "all", "name", "id", "moniker", "publisher", "tag", "command", "description", "origin").About("within", "Worin gesucht wird. Vorgabe all.").OneOf("stand", "installed", "missing", "update").About("stand", "Bezogen auf die Geräte in „devices“.")
            .About("devices", "Ids von Geräten, mit Komma getrennt. Dann steht je Paket dabei, wo es installiert ist.").About("config", "Id einer Konfiguration, none = in keiner.").OneOf("exception", "with", "without"),
        Pack("GET", "/versions", "list_package_versions", "Alle Versionen eines Pakets, die neueste zuerst", "Versions").Needs(P.UpdatesViewCatalog).Require("package").About("package", PackageIdHelp),
        Pack("GET", "/{source}/devices", "list_package_devices", "Geräte, auf denen sich Pakete einer Quelle installieren lassen", "Devices").Needs(P.Any.UpdatesView).About("source", PackageSources),
        Pack("POST", "/install", "install_package", "Ein Paket sofort auf Geräten installieren. Offline-Geräte kommen dran, sobald sie wieder da sind.", "Install").Needs(P.SoftwareInstallNew).Require("package", "devices").About("package", PackageIdHelp)
            .About("devices", "Ids der Geräte aus list_package_devices, mit Komma getrennt.").About("version", "Leer = die neueste.").OneOf("runAs", PackageRules.System, PackageRules.User).Risky(),
        Pack("POST", "/{source}/catalog/refresh", "refresh_package_catalog", "Den Katalog einer Paketquelle neu holen", "Refresh").Needs(P.PatchingManageRefresh).About("source", PackageSources),
        Page("GET", "/settings/package-catalogs", "list_package_catalogs", TagSoftwarePackages, "Paketkataloge mit Abstand, Zahl der Pakete, letztem und nächstem Abruf", "/Settings/PackageCatalogs").Needs(P.SettingsCatalogsView)
            .Show<Pages.Settings.PackageCatalogsModel>(m => m.Rows.Select(r => new { source = r.Key, name = r.Label, hours = r.Hours, packages = r.Count, repositories = r.Repositories, devices = r.Devices, loadedUtc = r.Checked, nextUtc = r.Next, state = r.State, hint = r.Hint, busy = r.Busy })).Hint("„hours“ 0 = nur von Hand."),
        Page("PUT", "/settings/package-catalogs", "set_package_catalogs", TagSoftwarePackages, "Wie oft Bastion die Paketkataloge neu holt", "/Settings/PackageCatalogs", "Plan").Needs(P.SettingsCatalogs).Merge()
            .About("winget", "Abstand in Stunden, 1 bis 720. 0 = nur von Hand.").About("brew", "Abstand in Stunden, 1 bis 720. 0 = nur von Hand.").About("apt", "Abstand in Stunden, 1 bis 720. 0 = nur von Hand.").About("dnf", "Abstand in Stunden, 1 bis 720. 0 = nur von Hand.").Hint("Was fehlt, bleibt wie gespeichert."),
        Page("POST", "/settings/package-catalogs/load", "load_package_catalogs", TagSoftwarePackages, "Paketkataloge jetzt neu holen, ohne auf den nächsten Abruf zu warten", "/Settings/PackageCatalogs", "Load").Needs(P.SettingsCatalogsLoad).OneOf("source", [.. CatalogPlan.Sources]).About("source", "Leer = alle, für die es Geräte gibt."),
        Pack("POST", "/{source}/devices/refresh", "refresh_package_devices", "Geräte jetzt fragen, welche Pakete installiert sind. Die Antwort ersetzt den gespeicherten Stand.", "Live").Needs(P.Any.UpdatesView).About("source", PackageSources).Require("devices").About("devices", "Ids der Geräte aus list_package_devices, mit Komma getrennt. Offline-Geräte behalten den letzten Stand."),
        Pack("GET", "/{source}/configs", "list_package_configs", "Konfigurationen für Programmpakete mit Paketen, Zeitplan, Kiosk und Zuweisungen", "Configs").Needs(P.UpdatesViewCatalog).About("source", PackageSources),
        PackConfig(Pack("POST", "/configs", "create_package_config", "Konfiguration für Programmpakete anlegen", "SaveConfig").Needs(P.PatchingManageConfigs)).Hide("config").Require("source", "name"),
        PackConfig(Pack("PUT", "/configs/{config}", "update_package_config", "Konfiguration für Programmpakete ändern", "SaveConfig").Needs(P.PatchingManageConfigs)).Hide("source").Hint("Was fehlt, bleibt wie gespeichert."),
        Pack("PUT", "/configs/{config}/enabled", "toggle_package_config", "Konfiguration für Programmpakete ein- oder ausschalten", "ToggleConfig").Needs(P.PatchingManageConfigs),
        Pack("DELETE", "/configs/{config}", "delete_package_config", "Konfiguration für Programmpakete löschen. Installierte Programme bleiben.", "DeleteConfig").Needs(P.PatchingManageConfigs).Risky(),
        Page("GET", "/software-sets", "list_software_sets", TagSoftwarePackages, "Softwarepakete: mehrere Programme unter einem Namen, mit den Stellen, an denen sie benutzt werden", "/Patching/Sets", "List").Needs(P.UpdatesViewCatalog),
        Page("POST", "/software-sets", "create_software_set", TagSoftwarePackages, "Softwarepaket anlegen", "/Patching/Sets", "Save").Needs(P.PatchingManageConfigs).Hide("set").Require("name", "items").About("items", SetItemsHelp),
        Page("PUT", "/software-sets/{set}", "update_software_set", TagSoftwarePackages, "Softwarepaket ändern. Die Änderung gilt überall, wo es benutzt wird. Ein herausgenommenes Programm wird nicht deinstalliert.", "/Patching/Sets", "Save").Needs(P.PatchingManageConfigs).About("items", SetItemsHelp).Hint("Was fehlt, bleibt wie gespeichert."),
        Page("DELETE", "/software-sets/{set}", "delete_software_set", TagSoftwarePackages, "Softwarepaket löschen. Das geht erst, wenn es nirgends mehr benutzt wird.", "/Patching/Sets", "Delete").Needs(P.PatchingManageConfigs).Risky(),
        Pack("GET", "/{source}/exceptions", "list_package_exceptions", "Pakete, die Bastion nicht installiert und nicht aktualisiert", "Exceptions").Needs(P.UpdatesViewCatalog).About("source", PackageSources),
        Pack("POST", "/exceptions", "create_package_exceptions", "Pakete von Installation und Aktualisierung ausnehmen", "SaveException").Needs(P.PatchingManageExceptions).Hide("exception").Require("items", "scope")
            .About("items", "JSON-Liste, je Paket entsteht eine Ausnahme: [{\"id\":\"winget:Mozilla.Firefox\",\"name\":\"Mozilla Firefox\"}].").OneOf("scope", "global", "customer", "assignment").About("target", "Id des Kunden oder der Zuweisung, bei „global“ leer."),
        Pack("PUT", "/exceptions/{exception}", "update_package_exception", "Grund oder Geltungsbereich einer Ausnahme ändern", "SaveException").Needs(P.PatchingManageExceptions).Hide("items").OneOf("scope", "global", "customer", "assignment").About("target", "Id des Kunden oder der Zuweisung, bei „global“ leer.").Hint("Was fehlt, bleibt wie gespeichert."),
        Pack("DELETE", "/exceptions/{exception}", "delete_package_exception", "Ausnahme löschen, danach gelten wieder die Konfigurationen", "DeleteException").Needs(P.PatchingManageExceptions).Risky(),
        Pack("GET", "/{source}/reported", "list_reported_packages", "Pakete, für die Geräte gerade ein Update melden", "Reported").Needs(P.UpdatesViewCatalog).About("source", PackageSources),
        Pack("GET", "/{source}/history", "list_package_history", "Was Bastion an Programmpaketen installiert, aktualisiert, deinstalliert oder übersprungen hat, mit Ursache und Fehlercode", "History").Needs(P.UpdatesView).About("source", PackageSources),
        Pack("POST", "/jobs/{job}/again", "retry_package_job", "Einen gescheiterten Auftrag sofort noch einmal versuchen", "Again").Needs(P.SoftwareInstallRepair).Risky(),
        Pack("DELETE", "/jobs/{job}", "cancel_package_job", "Einen Auftrag absagen, der noch nicht am Gerät ist", "Cancel").Needs(P.SoftwareInstallNew),
        Pack("GET", "/{source}/export", "export_package_history", "History der Programmpakete als CSV-Datei", "Export").Needs(P.UpdatesView).About("source", PackageSources).File(),
    ];

    // ---------- Eigene Pakete (ab 0.101.0) ----------

    private const string TagOwnPackages = "Eigene Pakete";
    private const string PackageUploadHelp = "Kennung aus start_package_upload, erst wenn die Datei ganz da ist.";

    private static Operation Own(string method, string path, string id, string summary, string handler)
        => Page(method, "/own-packages" + path, id, TagOwnPackages, summary, "/Patching/Packages", handler).Needs(method == "GET" ? P.UpdatesView : P.Any.PackagesManage);

    private static Operation OwnForm(Operation op) => op.About("upload", PackageUploadHelp).OneOf("kind", [.. InstallerKinds.All.Select(k => k.Key)]).About("kind", "Leer = wie erkannt. exe = unbekannt, dann nach den Schaltern des Herstellers fragen.")
        .About("extras", "Bis zu 20 Zusatzdateien, mit Komma getrennt: Kennung eines Uploads oder „sha“ einer Datei, die schon dabei ist. „none“ = keine.")
        .About("install", "Parameter für die Installation. {{Paketordner}} steht für den Ordner am Gerät, {{technischer_name}} für ein eigenes Feld (Gerät vor Standort vor Kunde).")
        .About("uninstall", "Parameter für die Deinstallation, leer = die üblichen für den Installer-Typ.").About("installedAs", "Name in der Programmliste, wenn er vom Paketnamen abweicht, Sterne stehen für beliebigen Text.")
        .About("customer", "Id des Kunden, wenn nur er das Paket bekommen darf. Leer = für alle.").About("store", "Speicherort für neue Dateien aus list_package_stores, leer = der Standard.").About("timeout", "Zeitgrenze in Minuten.")
        .About("okCodes", "Weitere Exit-Codes für „erfolgreich“, mit Komma getrennt.").About("rebootCodes", "Weitere Exit-Codes für „Neustart nötig“, mit Komma getrennt.").About("unlisted", "true = das Programm hinterlässt keinen Eintrag in der Programmliste.");

    /// <summary>Was bei einem Paket gespeichert ist. Eine neue Version übernimmt die Angaben der neuesten.</summary>
    private static JsonObject? OwnStand(JsonNode now, JsonObject args)
    {
        if (now["versions"] is not JsonArray all) return null;
        var wanted = args["versionId"]?.ToString();
        if ((wanted is null ? all.FirstOrDefault() : all.FirstOrDefault(v => wanted.Equals(v?["id"]?.ToString(), StringComparison.OrdinalIgnoreCase))) is not { } version) return null;
        JsonObject stand = new() { ["customer"] = now["customerId"]?.DeepClone(), ["timeout"] = version["timeout"]?.DeepClone() };
        foreach (var name in new[] { "name", "description", "installedAs", "unlisted" }) stand[name] = now[name]?.DeepClone();
        foreach (var name in new[] { "install", "uninstall", "okCodes", "rebootCodes" }) stand[name] = version[name]?.DeepClone();
        if (wanted is not null) foreach (var name in new[] { "version", "kind" }) stand[name] = version[name]?.DeepClone();
        return stand;
    }

    private static IEnumerable<Operation> ForOwnPackages() =>
    [
        Own("GET", "", "list_own_packages", "Eigene Pakete mit neuester Version, Installer-Typ, Größe und Stand der Freigabe", "OwnList").Needs(P.UpdatesViewOwn),
        Own("GET", "/{package}", "own_package", "Ein eigenes Paket mit allen Versionen, Dateien, Parametern und Testläufen", "OwnPackage").Needs(P.UpdatesViewOwn).Hint("Die Parameter stehen nur dabei, wenn der Zugang eigene Pakete verwalten darf."),
        Own("GET", "/fields", "list_package_placeholders", "Eigene Felder, die als Platzhalter in den Parametern gehen", "OwnFields").Needs(P.PackagesManageEdit),
        Own("POST", "/preview", "preview_package_command", "Die fertige Zeile für ein Gerät zeigen, mit den Werten der eigenen Felder. Es wird nichts gestartet.", "OwnPreview").Needs(P.PackagesManageEdit).Require("line", "device").About("line", "Parameter mit Platzhaltern.").About("file", "Name der Installationsdatei.")
            .OneOf("kind", [.. InstallerKinds.All.Select(k => k.Key)]).Hint("Werte vom Typ Passwort erscheinen nur als Punkte."),
        Own("POST", "/uploads", "start_package_upload", "Hochladen einer Paketdatei beginnen", "OwnUpload").Needs(P.PackagesManageEdit).Require("name", "size").About("name", "Dateiname.").About("size", "Größe in Bytes.").About("first", "true = das Installationsprogramm (MSI oder EXE), false = eine Zusatzdatei.")
            .About("store", "Speicherort aus list_package_stores, leer = der Standard.").Hint("Danach die Datei mit upload_package_piece in Stücken schicken, die höchstens so groß sind wie „piece“ in der Antwort."),
        Own("POST", "/uploads/{upload}", "upload_package_piece", "Das nächste Stück einer Paketdatei schicken", "OwnPiece").Needs(P.PackagesManageEdit).Raw().Require("offset").About("offset", "Ab diesem Byte beginnt das Stück, beim ersten 0.").Hint("Nach dem letzten Stück steht in „facts“, was Bastion erkannt hat."),
        Own("DELETE", "/uploads/{upload}", "discard_package_upload", "Eine hochgeladene Datei verwerfen, die noch zu keinem Paket gehört", "OwnDrop").Needs(P.PackagesManageEdit),
        OwnForm(Own("POST", "", "create_own_package", "Eigenes Paket anlegen", "OwnSave").Needs(P.PackagesManageEdit)).Hide("package", "versionId").Require("upload", "name", "version").Hint("Die Version ist erst im Test. Zum Verteilen gibt ein Mensch sie in Bastion frei."),
        OwnForm(Own("POST", "/{package}/versions", "create_own_package_version", "Neue Version eines eigenen Pakets anlegen", "OwnSave").Needs(P.PackagesManageEdit)).Hide("versionId").Require("upload", "version").CurrentJson("OwnPackage", OwnStand).Hint("Was fehlt, kommt aus der neuesten Version. Zum Verteilen gibt ein Mensch die neue in Bastion frei."),
        OwnForm(Own("PUT", "/{package}/versions/{versionId}", "update_own_package", "Eigenes Paket und eine seiner Versionen ändern", "OwnSave").Needs(P.PackagesManageEdit)).CurrentJson("OwnPackage", OwnStand).Hint("Was fehlt, bleibt wie gespeichert. Ändern sich Dateien, Typ oder Parameter, braucht die Version eine neue Freigabe."),
        Own("POST", "/versions/{version}/test", "test_own_package", "Eine Version zum Ausprobieren auf einem Gerät installieren, auch ohne Freigabe", "OwnTest").Needs(P.PackagesManageTest).Require("device").OneOf("runAs", PackageRules.System, PackageRules.User).Risky(),
        Own("DELETE", "/versions/{version}", "delete_own_package_version", "Eine Version eines eigenen Pakets löschen", "OwnDeleteVersion").Needs(P.PackagesManageDelete).Risky(),
        Own("GET", "/{package}/keep", "preview_own_package_cleanup", "Welche alten Versionen eines eigenen Pakets Bastion mit diesen Werten jetzt löschen würde. Es wird nichts gelöscht.", "OwnKeep").Needs(P.PackagesManageDelete)
            .About("days", "Erst nach so vielen Tagen, 0 = nie, leer = wie in den Einstellungen.").About("versions", "So viele der letzten Versionen bleiben, leer = wie in den Einstellungen."),
        Own("PUT", "/{package}/keep", "set_own_package_cleanup", "Festlegen, wann Bastion alte Versionen eines eigenen Pakets löscht", "OwnKeep").Needs(P.PackagesManageDelete).About("days", "Erst nach so vielen Tagen, 0 = nie, leer = wie in den Einstellungen.")
            .About("versions", "So viele der letzten Versionen bleiben, leer = wie in den Einstellungen.").Hint("Gelöscht wird nur, was älter ist und nicht zu den letzten Versionen gehört. Was fehlt, gilt wieder wie in den Einstellungen."),
        Own("DELETE", "/{package}", "delete_own_package", "Eigenes Paket mit allen Versionen löschen. Installierte Programme bleiben.", "OwnDelete").Needs(P.PackagesManageDelete).Risky(),
    ];

    // ---------- Paketspeicher (ab 0.101.0) ----------

    private const string TagPackageStorage = "Paketspeicher";

    private static Operation Store(string method, string path, string id, string summary, string handler) => Page(method, "/settings/package-storage" + path, id, TagPackageStorage, summary, "/Settings/PackageStorage", handler).Needs(P.Any.SettingsManage);

    /// <param name="direct">Speicherort für Pakete. Sicherungen lädt nur Bastion selbst.</param>
    private static Operation StoreForm(Operation op, bool direct = true) => (direct ? op.About("direct", "Nur S3: true = Geräte laden mit einem befristeten Link direkt vom Speicher.") : op).Rename("privateKey", "key").About("privateKey", "Nur SFTP mit „byKey“: privater Schlüssel im PEM- oder OpenSSH-Format. Leer = der hinterlegte bleibt.").About("passphrase", "Kennwort des privaten Schlüssels.")
        .About("address", "S3 und WebDAV: Adresse mit https://, bei AWS leer.").About("server", "SMB, SFTP und FTPS: Name oder Adresse des Servers.").About("share", "SMB: Name der Freigabe. S3: Name des Buckets.").About("folder", "Ordner darin, leer = ganz oben. NFS: Ordner im Container.")
        .About("user", "Benutzername, bei S3 der Access-Key.").About("password", "Kennwort, bei S3 der Secret-Key. Leer = das hinterlegte bleibt. Zeigt der Speicherort auf einen anderen Server, muss es neu angegeben werden.").About("domain", "Nur SMB: Domäne, wenn es eine gibt.").About("region", "Nur S3.")
        .About("byKey", "Nur SFTP: true = Anmeldung mit privatem Schlüssel.").About("implicit", "Nur FTPS: true = verschlüsselt ab dem ersten Byte.")
        .About("fingerprint", "Fingerabdruck des Servers, dem Bastion vertrauen soll. Ist er unbekannt, nennt die Antwort ihn.");

    private static IEnumerable<Operation> ForPackageStorage() =>
    [
        Store("GET", "/stores", "list_package_stores", "Speicherorte für eigene Pakete mit Belegung und Zustand", "Stores").Needs(P.SettingsStorageView).Hint("Kennwörter und Schlüssel sind nie dabei, nur ob welche hinterlegt sind."),
        Store("GET", "/packages", "list_stored_packages", "Auf welchem Speicherort die Dateien eigener Pakete liegen und wie weit ein Umzug ist", "Packages").Needs(P.SettingsStorageView),
        StoreForm(Store("POST", "/stores", "create_package_store", "Speicherort für eigene Pakete anlegen und die Verbindung prüfen", "Save").Needs(P.SettingsStorage)).Hide("id").Require("kind", "name").Optional("byKey", "implicit", "direct").OneOf("kind", [.. OwnPackages.Storage.StoreKinds.All.Select(k => k.Key)]),
        StoreForm(Store("PUT", "/stores/{id}", "update_package_store", "Speicherort ändern und die Verbindung prüfen", "Save").Needs(P.SettingsStorage)).Hide("kind").Hint("Was fehlt, bleibt wie gespeichert.")
            .CurrentJson("Stores", (now, args) => (now["stores"] as JsonArray)?.FirstOrDefault(s => string.Equals(args["id"]?.ToString(), s?["id"]?.ToString(), StringComparison.OrdinalIgnoreCase))),
        Store("POST", "/stores/{id}/test", "test_package_store", "Verbindung zu einem Speicherort prüfen", "Test").Needs(P.SettingsStorage),
        Store("PUT", "/stores/{id}/standard", "set_standard_package_store", "Speicherort als Standard setzen, neue Pakete landen dann dort", "Standard").Needs(P.SettingsStorage),
        Store("DELETE", "/stores/{id}", "delete_package_store", "Einen leeren Speicherort löschen. Am Speicherort selbst bleibt alles, wie es ist.", "Delete").Needs(P.SettingsStorage).Risky(),
        Store("POST", "/move", "move_packages", "Eigene Pakete auf einen anderen Speicherort umziehen", "Move").Needs(P.SettingsStorage).Require("from", "to").About("from", "Id des bisherigen Speicherorts.").About("to", "Id des neuen Speicherorts.").About("packages", "Nur diese Pakete, leer = alle."),
        Store("POST", "/stop", "stop_package_move", "Den Umzug eigener Pakete anhalten", "Stop").Needs(P.SettingsStorage),
        Read("package-storage", "get_package_limits", TagPackageStorage, "Grenzen für eigene Pakete lesen", "PackageStorage").Needs(P.SettingsStorageView),
        Set("package-storage", "set_package_limits", TagPackageStorage, "Grenzen für eigene Pakete ändern", "PackageStorage", "Limits").Needs(P.SettingsStorage).About("maxFile", "Größte Datei in GB.").About("localMax", "Platz im lokalen Speicher in GB, 0 = unbegrenzt.").About("keepFree", "So viele GB bleiben auf dem Server immer frei.")
            .About("keepDays", "Abgelöste Versionen frühestens nach so vielen Tagen löschen, 0 = nie.").About("keepVersions", "So viele der letzten Versionen bleiben, egal wie alt sie sind.").About("downloads", "So viele Geräte laden gleichzeitig, 0 = unbegrenzt.").About("cache", "Zwischenspeicher in GB, 0 = aus."),
    ];
}
