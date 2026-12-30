using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Customer = "/Customers/Details", CustomerSite = "/Sites/Details", TagCustomers = "Kunden", TagSites = "Standorte", TagFields = "Eigene Felder", TagTags = "Tags", TagWindows = "Wartungsfenster", TagNets = "Zusätzliche Netze";

    private static Operation OnCustomer(string method, string path, string id, string summary, string handler) => Page(method, "/customers/{id}" + path, id, TagCustomers, summary, Customer, handler);
    private static Operation OnSite(string method, string path, string id, string summary, string handler) => Page(method, "/sites/{id}" + path, id, TagSites, summary, CustomerSite, handler);

    private static Operation Net(string method, string path, string id, string summary, string pattern)
        => Route(method, "/extra-networks/{scope}/{id}" + path, id, TagNets, summary, "/api/networks/{scope}/{id:guid}" + pattern).OneOf("scope", "customer", "site", "device").About("id", "Id des Kunden, Standorts oder Geräts.").About("net", "Das Netz, zum Beispiel 10.20.0.0/24.");

    private static IEnumerable<Operation> ForCustomers() =>
    [
        Query("/customers", "list_customers", TagCustomers, "Alle Kunden mit ihren Standorten", ApiQueries.CustomersAsync).Needs(P.CustomersView),
        Query("/customers/{id}", "get_customer", TagCustomers, "Ein Kunde mit Standorten, Ansprechpartnern, Verknüpfungen und Firmendaten", ApiQueries.CustomerAsync).Needs(P.CustomersView),
        Query("/customers/{id}/fields", "customer_fields", TagCustomers, "Eigene Felder eines Kunden mit ihren Werten", ApiQueries.CustomerFieldsAsync).Needs(P.CustomersView),
        Page("POST", "/customers", "create_customer", TagCustomers, "Kunden anlegen", "/Customers/Index").Needs(P.CustomersCreate).Bound().Require("name").About("inSetup", "true = in Einrichtung: Checks laufen noch nicht, nichts löst einen Alarm aus."),
        OnCustomer("PUT", "", "update_customer", "Stammdaten eines Kunden ändern", "Save").Needs(P.CustomersEditDetails).Merge("overview"),
        OnCustomer("PUT", "/company", "update_customer_company", "Firmendaten und Texte für Berichte ändern", "Company").Needs(P.CustomersEditCompany).Merge("company"),
        OnCustomer("PUT", "/tags", "set_customer_tags", "Tags eines Kunden ersetzen", "Tags").Needs(P.CustomersEditNotes).Require("tags").About("tags", TagList).About("inherited", "Welche davon an Standorte und Geräte vererbt werden, durch Komma getrennt."),
        OnCustomer("PUT", "/ai-notes", "set_customer_ai_notes", "Hinweise für die KI bei einem Kunden ersetzen", "AiNotes").Needs(P.CustomersEditNotes).Require("aiNotes"),
        OnCustomer("PUT", "/notes", "set_customer_notes", "Notizen eines Kunden ersetzen", "Notes").Needs(P.CustomersEditNotes).Require("notes"),
        OnCustomer("PUT", "/maintenance", "set_customer_maintenance", "Wartungsmodus für einen Kunden mit allen Geräten setzen oder beenden", "Maintenance").Needs(P.DevicesMaintenanceSwitch).About("hours", MaintenanceHours),
        OnCustomer("PUT", "/armed", "arm_customer", "Kunden scharfschalten oder in Einrichtung nehmen", "Arm").Needs(P.Any.CustomersSetup).About("armed", "true = scharf: Checks laufen und lösen Alarme aus."),
        OnCustomer("PUT", "/vulnerability-display", "set_customer_vulnerability_display", "Welche Schwachstellen die Seite des Kunden zeigt", "ShowVulnerabilities").Needs(P.VulnerabilitiesManageDisplay).Require("show"),
        OnCustomer("POST", "/contacts", "create_contact", "Ansprechpartner anlegen", "Contact").Needs(P.CustomersEditContacts).Hide("contactId", "back").Require("name"),
        OnCustomer("PUT", "/contacts/{contactId}", "update_contact", "Ansprechpartner ändern", "Contact").Needs(P.CustomersEditContacts).Hide("back").Require("name").Hint("Alle Angaben ersetzen die bisherigen."),
        OnCustomer("DELETE", "/contacts/{contactId}", "delete_contact", "Ansprechpartner löschen", "DeleteContact").Needs(P.CustomersEditContacts).Hide("back").Risky(),
        OnCustomer("POST", "/links", "create_customer_link", "Verknüpfung bei einem Kunden anlegen", "Link").Needs(P.CustomersEditNotes).Hide("linkId").Require("title", "url"),
        OnCustomer("PUT", "/links/{linkId}", "update_customer_link", "Verknüpfung bei einem Kunden ändern", "Link").Needs(P.CustomersEditNotes).Require("title", "url"),
        OnCustomer("DELETE", "/links/{linkId}", "delete_customer_link", "Verknüpfung bei einem Kunden entfernen", "DeleteLink").Needs(P.CustomersEditNotes).Risky(),
        OnCustomer("GET", "/logo", "get_customer_logo", "Logo eines Kunden", "Logo").Needs(P.CustomersView).File(),
        OnCustomer("PUT", "/logo", "set_customer_logo", "Logo eines Kunden hochladen", "Logo").Needs(P.CustomersEditCompany),
        OnCustomer("DELETE", "/logo", "delete_customer_logo", "Logo eines Kunden entfernen", "DeleteLogo").Needs(P.CustomersEditCompany).Risky(),
        OnCustomer("POST", "/windows-updates", "install_customer_updates", "Windows-Updates auf Geräten eines Kunden installieren", "InstallUpdates").Needs(P.UpdatesInstallNow).Require("items").Lines("items").About("items", "Je Eintrag „Id des Geräts|Id des Updates“."),
        Page("GET", "/customers/{id}/windows-updates", "customer_windows_updates", TagCustomers, "Ausstehende Windows-Updates bei einem Kunden", Customer).Needs(P.UpdatesView).With("tab", "updates").With("utab", "windows").Show<Pages.Customers.DetailsModel>(m => new { updates = m.WindowsUpdates, withoutList = m.WindowsWithoutList }),
        OnCustomer("DELETE", "", "delete_customer", "Kunden mit Standorten und Geräten löschen", "Delete").Needs(P.CustomersDeleteCustomer).With("confirm", Pages.Devices.DetailsModel.ConfirmWord).Risky()
            .About("withDevices", "true = auch löschen, wenn noch Geräte darin sind. Ihre Agents werden deinstalliert, auch auf Geräten, die gerade offline sind.").About("now", "true = alles verschwindet sofort, jeder Agent deinstalliert sich bei der nächsten Meldung. Sonst bleibt der Eintrag stehen, bis alle Agents weg sind.").Hint("Sieh zuerst mit „customer_delete_preview“ nach, was darin ist. Sind es Geräte, geht es nur mit withDevices=true und den Rechten „Geräte entfernen“ und „Agent deinstallieren“."),
        OnCustomer("GET", "/delete-preview", "customer_delete_preview", "Was beim Löschen eines Kunden verschwindet und wie weit es ist", "DeletePreview").Needs(P.CustomersDeleteCustomer),
        OnCustomer("POST", "/cancel-delete", "cancel_customer_delete", "Löschen eines Kunden abbrechen, solange noch Agents darin sind", "CancelDelete").Needs(P.CustomersDeleteCustomer).Hint("Hat ein Agent schon mit der Deinstallation begonnen, verschwindet sein Gerät trotzdem."),

        Query("/sites", "list_sites", TagSites, "Alle Standorte, auf Wunsch eines Kunden", ApiQueries.SitesAsync).Needs(P.CustomersViewSites),
        Query("/sites/{id}", "get_site", TagSites, "Ein Standort mit seinen Ansprechpartnern", ApiQueries.SiteAsync).Needs(P.CustomersViewSites),
        Query("/sites/{id}/fields", "site_fields", TagSites, "Eigene Felder eines Standorts mit ihren Werten", ApiQueries.SiteFieldsAsync).Needs(P.CustomersViewSites),
        Page("POST", "/customers/{id}/sites", "create_site", TagSites, "Standort anlegen", Customer, "AddSite").Needs(P.CustomersEditSitecreate).Rename("name", "siteName").Require("name").Optional("headquarters").Hide("contactName", "contactPosition", "contactPhone", "contactEmail", "guided", "more").About("headquarters", "true = Hauptsitz des Kunden."),
        OnSite("PUT", "", "update_site", "Standort ändern, auch umbenennen oder zu einem anderen Kunden verschieben", "Save").Needs(P.CustomersEditSites).Bound().Merge(),
        Page("PUT", "/customers/{id}/headquarters", "set_headquarters", TagSites, "Hauptsitz eines Kunden festlegen", Customer, "Headquarters").Needs(P.CustomersEditSites),
        OnSite("PUT", "/tags", "set_site_tags", "Tags eines Standorts ersetzen", "Tags").Needs(P.CustomersEditSites).Require("tags").About("tags", TagList).About("inherited", "Welche davon an Geräte vererbt werden, durch Komma getrennt."),
        OnSite("PUT", "/maintenance", "set_site_maintenance", "Wartungsmodus für einen Standort mit allen Geräten setzen oder beenden", "Maintenance").Needs(P.DevicesMaintenanceSwitch).Hide("back").About("hours", MaintenanceHours),
        OnSite("PUT", "/armed", "arm_site", "Standort scharfschalten oder in Einrichtung nehmen", "Arm").Needs(P.Any.CustomersSetup).About("armed", "true = scharf: Checks laufen und lösen Alarme aus."),
        OnSite("PUT", "/vulnerability-display", "set_site_vulnerability_display", "Welche Schwachstellen die Seite des Standorts zeigt", "ShowVulnerabilities").Needs(P.VulnerabilitiesManageDisplay).Require("show"),
        OnSite("POST", "/renew-token", "renew_site_token", "Installations-Token eines Standorts erneuern, das alte gilt danach nicht mehr", "RenewToken").Needs(P.TokensRenewRenew).Risky(),
        OnSite("DELETE", "", "delete_site", "Standort mit seinen Geräten löschen", "Delete").Needs(P.CustomersDeleteSite).With("confirm", Pages.Devices.DetailsModel.ConfirmWord).Hide("back").Risky()
            .About("withDevices", "true = auch löschen, wenn noch Geräte darin sind. Ihre Agents werden deinstalliert, auch auf Geräten, die gerade offline sind.").About("now", "true = alles verschwindet sofort, jeder Agent deinstalliert sich bei der nächsten Meldung. Sonst bleibt der Eintrag stehen, bis alle Agents weg sind.").Hint("Sieh zuerst mit „site_delete_preview“ nach, was darin ist. Sind es Geräte, geht es nur mit withDevices=true und den Rechten „Geräte entfernen“ und „Agent deinstallieren“."),
        OnSite("GET", "/delete-preview", "site_delete_preview", "Was beim Löschen eines Standorts verschwindet und wie weit es ist", "DeletePreview").Needs(P.CustomersDeleteSite),
        OnSite("POST", "/cancel-delete", "cancel_site_delete", "Löschen eines Standorts abbrechen, solange noch Agents darin sind", "CancelDelete").Needs(P.CustomersDeleteSite).Hint("Hat ein Agent schon mit der Deinstallation begonnen, verschwindet sein Gerät trotzdem."),
        Page("GET", "/sites/{id}/outages", "site_outages", TagSites, "Ausfälle eines Standorts", "/Sites/Outages").Needs(P.DevicesViewReports).Show<Pages.Sites.OutagesModel>(m => m.Report).About("min", "Nur Ausfälle ab so vielen Minuten."),

        // ---- Eigene Felder ----
        Page("GET", "/custom-fields", "list_custom_fields", TagFields, "Alle eigenen Felder", "/Settings/Fields").Needs(P.CustomFieldsManageView).Show<Pages.Settings.FieldsModel>(m => m.Data),
        Page("POST", "/custom-fields", "create_custom_field", TagFields, "Eigenes Feld anlegen", "/Settings/Fields", "Save").Needs(P.CustomFieldsManageEdit).Hide("id").Require("name", "techName", "type", "targets"),
        Page("PUT", "/custom-fields/{id}", "update_custom_field", TagFields, "Eigenes Feld ändern", "/Settings/Fields", "Save").Needs(P.CustomFieldsManageEdit).Hint("Alle Angaben ersetzen die bisherigen.").Require("name"),
        Page("DELETE", "/custom-fields/{id}", "delete_custom_field", TagFields, "Eigenes Feld mit allen Werten löschen", "/Settings/Fields", "Delete").Needs(P.CustomFieldsManageDelete).Risky(),
        Page("GET", "/custom-fields/{id}/usage", "custom_field_usage", TagFields, "Wo ein eigenes Feld verwendet wird", "/Settings/Fields", "Usage").Needs(P.CustomFieldsManageView),
        Page("PUT", "/custom-fields/order", "order_custom_fields", TagFields, "Reihenfolge der eigenen Felder ändern", "/Settings/Fields", "Order").Needs(P.CustomFieldsManageEdit),
        Page("POST", "/custom-fields/categories", "create_field_category", TagFields, "Kategorie für eigene Felder anlegen", "/Settings/Fields", "Category").Needs(P.CustomFieldsManageEdit).Hide("id").Require("name"),
        Page("PUT", "/custom-fields/categories/{id}", "rename_field_category", TagFields, "Kategorie für eigene Felder umbenennen", "/Settings/Fields", "Category").Needs(P.CustomFieldsManageEdit).Require("name"),
        Page("DELETE", "/custom-fields/categories/{id}", "delete_field_category", TagFields, "Kategorie für eigene Felder löschen, die Felder bleiben", "/Settings/Fields", "DeleteCategory").Needs(P.CustomFieldsManageDelete).Risky(),
        Page("POST", "/custom-fields/test-script", "test_field_script", TagFields, "Skript eines eigenen Felds auf einem Gerät ausprobieren", "/Settings/Fields", "TestScript").Needs(P.CustomFieldsScripts).Risky(),
        Page("PUT", "/field-values", "set_field_value", TagFields, "Wert eines eigenen Felds setzen, leer = entfernen", "/Settings/FieldValue").Require("scope").OneOf("scope", "customer", "site", "device").About("targetId", "Id des Kunden, Standorts oder Geräts."),
        Page("PUT", "/field-values/bulk", "set_field_values", TagFields, "Wert eines eigenen Felds an vielen Geräten setzen", "/Settings/FieldValue", "Bulk"),
        Page("GET", "/field-values/history", "field_value_history", TagFields, "Frühere Werte eines eigenen Felds", "/Settings/FieldValue", "History").Require("scope").OneOf("scope", "customer", "site", "device").About("targetId", "Id des Kunden, Standorts oder Geräts."),
        Page("GET", "/field-values/fields", "settable_fields", TagFields, "Eigene Felder, die du an Geräten setzen darfst", "/Settings/FieldValue", "Fields"),
        Page("POST", "/field-values/import/check", "check_field_import", TagFields, "Werte aus einer CSV-Datei prüfen, ohne sie zu übernehmen", "/Settings/FieldValue", "ImportCheck"),
        Page("POST", "/field-values/import", "import_field_values", TagFields, "Werte aus einer CSV-Datei übernehmen", "/Settings/FieldValue", "Import").Risky(),

        // ---- Tags ----
        Page("GET", "/tags", "list_tags", TagTags, "Alle Tags mit Farbe und Verwendung", "/Settings/Tags", "List").Needs(P.TagsManageView),
        Page("PUT", "/tags", "save_tag", TagTags, "Tag anlegen, umbenennen oder zuordnen", "/Settings/Tags", "Save").Needs(P.TagsManageEdit),
        Page("DELETE", "/tags", "delete_tags", TagTags, "Tags überall entfernen", "/Settings/Tags", "Delete").Needs(P.TagsManageDelete).Risky(),
        Route("PUT", "/tags/color", "set_tag_color", TagTags, "Farbe eines Tags ändern", "/api/tags/color").Needs(P.TagsManageEdit),

        // ---- Wartungsfenster ----
        Page("GET", "/maintenance-windows", "list_all_maintenance_windows", TagWindows, "Alle Wartungen mit Zeitraum, Herkunft und Status", "/Maintenances/Index", "List").Needs(P.DevicesViewMaintenance).Hide("kind", "id"),
        Page("GET", "/maintenance-windows/{window}", "get_maintenance_window", TagWindows, "Eine Wartung mit allen betroffenen Geräten", "/Maintenances/Index", "One").Needs(P.DevicesViewMaintenance),
        Page("GET", "/maintenance-windows/export", "export_maintenance_windows", TagWindows, "Alle Wartungen als CSV-Datei", "/Maintenances/Index", "Export").Needs(P.DevicesViewMaintenance).Hide("kind", "id").File(),
        Page("GET", "/maintenance-windows/{kind}/{id}", "list_maintenance_windows", TagWindows, "Wartungen eines Kunden, Standorts oder Geräts", "/Maintenances/Index", "List").Needs(P.DevicesViewMaintenance).OneOf("kind", WindowKinds),
        Window(Page("POST", "/maintenance-windows/{kind}/{id}", "create_maintenance_window", TagWindows, "Wartung für einen Kunden, Standort oder ein Gerät anlegen", "/Maintenances/Index", "Create").Needs(P.Any.DevicesMaintenance)).OneOf("kind", WindowKinds).Hide("devices").Require("name"),
        Window(Page("POST", "/maintenance-windows", "create_devices_maintenance_window", TagWindows, "Wartung für mehrere bestimmte Geräte anlegen", "/Maintenances/Index", "Create").Needs(P.Any.DevicesMaintenance)).Hide("kind", "id").Require("name", "devices").About("devices", "Ids der Geräte und Netzwerkgeräte, mit Komma getrennt."),
        Window(Page("PUT", "/maintenance-windows/{window}", "update_maintenance_window", TagWindows, "Wartung ändern", "/Maintenances/Index", "Save").Needs(P.Any.DevicesMaintenance)).Require("name").Hint("Ohne Angaben zum Zeitraum bleiben die Zeiten, wie sie sind. Sonst ersetzen sie die bisherigen ganz."),
        Page("PUT", "/maintenance-windows/{window}/enabled", "toggle_maintenance_window", TagWindows, "Wartung ein- oder ausschalten", "/Maintenances/Index", "Toggle").Needs(P.Any.DevicesMaintenance),
        Page("DELETE", "/maintenance-windows/{window}", "delete_maintenance_window", TagWindows, "Wartung löschen", "/Maintenances/Index", "Delete").Needs(P.DevicesMaintenanceDelete).Risky(),
        Page("DELETE", "/maintenance-windows/{window}/devices/{device}", "leave_maintenance_window", TagWindows, "Ein Gerät aus einer Wartung nehmen, für die anderen gilt sie weiter", "/Maintenances/Index", "Leave").Needs(P.DevicesMaintenanceExempt),
        Page("PUT", "/maintenance-windows/{window}/devices/{device}", "join_maintenance_window", TagWindows, "Ein herausgenommenes Gerät wieder in die Wartung aufnehmen", "/Maintenances/Index", "Join").Needs(P.DevicesMaintenanceExempt),

        Net("GET", "", "list_extra_networks", "Zusätzliche Netze, die an einem Gerät, Standort oder Kunden gelten", "/").Needs(P.Any.VpnNetwork),
        Net("POST", "", "add_extra_networks", "Zusätzliche Netze eintragen", "/add").Require("text").About("text", "Ein Netz je Zeile, dahinter auf Wunsch eine Beschreibung: „10.20.0.0/24 Lager“."),
        Net("DELETE", "", "remove_extra_network", "Zusätzliches Netz entfernen", "/remove").Hide("on").Require("net").Risky(),
        Net("PUT", "/enabled", "toggle_extra_network", "Netz von Kunde oder Standort hier aus- oder einschalten", "/toggle").Require("net", "on"),
        Route("GET", "/extra-networks/device/{id}/check", "check_extra_networks", TagNets, "Prüfen, ob ein Gerät seine zusätzlichen Netze erreicht", "/api/networks/{scope}/{id:guid}/check").With("scope", "device").About("nets", "Nur diese Netze, mit Komma getrennt."),
    ];

    private const string TagList = "Alle Tags, die gelten sollen. Eine leere Liste entfernt alle.";
    private static readonly string[] WindowKinds = ["customer", "site", "device", "network"];

    private static Operation Window(Operation op) => op.OneOf("type", [.. Customers.MaintenanceWindows.Kinds.Select(k => k.Key)])
        .About("type", "once = einmalig, daily = täglich, weekly = wöchentlich, monthly = monatlich, standby = Hot Standby, endet je Gerät, sobald es nach einer Abwesenheit wieder online ist.")
        .About("from", "Nur einmalig: Beginn in Ortszeit, zum Beispiel 2027-01-10T22:00. Leer = jetzt.").About("to", "Nur einmalig: Ende in Ortszeit. Leer = bis auf Weiteres.")
        .About("days", "Nur wöchentlich, Wochentage als Summe: Montag 1, Dienstag 2, Mittwoch 4, Donnerstag 8, Freitag 16, Samstag 32, Sonntag 64.").About("day", "Nur monatlich: Tag im Monat, 1 bis 28.")
        .About("start", "Täglich, wöchentlich und monatlich: Uhrzeit in der Ortszeit des Geräts, zum Beispiel 22:00.").About("minutes", "Täglich, wöchentlich und monatlich: Dauer in Minuten.")
        .About("onlyAlarms", "true = nur keine Alarme (Vorgabe), false = auch die Checks pausieren.");
}
