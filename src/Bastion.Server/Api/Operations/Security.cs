using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Vulns = "/Security", TagSecurity = "Schwachstellen", TagSoftware = "Software-Updates", TagErrors = "Installationsfehler", TagTakeover = "Programme übernehmen", TagCertificates = "Zertifikate", CertificateIds = "Ids aus list_certificates, mit Komma getrennt.";
    private static readonly string[] ScanLevels = ["all", "customer", "site", "rule", "device"], Severities = ["critical", "high", "medium", "low"];
    private const string LevelText = "Ebene. Alle außer „all“ brauchen dazu „target“.", TargetText = "Id des Kunden, Standorts, Geräts oder der Zuweisung, je nach „level“.";

    private static Operation Vuln(string method, string path, string id, string summary, string handler, bool manage = false)
        => Page(method, "/vulnerabilities" + path, id, TagSecurity, summary, Vulns, handler).Needs(manage ? P.Any.VulnerabilitiesManage : P.VulnerabilitiesView).About("level", LevelText).About("target", TargetText).About("unfixed", "true zeigt nur Schwachstellen ohne Update.").Optional("unfixed");

    private const string TagDefender = "Windows Defender";
    private static readonly string[] DefenderLevels = [Defender.DefenderOrigin.All, Defender.DefenderOrigin.Customer, Defender.DefenderOrigin.Site, Defender.DefenderOrigin.Device];
    /// <summary>„Sicherheit“ → „Windows Defender“ (ab 0.100.0).</summary>
    private static Operation Guard(string method, string path, string id, string summary, string handler)
        => Page(method, "/defender" + path, id, TagDefender, summary, "/Defender", handler).Needs(P.ServicesView).About("level", "Ebene. Alle außer „all“ brauchen dazu „target“. Die genauere Ebene gewinnt: Gerät, Standort, Kunde, Global.").About("target", "Id des Kunden, Standorts oder Geräts, je nach „level“.").OneOf("level", DefenderLevels);

    private static IEnumerable<Operation> ForDefender() =>
    [
        Guard("GET", "/devices", "list_defender_devices", "Windows Defender je Gerät: Schutz, Definitionen, letzte Prüfung und ob die Vorgaben gelten", "Devices").Needs(P.ServicesViewDefender),
        Guard("GET", "/targets", "list_defender_targets", "Kunden, Standorte und Geräte, für die sich Windows Defender einstellen lässt", "Targets").Needs(P.ServicesViewDefender),
        Guard("GET", "/rule", "get_defender_rule", "Vorgaben für Windows Defender auf einer Ebene, mit geerbten Werten und ihrer Herkunft", "Rule").Needs(P.ServicesViewDefender).Require("level"),
        Guard("PUT", "/rule", "set_defender_rule", "Vorgaben für Windows Defender global, je Kunde, Standort oder Gerät ändern", "Rule").Needs(P.DefenderConfigure).Require("level", "values").Json("values").Risky()
            .About("values", "Schlüssel und Wert, null setzt den Wert zurück. Nur was genannt ist, ändert sich. Schalter: 1 = an, 0 = aus.").About("reason", "Grund, nötig, wenn das den Schutz schwächt. Er steht im Activity Feed.").Hint("Schlüssel: " + string.Join(", ", Shared.Contracts.DefenderSettings.All.Select(s => s.Key)) + "."),
        Guard("POST", "/devices/{target}/apply", "apply_defender_rule", "Vorgaben für Windows Defender auf einem Gerät sofort setzen", "Apply").Needs(P.DefenderConfigure),
        Guard("GET", "/exclusions", "list_defender_exclusions", "Ausnahmen für Windows Defender auf allen Ebenen", "Exclusions").Needs(P.ServicesViewDefender),
        Guard("POST", "/exclusions", "save_defender_exclusion", "Ausnahme für Windows Defender anlegen oder ändern", "Exclusion").Needs(P.DefenderManage).Require("level", "kind", "value").OneOf("kind", ExclusionKinds).Risky()
            .About("value", "Pfad, Endung ohne Punkt oder Programm.").About("oldKind", "Bisherige Art, wenn sich ein Eintrag ändert.").About("oldValue", "Bisheriger Wert, wenn sich ein Eintrag ändert."),
        Guard("DELETE", "/exclusions", "remove_defender_exclusion", "Ausnahme für Windows Defender entfernen", "Unexclude").Needs(P.DefenderManage).Require("level", "kind", "value").OneOf("kind", ExclusionKinds),
        Guard("GET", "/threats", "list_defender_threats", "Funde von Windows Defender auf allen Geräten, auch in Quarantäne", "Threats").Needs(P.ServicesViewDefender),
        OnDevice("GET", "/antivirus", "device_antivirus", TagDefender, "Virenscanner eines Geräts: erkannte Programme, Schutz, Funde, Einstellungen und Ausnahmen", "Antivirus").Needs(P.ServicesViewAntivirus).Optional("refresh").About("refresh", "true fragt das Gerät, sonst kommt der gespeicherte Stand.")
            .Hint("Prüfen, aktualisieren und Funde entfernen geht mit device_system_action, area „sys.antivirus“. „offline“ startet das Gerät neu. Steht hier unter „offline“ ein Hinweis zu BitLocker, zeig ihn vorher dem Benutzer und schick danach in „data“ „bitLockerChecked“: true mit. „suspendBitLocker“: true hält BitLocker nur für diesen Neustart an, das braucht das Recht „BitLocker: Schutz anhalten und fortsetzen“."),
    ];
    private static readonly string[] ExclusionKinds = [Shared.Contracts.DefenderExclusions.Path, Shared.Contracts.DefenderExclusions.Extension, Shared.Contracts.DefenderExclusions.Process];

    private static IEnumerable<Operation> ForSecurity() =>
    [
        Vuln("GET", "", "list_vulnerabilities", "Schwachstellen in Programmen und Betriebssystemen, je Programm zusammengefasst", "Data").Needs(P.VulnerabilitiesView),
        Vuln("GET", "/software", "vulnerability_details", "CVEs und Geräte eines Programms aus list_vulnerabilities", "Software").Needs(P.VulnerabilitiesView).Require("group"),
        Vuln("GET", "/devices/{id}", "device_vulnerabilities", "Schwachstellen auf einem Gerät", "Device").Needs(P.VulnerabilitiesView),
        Vuln("GET", "/programs/{program}", "program_vulnerabilities", "Schwachstellen eines gefundenen Programms", "Program").Needs(P.VulnerabilitiesView),
        Vuln("GET", "/devices/{id}/history", "vulnerability_history", "Schwachstellen eines Geräts im Verlauf", "History").Needs(P.VulnerabilitiesView),
        Vuln("GET", "/hidden", "list_hidden_vulnerabilities", "Ausgeblendete Schwachstellen und Fehlalarme", "Hidden").Needs(P.VulnerabilitiesView),
        Vuln("POST", "/hidden", "hide_vulnerabilities", "Schwachstellen ausblenden oder als Fehlalarm markieren", "Hide", true).Needs(P.VulnerabilitiesManageHide).Require("group", "cves", "level", "reason").OneOf("level", "all", "customer", "site", "device").Optional("falsePositive"),
        Vuln("DELETE", "/hidden", "show_vulnerabilities", "Ausgeblendete Schwachstellen wieder zeigen", "Show", true).Needs(P.VulnerabilitiesManageHide).Require("ids"),
        Vuln("GET", "/rules", "vulnerability_scan_rules", "Zeitplan und Ordner für den Schwachstellen-Scan einer Ebene", "Rules", true).Needs(P.VulnerabilitiesManageRules).Require("level").OneOf("level", ScanLevels),
        Vuln("PUT", "/rules/plan", "set_vulnerability_scan_plan", "Zeitplan für den Schwachstellen-Scan einer Ebene ändern", "Plan", true).Needs(P.VulnerabilitiesManageRules).Require("level").OneOf("level", ScanLevels).Optional("from", "to", "catchUp").About("hours", "Abstand in Stunden, 0 = aus, ohne Angabe wie die Ebene darüber.").About("when", "Cron-Zeitplan statt fester Stunden."),
        Vuln("PUT", "/rules/folder", "set_vulnerability_scan_folder", "Ordner beim Schwachstellen-Scan zusätzlich durchsuchen oder auslassen", "Folder", true).Needs(P.VulnerabilitiesManageRules).Require("level").OneOf("level", ScanLevels).Optional("sure").About("old", "Bisheriger Pfad, wenn sich ein Eintrag ändert oder wegfällt.").About("path", "Pfad. Leer entfernt den Eintrag aus „old“.").About("skip", "true lässt den Ordner aus, false durchsucht ihn zusätzlich."),
        Vuln("GET", "/targets", "vulnerability_scan_targets", "Wo sich ein Schwachstellen-Scan starten lässt", "Targets", true).Needs(P.VulnerabilitiesManageScan),
        Vuln("POST", "/scan", "start_vulnerability_scan", "Schwachstellen-Scan jetzt starten", "Scan", true).Needs(P.VulnerabilitiesManageScan).Require("level").OneOf("level", ScanLevels),
        Vuln("DELETE", "/scan", "cancel_vulnerability_scan", "Laufende Schwachstellen-Scans abbrechen", "Cancel", true).Needs(P.VulnerabilitiesManageScan),
        Vuln("GET", "/fix", "vulnerability_fix", "Geräte, auf denen sich ein Programm aktualisieren lässt", "Fix").Needs(P.VulnerabilitiesView).Require("group"),
        Vuln("POST", "/fix", "fix_vulnerabilities", "Programm mit Schwachstellen auf Geräten aktualisieren", "Fix").Needs(P.VulnerabilitiesView).Require("group", "ids").About("ids", "Ids der Geräte aus vulnerability_fix.").Risky(),
        Page("GET", "/certificates", "list_certificates", TagCertificates, "Zertifikate aller Geräte mit Ablauf, Benutzung und Erneuerung", "/Certificates", "Data").Needs(P.ServicesViewCertificates).About("all", "true zeigt auch Zertifikate von PCs, sonst nur die der Server.").Optional("all"),
        Page("POST", "/certificates/refresh", "refresh_certificates", TagCertificates, "Zertifikate von Geräten jetzt live abfragen und im Inventar ersetzen", "/Certificates", "Refresh").Needs(P.ServicesViewCertificateslive).Require("ids").About("ids", $"Ids der Geräte, mit Komma getrennt, höchstens {Pages.CertificatesModel.MaxLive} auf einmal."),
        Page("POST", "/certificates/hidden", "hide_certificates", TagCertificates, "Zertifikate mit Begründung ausblenden, sie zählen dann nirgends mehr mit", "/Certificates", "Hide").Needs(P.CertificatesManageHide).Require("ids", "reason").About("ids", CertificateIds),
        Page("DELETE", "/certificates/hidden", "show_certificates", TagCertificates, "Ausgeblendete Zertifikate wieder zeigen", "/Certificates", "Show").Needs(P.CertificatesManageHide).Require("ids").About("ids", CertificateIds),
        Page("DELETE", "/certificates", "delete_certificates", TagCertificates, "Unbenutzte Zertifikate vom Gerät löschen, nur unter Windows", "/Certificates", "Delete").Needs(P.CertificatesManageDelete).Require("ids").About("ids", CertificateIds).Risky(),
        Page("PUT", "/certificates/rules", "set_certificate_rules", TagCertificates, "Festlegen, ab wann Zertifikate gelb oder rot werden", "/Certificates", "Rules").Needs(P.CertificatesManageLimits).Require("warn", "bad", "caWarn", "renewOnly", "unused").About("warn", "Gelb ab so vielen Tagen vor dem Ablauf.").About("bad", "Rot ab so vielen Tagen vor dem Ablauf.").About("caWarn", "Gelb bei eigenen Zertifizierungsstellen ab so vielen Tagen.").About("renewOnly", "Selbst erneuernde nur melden, wenn die Erneuerung scheitert.").About("unused", "Auch unbenutzte melden."),
        Route("GET", "/defender", "defender_info", TagSecurity, "Text zu einem Wert von Microsoft Defender", "/api/defender"),
    ];

    private static IEnumerable<Operation> ForSoftware() =>
    [
        Page("GET", "/software-updates", "list_software_updates", TagSoftware, "Programme mit Update aus winget, Homebrew und weiteren Paketquellen", "/SoftwareUpdates").Needs(P.SoftwareView).Show<Pages.SoftwareUpdatesModel>(m => m.Programs),
        Page("POST", "/software-updates", "install_software_updates", TagSoftware, "Programm auf mehreren Geräten aktualisieren", "/SoftwareUpdates", "Upgrade").Needs(P.SoftwareInstallUpgrade).Require("package", "ids").Risky().About("package", "Quelle und Id wie in list_software_updates, zum Beispiel „winget:Mozilla.Firefox“.").About("ids", "Ids der Geräte."),
        Page("GET", "/software-updates/progress", "software_update_progress", TagSoftware, "Fortschritt der Aktualisierungen", "/SoftwareUpdates", "Progress").Needs(P.SoftwareView).Require("package", "jobs").About("jobs", "Ids aus der Antwort von install_software_updates."),
        Page("GET", "/install-errors", "list_install_errors", TagErrors, "Fehlgeschlagene Installationen und Updates mit Ursache", "/InstallErrors", "Data").Needs(P.SoftwareViewErrors).About("agent", "Nur dieses Gerät."),
        Page("GET", "/install-errors/entry", "get_install_error", TagErrors, "Eine fehlgeschlagene Installation mit Fehlercode und Erklärung", "/InstallErrors", "Entry").Needs(P.SoftwareViewErrors),
        Page("GET", "/install-errors/{id}/log", "install_error_log", TagErrors, "Protokoll des Installers zu einem Fehler", "/InstallErrors", "Log").Needs(P.SoftwareViewErrors),
        Page("POST", "/install-errors/retry", "retry_installs", TagErrors, "Fehlgeschlagene Installationen noch einmal versuchen", "/InstallErrors", "Retry").Needs(P.SoftwareInstallRepair).Require("ids"),
        Page("POST", "/install-errors/reinstall", "reinstall_software", TagErrors, "Programm neu installieren, auf Wunsch vorher entfernen", "/InstallErrors", "Reinstall").Needs(P.SoftwareInstallRepair).Require("items").EachWith("items", "agent", "package", "name").OneOf("mode", "over", "clean").About("mode", "over installiert darüber, clean entfernt das Programm vorher.").Risky(),
        Page("GET", "/software-takeover", "software_takeover", TagTakeover, "Programme, die sich auf eine Paketquelle umstellen lassen", "/SoftwareTakeover", "State").Needs(P.SoftwareView),
        Page("POST", "/software-takeover", "start_software_takeover", TagTakeover, "Programme auf eine Paketquelle umstellen", "/SoftwareTakeover", "Takeover").Needs(P.SoftwareInstallSource).Risky(),
        Page("DELETE", "/software-takeover", "cancel_software_takeover", TagTakeover, "Wartende Umstellungen abbrechen", "/SoftwareTakeover", "Cancel").Needs(P.SoftwareInstallSource),
        Page("PUT", "/software-takeover/mapping", "map_software", TagTakeover, "Programm fest einem Paket zuordnen", "/SoftwareTakeover", "Mapping").Needs(P.SoftwareInstallSource),
    ];
}
