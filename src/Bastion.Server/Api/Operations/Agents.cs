using Bastion.Server.Pages;
using Bastion.Server.Pages.Settings;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagAgents = "Agents", TagSensors = "Sensoren", TagTools = "Werkzeuge der Agents", TagTokens = "Installation", TagSources = "Paketquellen und Erweiterungen", TagServer = "Server";

    /// <summary>Freigabe und Verteilung funktionieren bei Agent, Werkzeugen und Sensoren gleich.</summary>
    private static Operation[] Rollout(string place, string page, string tag, string prefix, string what, string id, Func<string, string>? right = null) =>
    [
        Page("POST", $"/{place}/check", $"check_{prefix}_updates", tag, $"Nach neuen Versionen suchen: {what}", page, "Check").Needs(right?.Invoke("Check") ?? P.AgentsReleaseCheck),
        Page("PUT", $"/{place}/automatic", $"set_{prefix}_automatic", tag, $"Neue Versionen automatisch verteilen: {what}", page, "Automatic").Needs(right?.Invoke("Automatic") ?? P.AgentsReleasePlan),
        Page("PUT", $"/{place}/stages", $"set_{prefix}_stages", tag, $"Reihenfolge der Verteilung ändern: {what}", page, "Stages").Needs(right?.Invoke("Stages") ?? P.AgentsReleasePlan).Merge().Hint("Die Listen „rule“, „days“, „from“ und „to“ gehören zusammen, je Stufe ein Eintrag."),
        Page("POST", $"/{place}/test", $"test_{prefix}", tag, $"Neue Version auf Testgeräten ausprobieren: {what}", page, "Test").Needs(right?.Invoke("Test") ?? P.AgentsReleaseTest).About(id, "Id der Version.").About("agents", "Ids der Testgeräte. Eine leere Liste beendet den Test.").About("device", "Ids der Testgeräte. Eine leere Liste beendet den Test."),
        Page("POST", $"/{place}/release", $"release_{prefix}", tag, $"Version für alle Geräte freigeben: {what}", page, "Release").Needs(right?.Invoke("Release") ?? P.AgentsReleaseAll).About(id, "Id der Version.").Risky(),
        Page("POST", $"/{place}/now", $"update_{prefix}_now", tag, $"Version jetzt installieren, ohne auf die Reihe zu warten: {what}", page, "Now").Needs(right?.Invoke("Now") ?? P.AgentsReleaseAll).About("agent", "Nur auf diesem Gerät."),
        Page("DELETE", $"/{place}/{{{id}}}", $"delete_{prefix}_version", tag, $"Version löschen: {what}", page, "Delete").Needs(right?.Invoke("Delete") ?? P.AgentsReleaseWithdraw).Risky(),
    ];

    private static IEnumerable<Operation> ForAgents() =>
    [
        Page("GET", "/agents", "list_agent_versions", TagAgents, "Versionen des Agents und welches Gerät welche hat", "/Settings/AgentVersion").Needs(P.AgentsReleaseView).Show<AgentVersionModel>(m => new
        {
            upToDate = m.Current, automatic = m.Ordered,
            versions = m.Versions.Select(v => new { id = v.Release.Id, version = v.Release.Version, state = v.State, platforms = v.Release.Platforms, added = v.Release.AddedUtc, by = v.Release.AddedBy, released = v.Release.ReleasedUtc, notes = v.Release.Notes, sha256 = v.Release.Sha256, testDevices = v.Release.TestAgents, installed = v.Installed, tested = v.Tested, failed = v.TestFailed, waiting = v.Waiting }),
            devices = m.Devices,
        }),
        .. Rollout("agents", "/Settings/AgentVersion", TagAgents, "agent", "Agent", "id"),
        Page("POST", "/agents/withdraw", "withdraw_agent", TagAgents, "Freigabe einer Version zurückziehen: Agent", "/Settings/AgentVersion", "Withdraw").Needs(P.AgentsReleaseWithdraw).Risky(),
        Page("PUT", "/agents/switch", "approve_agent_switch", TagAgents, "Umstieg auf den kleineren Agent für Linux und Mac erlauben", "/Settings/AgentVersion", "Switch").Needs(P.AgentsReleaseAll).About("agent", "Nur dieses Gerät, ohne Angabe alle."),
        Page("PUT", "/agents/source", "set_agent_source", TagAgents, "Quelle für neue Agents ändern", "/Settings/AgentVersion", "Source").Needs(P.AgentsReleaseUpload).Merge(),
        Page("POST", "/agents/upload", "upload_agent", TagAgents, "Paket mit einer Agent-Version hochladen", "/Settings/AgentVersion", "Upload").Needs(P.AgentsReleaseUpload).Raw().About("sha256", "Prüfsumme der Datei, auf Wunsch."),

        Page("GET", "/agent-tools", "list_agent_tools", TagTools, "PowerShell 7 und ffmpeg: Versionen und Stand der Geräte", "/Settings/AgentTools").Needs(P.AgentsReleaseView).Show<AgentToolsModel>(m => new
        {
            upToDate = m.Current, automatic = m.Ordered,
            versions = m.Versions.Select(v => new { id = v.Release.Id, tool = v.Release.Tool, version = v.Release.Version, state = v.State, released = v.Release.ReleasedUtc, testDevices = v.Release.TestAgents, installed = v.Installed, tested = v.Tested, failed = v.TestFailed, waiting = v.Waiting }),
            devices = m.Devices,
        }),
        .. Rollout("agent-tools", "/Settings/AgentTools", TagTools, "agent_tool", "PowerShell 7 und ffmpeg", "id"),
        Page("POST", "/agent-tools/withdraw", "withdraw_agent_tool", TagTools, "Freigabe einer Version zurückziehen: PowerShell 7 und ffmpeg", "/Settings/AgentTools", "Withdraw").Needs(P.AgentsReleaseWithdraw).Risky(),
        Page("PUT", "/agent-tools/source", "set_agent_tool_source", TagTools, "Suche nach neuen Versionen von PowerShell 7 und ffmpeg", "/Settings/AgentTools", "Source").Needs(P.AgentsReleaseUpload).Merge(),
        Page("PUT", "/agent-tools/internet", "set_agent_tool_internet", TagTools, "Ob Geräte PowerShell 7 und ffmpeg direkt aus dem Internet laden", "/Settings/AgentTools", "Internet").Needs(P.AgentsReleaseUpload),

        Page("GET", "/sensors", "list_sensor_versions", TagSensors, "Installierte Sensoren mit ihren Versionen", "/Settings/Sensors", "List").Needs(P.SettingsSensorsView),
        Page("GET", "/sensors/devices", "sensor_devices", TagSensors, "Welches Gerät welche Sensoren hat", "/Settings/Sensors", "Devices").Needs(P.SettingsSensorsView),
        .. Rollout("sensors", "/Settings/Sensors", TagSensors, "sensor", "Sensoren", "version", handler => handler == "Check" ? P.AgentsReleaseSensorcheck : P.AgentsReleaseSensors),
        Page("POST", "/sensors/upload", "upload_sensor", TagSensors, "Paket mit einem Sensor hochladen", "/Settings/Sensors", "Upload").Needs(P.AgentsReleaseSensors).Raw(),
        Page("PUT", "/sensors/source", "set_sensor_source", TagSensors, "Quelle für neue Sensoren ändern", "/Settings/Sensors", "Source").Needs(P.AgentsReleaseSensors).Merge(),
        Page("PUT", "/sensors/defaults", "set_sensor_defaults", TagSensors, "Womit neue Checks eines Sensors beginnen", "/Settings/Sensors", "Start").Needs(P.SettingsSensors).About("sensor", "Kurzname des Sensors.").About("values", "Werte wie „start“ in list_sensors."),
        Page("DELETE", "/sensors/defaults", "reset_sensor_defaults", TagSensors, "Vorgaben eines Sensors zurücksetzen", "/Settings/Sensors", "StartReset").Needs(P.SettingsSensors).Risky().About("sensor", "Kurzname des Sensors."),

        Page("GET", "/tokens", "list_tokens", TagTokens, "Installations-Tokens, ohne das Token selbst", "/Tokens/Index").Needs(P.TokensView).Show<Pages.Tokens.IndexModel>(m => m.Rows),
        Page("POST", "/tokens", "create_token", TagTokens, "Installations-Token mit fertigem Befehl erstellen", "/Tokens/Index", "Create").Needs(P.TokensViewCreate).Require("os").OneOf("os", [Bastion.Server.Customers.InstallTokens.AnyOs, .. Bastion.Server.Customers.InstallTokens.OsKeys]).About("os", "any = für jedes System, small = OPNsense, NAS und andere.").About("days", "So viele Tage gilt es.").About("uses", "So oft lässt es sich verwenden."),
        Page("POST", "/tokens/{id}/revoke", "revoke_token", TagTokens, "Installations-Token widerrufen", "/Tokens/Index", "Revoke").Needs(P.TokensRenewRevoke).Risky(),
        Page("DELETE", "/tokens/{id}", "delete_token", TagTokens, "Installations-Token aus der Liste löschen", "/Tokens/Index", "Delete").Needs(P.TokensRenewRevoke).Risky(),
        Page("POST", "/tokens/bulk", "bulk_tokens", TagTokens, "Mehrere Installations-Tokens widerrufen oder löschen", "/Tokens/Index", "Bulk").Needs(P.TokensRenewRevoke).Require("op", "ids").OneOf("op", "revoke", "delete").Risky(),
        Page("DELETE", "/tokens", "purge_tokens", TagTokens, "Alle ungültigen Installations-Tokens löschen", "/Tokens/Index", "Purge").Needs(P.TokensRenewRevoke).Risky(),

        Page("GET", "/package-sources", "list_package_sources", TagSources, "Paketquellen für Programme", "/Settings/PackageSources").Needs(P.AgentsReleaseSourcesView).Show<PackageSourcesModel>(m => new { sources = m.All.Select(s => new { id = s.Id, name = s.Name, address = s.Address, user = s.User, hasPassword = s.HasPassword, extension = s.Extension, enabled = s.Enabled, order = s.Order, rules = s.Rules }), devices = m.Devices }),
        Page("PUT", "/package-sources", "save_package_source", TagSources, "Paketquelle anlegen oder ändern", "/Settings/PackageSources", "Save").Needs(P.AgentsReleaseSources).Optional("removePassword").Require("name").Hint("Ohne „source“ entsteht eine neue. Ein vorhandenes Kennwort bleibt, wenn man keins mitschickt.").About("scope", "all = überall, rules = nur wo die Zuweisungen aus „rules“ gelten."),
        Page("PUT", "/package-sources/{source}/enabled", "toggle_package_source", TagSources, "Paketquelle ein- oder ausschalten", "/Settings/PackageSources", "Switch").Needs(P.AgentsReleaseSources),
        Page("PUT", "/package-sources/{source}/move", "move_package_source", TagSources, "Paketquelle in der Reihenfolge verschieben", "/Settings/PackageSources", "Move").Needs(P.AgentsReleaseSources).About("up", "true = nach oben, false = nach unten."),
        Page("POST", "/package-sources/{source}/test", "test_package_source", TagSources, "Paketquelle auf einem Gerät testen", "/Settings/PackageSources", "Test").Needs(P.AgentsReleaseSourcesTest),
        Page("POST", "/package-sources/setup", "setup_package_sources", TagSources, "Paketquellen auf den Geräten einrichten", "/Settings/PackageSources", "Setup").Needs(P.SoftwareInstallManager),
        Page("DELETE", "/package-sources/{source}", "delete_package_source", TagSources, "Paketquelle löschen", "/Settings/PackageSources", "Remove").Needs(P.AgentsReleaseSources).Risky(),
        Page("GET", "/extensions", "list_extensions", TagSources, "Erweiterungen und ihre Quellen", "/Settings/Extensions").Needs(P.AgentsReleaseExtensionsView).Show<ExtensionsModel>(m => new
        {
            extensions = m.All.Select(e => new { id = e.State.Id, version = e.State.Version, enabled = e.State.Enabled, active = e.Active, problem = e.Problem, name = e.Package?.Manifest.Name }),
            sources = m.Sources.Select(s => new { id = s.Id, repository = s.Repository, hasToken = s.HasToken, intervalHours = s.IntervalHours, lastCheck = s.LastCheckUtc, error = s.LastError }),
        }),
        Page("POST", "/extensions/upload", "upload_extension", TagSources, "Erweiterung aus einer Datei installieren", "/Settings/Extensions", "Upload").Needs(P.AgentsReleaseExtensions).Raw(),
        Page("POST", "/extensions/install", "install_extension", TagSources, "Erweiterung aus einer Quelle installieren oder aktualisieren", "/Settings/Extensions", "Install").Needs(P.AgentsReleaseExtensions).Require("source"),
        Page("PUT", "/extensions/{extension}/enabled", "toggle_extension", TagSources, "Erweiterung ein- oder ausschalten", "/Settings/Extensions", "Switch").Needs(P.AgentsReleaseExtensions).Optional("confirmed").About("confirmed", "true bestätigt den Hinweis der Erweiterung."),
        Page("DELETE", "/extensions/{extension}", "delete_extension", TagSources, "Erweiterung entfernen", "/Settings/Extensions", "Remove").Needs(P.AgentsReleaseExtensions).Risky(),
        Page("PUT", "/extensions/sources", "save_extension_source", TagSources, "Quelle für Erweiterungen anlegen oder ändern", "/Settings/Extensions", "Source").Needs(P.AgentsReleaseExtensions).Optional("removeToken").Require("repository").Hint("Ein vorhandenes Token bleibt, wenn man keins mitschickt."),
        Page("DELETE", "/extensions/sources/{source}", "delete_extension_source", TagSources, "Quelle für Erweiterungen entfernen", "/Settings/Extensions", "RemoveSource").Needs(P.AgentsReleaseExtensions).Risky(),
        Page("POST", "/extensions/sources/search", "search_extension_updates", TagSources, "In allen Quellen nach neuen Erweiterungen suchen", "/Settings/Extensions", "SearchAll").Needs(P.AgentsReleaseExtensionsCheck),
        Page("POST", "/extensions/sources/{source}/search", "search_extension_source", TagSources, "In einer Quelle nach einer neuen Erweiterung suchen", "/Settings/Extensions", "Search").Needs(P.AgentsReleaseExtensionsCheck),
    ];

    private static IEnumerable<Operation> ForServer() =>
    [
        Page("GET", "/about", "server_about", TagServer, "Version, Laufzeit, Kontakt und Lizenz von Bastion", "/About").Show<AboutModel>(m => new { product = "Bastion RMM", brand = m.Brand.Name, version = AppInfo.Version, builtOn = AppInfo.BuiltOn,
            agentVersion = m.AgentVersion, connectVersion = m.ConnectVersion, postgres = m.Postgres, platform = m.Platform, startedUtc = m.StartedUtc, license = "AGPL-3.0", sourceUrl = m.SourceUrl, contact = m.Brand.Texts is var t && t.HasContact ? new { name = t.Company, address = t.Address, email = t.Email, phone = t.Phone, url = t.Website } : null }),
        Page("GET", "/about/components", "list_components", TagServer, "Programme, Bibliotheken und Daten von anderen, mit Version und Lizenz", "/About", "Components"),
        Page("GET", "/server/errors", "list_server_errors", TagServer, "Fehler-Protokoll des Servers, höchstens 100 Einträge, gleiche Fehler in einem", "/About", "Errors").Needs(P.ErrorsView),
        Page("GET", "/server/errors/{id}", "get_server_error", TagServer, "Ein Eintrag aus dem Fehler-Protokoll mit Erklärung und technischen Angaben", "/About", "Error").Needs(P.ErrorsView).Hint("Zugangsdaten sind unkenntlich."),
        Page("DELETE", "/server/errors/{id}", "delete_server_error", TagServer, "Eintrag aus dem Fehler-Protokoll löschen", "/About", "DeleteError").Needs(P.ErrorsViewDelete).Risky(),
        Page("DELETE", "/server/errors", "clear_server_errors", TagServer, "Fehler-Protokoll leeren", "/About", "ClearErrors").Needs(P.ErrorsViewDelete).Risky(),
        Page("GET", "/server", "server_status", TagServer, "Version, Sicherungen, freier Platz und gefundene Updates", "/Settings/Maintenance").Needs(P.SystemMaintainView).Show<MaintenanceModel>(m => new { version = AppInfo.Version, freeBytes = m.Free, busy = m.Busy, updates = m.Report, canUpdate = m.Docker.Ready, update = m.Update, restore = m.Restore }),
        Route("GET", "/server/backups", "list_backups", TagServer, "Sicherungen von Bastion und der laufende Auftrag", "/api/maintenance/").Needs(P.SystemMaintainView),
        Route("POST", "/server/backups", "create_backup", TagServer, "Bastion jetzt sichern", "/api/maintenance/backups").Needs(P.SystemMaintainBackup).Optional("password", "password2", "stored", "stores").About("password", "Kennwort nur für diese Sicherung. Man braucht es zum Einspielen, Bastion speichert es nicht.").About("password2", "Dasselbe Kennwort noch einmal.")
            .About("stored", "true = das hinterlegte Kennwort der automatischen Sicherung nehmen.").About("stores", "Ids der Speicherorte, an denen sie zusätzlich liegen soll. Fehlt die Angabe, an allen, leer = nur auf dem Server."),
        Route("DELETE", "/server/backups", "delete_backups", TagServer, "Sicherungen löschen, auf dem Server und an den Speicherorten", "/api/maintenance/backups/delete").Needs(P.SystemMaintainDelete).Risky(),
        Page("GET", "/server/automatic-backup", "get_automatic_backup", TagServer, "Automatische Sicherung von Bastion: Zeitplan, letzte und nächste Sicherung, Aufräumen, Alarm und Speicherorte", "/Settings/Maintenance", "Automatic").Needs(P.SystemMaintainView).Hint("Kennwörter und Schlüssel sind nie dabei, nur ob welche hinterlegt sind."),
        Page("PUT", "/server/automatic-backup", "set_automatic_backup", TagServer, "Automatische Sicherung ein- oder ausschalten, Aufräumen und Alarm einstellen", "/Settings/Maintenance", "Plan").Needs(P.SystemMaintainAutomatic).Merge().Hint("Zum Einschalten muss ein Kennwort hinterlegt sein."),
        Page("PUT", "/server/automatic-backup/schedule", "set_backup_schedule", TagServer, "Zeitplan der automatischen Sicherung ändern", "/Settings/Maintenance", "Schedule").Needs(P.SystemMaintainAutomatic).Optional("schedule", "times", "every", "days").OneOf("schedule", "timed", "every").Hint("Was fehlt, bleibt wie gespeichert. Die Zeiten gelten in der Zeitzone des Servers."),
        Page("PUT", "/server/automatic-backup/password", "set_backup_password", TagServer, "Kennwort für die Sicherungen hinterlegen", "/Settings/Maintenance", "Password").Needs(P.SystemMaintainAutomatic).Require("password", "password2", "kept").Hint("Es muss auch außerhalb von Bastion gespeichert sein. Frühere Sicherungen behalten ihr altes Kennwort."),
        StoreForm(Page("POST", "/server/automatic-backup/stores", "create_backup_store", TagServer, "Speicherort für Sicherungen von Bastion anlegen und die Verbindung prüfen, höchstens zwei", "/Settings/Maintenance", "StoreSave").Needs(P.SystemMaintainAutomatic), direct: false).Hide("id").Require("kind", "name").Optional("byKey", "implicit").OneOf("kind", [.. OwnPackages.Storage.StoreKinds.All.Select(k => k.Key)]),
        StoreForm(Page("PUT", "/server/automatic-backup/stores/{id}", "update_backup_store", TagServer, "Speicherort für Sicherungen von Bastion ändern und die Verbindung prüfen", "/Settings/Maintenance", "StoreSave").Needs(P.SystemMaintainAutomatic), direct: false).Hide("kind").Hint("Was fehlt, bleibt wie gespeichert.")
            .CurrentJson("Automatic", (now, args) => (now["stores"] as System.Text.Json.Nodes.JsonArray)?.FirstOrDefault(s => string.Equals(args["id"]?.ToString(), s?["id"]?.ToString(), StringComparison.OrdinalIgnoreCase))),
        Page("POST", "/server/automatic-backup/stores/{id}/test", "test_backup_store", TagServer, "Verbindung zu einem Speicherort für Sicherungen prüfen", "/Settings/Maintenance", "StoreTest").Needs(P.SystemMaintainAutomatic),
        Page("DELETE", "/server/automatic-backup/stores/{id}", "delete_backup_store", TagServer, "Speicherort für Sicherungen aus Bastion entfernen. Die Sicherungen dort bleiben liegen.", "/Settings/Maintenance", "StoreDelete").Needs(P.SystemMaintainAutomatic).Risky(),
        Route("GET", "/server/emergency-sheet", "download_emergency_sheet", TagServer, "Notfallblatt als PDF: Bastion nach einem Totalausfall wiederherstellen", "/api/maintenance/emergency-sheet").Needs(P.SystemMaintainSheet).File().Hint("Es enthält keine Kennwörter, Schlüssel oder Tokens."),
        Route("POST", "/server/restart", "restart_server", TagServer, "Bastion neu starten", "/api/maintenance/restart").Needs(P.SystemMaintainRestart).Risky(),
        Route("POST", "/server/check-updates", "check_updates", TagServer, "Nach Updates von Bastion und allen Teilen suchen", "/api/maintenance/check-updates").Needs(P.SystemMaintainCheck),
        Route("POST", "/server/update", "update_server", TagServer, "Update von Bastion installieren, vorher entsteht eine Sicherung", "/api/maintenance/update").Needs(P.SystemMaintainUpdate).Risky(),
        Page("GET", "/server/logs", "server_logs", TagServer, "Protokoll des Servers oder der Datenbank", "/Settings/MaintenanceLog", "Lines").Needs(P.SystemMaintainView).Require("src").OneOf("src", "bastion", "postgresql").About("level", "Nur ab dieser Stufe."),
        Page("GET", "/server/logs/file", "download_server_log", TagServer, "Protokoll als Datei", "/Settings/MaintenanceLog", "File").Needs(P.SystemMaintainLogs).File().Require("src").OneOf("src", "bastion", "postgresql").About("level", "Nur ab dieser Stufe."),
    ];
}
