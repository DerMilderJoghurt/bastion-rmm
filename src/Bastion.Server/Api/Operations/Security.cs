using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Vulns = "/Security", TagSecurity = "Schwachstellen", TagSoftware = "Software-Updates", TagErrors = "Installationsfehler", TagTakeover = "Programme übernehmen";
    private static readonly string[] ScanLevels = ["all", "customer", "site", "rule", "device"], Severities = ["critical", "high", "medium", "low"];
    private const string LevelText = "Ebene. Alle außer „all“ brauchen dazu „target“.", TargetText = "Id des Kunden, Standorts, Geräts oder der Zuweisung, je nach „level“.";

    private static Operation Vuln(string method, string path, string id, string summary, string handler, bool manage = false)
        => Page(method, "/vulnerabilities" + path, id, TagSecurity, summary, Vulns, handler).Needs(manage ? P.VulnerabilitiesManage : P.VulnerabilitiesView).About("level", LevelText).About("target", TargetText).About("unfixed", "true zeigt nur Schwachstellen ohne Update.").Optional("unfixed");

    private static IEnumerable<Operation> ForSecurity() =>
    [
        Vuln("GET", "", "list_vulnerabilities", "Schwachstellen in Programmen und Betriebssystemen, je Programm zusammengefasst", "Data"),
        Vuln("GET", "/software", "vulnerability_details", "CVEs und Geräte eines Programms aus list_vulnerabilities", "Software").Require("group"),
        Vuln("GET", "/devices/{id}", "device_vulnerabilities", "Schwachstellen auf einem Gerät", "Device"),
        Vuln("GET", "/programs/{program}", "program_vulnerabilities", "Schwachstellen eines gefundenen Programms", "Program"),
        Vuln("GET", "/devices/{id}/history", "vulnerability_history", "Schwachstellen eines Geräts im Verlauf", "History"),
        Vuln("GET", "/hidden", "list_hidden_vulnerabilities", "Ausgeblendete Schwachstellen und Fehlalarme", "Hidden"),
        Vuln("POST", "/hidden", "hide_vulnerabilities", "Schwachstellen ausblenden oder als Fehlalarm markieren", "Hide", true).Require("group", "cves", "level", "reason").OneOf("level", "all", "customer", "site", "device").Optional("falsePositive"),
        Vuln("DELETE", "/hidden", "show_vulnerabilities", "Ausgeblendete Schwachstellen wieder zeigen", "Show", true).Require("ids"),
        Vuln("GET", "/rules", "vulnerability_scan_rules", "Zeitplan und Ordner für den Schwachstellen-Scan einer Ebene", "Rules", true).Require("level").OneOf("level", ScanLevels),
        Vuln("PUT", "/rules/plan", "set_vulnerability_scan_plan", "Zeitplan für den Schwachstellen-Scan einer Ebene ändern", "Plan", true).Require("level").OneOf("level", ScanLevels).Optional("from", "to", "catchUp").About("hours", "Abstand in Stunden, 0 = aus, ohne Angabe wie die Ebene darüber.").About("when", "Cron-Zeitplan statt fester Stunden."),
        Vuln("PUT", "/rules/folder", "set_vulnerability_scan_folder", "Ordner beim Schwachstellen-Scan zusätzlich durchsuchen oder auslassen", "Folder", true).Require("level").OneOf("level", ScanLevels).Optional("sure").About("old", "Bisheriger Pfad, wenn sich ein Eintrag ändert oder wegfällt.").About("path", "Pfad. Leer entfernt den Eintrag aus „old“.").About("skip", "true lässt den Ordner aus, false durchsucht ihn zusätzlich."),
        Vuln("GET", "/targets", "vulnerability_scan_targets", "Wo sich ein Schwachstellen-Scan starten lässt", "Targets", true),
        Vuln("POST", "/scan", "start_vulnerability_scan", "Schwachstellen-Scan jetzt starten", "Scan", true).Require("level").OneOf("level", ScanLevels),
        Vuln("DELETE", "/scan", "cancel_vulnerability_scan", "Laufende Schwachstellen-Scans abbrechen", "Cancel", true),
        Vuln("GET", "/fix", "vulnerability_fix", "Geräte, auf denen sich ein Programm aktualisieren lässt", "Fix").Require("group"),
        Vuln("POST", "/fix", "fix_vulnerabilities", "Programm mit Schwachstellen auf Geräten aktualisieren", "Fix").Require("group", "ids").About("ids", "Ids der Geräte aus vulnerability_fix.").Risky(),
        Route("GET", "/defender", "defender_info", TagSecurity, "Text zu einem Wert von Microsoft Defender", "/api/defender"),
    ];

    private static IEnumerable<Operation> ForSoftware() =>
    [
        Page("GET", "/software-updates", "list_software_updates", TagSoftware, "Programme mit Update aus winget, Homebrew und weiteren Paketquellen", "/SoftwareUpdates").Needs(P.SoftwareView).Show<Pages.SoftwareUpdatesModel>(m => m.Programs),
        Page("POST", "/software-updates", "install_software_updates", TagSoftware, "Programm auf mehreren Geräten aktualisieren", "/SoftwareUpdates", "Upgrade").Needs(P.SoftwareInstall).Require("package", "ids").Risky().About("package", "Quelle und Id wie in list_software_updates, zum Beispiel „winget:Mozilla.Firefox“.").About("ids", "Ids der Geräte."),
        Page("GET", "/software-updates/progress", "software_update_progress", TagSoftware, "Fortschritt der Aktualisierungen", "/SoftwareUpdates", "Progress").Needs(P.SoftwareView).Require("package", "jobs").About("jobs", "Ids aus der Antwort von install_software_updates."),
        Page("GET", "/install-errors", "list_install_errors", TagErrors, "Fehlgeschlagene Installationen und Updates mit Ursache", "/InstallErrors", "Data").Needs(P.SoftwareView).About("agent", "Nur dieses Gerät."),
        Page("GET", "/install-errors/entry", "get_install_error", TagErrors, "Eine fehlgeschlagene Installation mit Fehlercode und Erklärung", "/InstallErrors", "Entry").Needs(P.SoftwareView),
        Page("GET", "/install-errors/{id}/log", "install_error_log", TagErrors, "Protokoll des Installers zu einem Fehler", "/InstallErrors", "Log").Needs(P.SoftwareView),
        Page("POST", "/install-errors/retry", "retry_installs", TagErrors, "Fehlgeschlagene Installationen noch einmal versuchen", "/InstallErrors", "Retry").Needs(P.SoftwareInstall).Require("ids"),
        Page("POST", "/install-errors/reinstall", "reinstall_software", TagErrors, "Programm neu installieren, auf Wunsch vorher entfernen", "/InstallErrors", "Reinstall").Needs(P.SoftwareInstall).Require("items").EachWith("items", "agent", "package", "name").OneOf("mode", "over", "clean").About("mode", "over installiert darüber, clean entfernt das Programm vorher.").Risky(),
        Page("GET", "/software-takeover", "software_takeover", TagTakeover, "Programme, die sich auf eine Paketquelle umstellen lassen", "/SoftwareTakeover", "State").Needs(P.SoftwareView),
        Page("POST", "/software-takeover", "start_software_takeover", TagTakeover, "Programme auf eine Paketquelle umstellen", "/SoftwareTakeover", "Takeover").Needs(P.SoftwareInstall).Risky(),
        Page("DELETE", "/software-takeover", "cancel_software_takeover", TagTakeover, "Wartende Umstellungen abbrechen", "/SoftwareTakeover", "Cancel").Needs(P.SoftwareInstall),
        Page("PUT", "/software-takeover/mapping", "map_software", TagTakeover, "Programm fest einem Paket zuordnen", "/SoftwareTakeover", "Mapping").Needs(P.SoftwareInstall),
    ];
}
