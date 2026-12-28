using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string Infra = "/Infrastructure/Index", LocalGroups = "/Infrastructure/Groups", TagInventory = "Inventar", TagSearch = "Suche", TagLocalGroups = "Lokale Gruppen", TagMap = "Karte und Topologie";

    private static Operation Groups(string method, string path, string id, string summary, string handler) => Page(method, "/local-groups" + path, id, TagLocalGroups, summary, LocalGroups, handler).Needs(P.Any.LocalGroupsManage);

    private static IEnumerable<Operation> ForInventory() =>
    [
        Query("/inventory", "list_inventory_sections", TagInventory, "Alle Bereiche des Inventars", ApiQueries.SectionsAsync),
        Page("GET", "/inventory/{section}", "inventory_rows", TagInventory, "Ein Bereich des Inventars je Gerät, zum Beispiel hardware oder network", Infra, "Rows").Needs(P.Any.DevicesView).Hint(SectionHint),
        Page("GET", "/inventory/{section}/groups", "inventory_groups", TagInventory, "Ein Bereich des Inventars zusammengefasst, zum Beispiel software oder services", Infra, "Groups").Needs(P.Any.DevicesView).Optional("desc", "p", "per").Hint(SectionHint),
        Page("GET", "/inventory/{section}/devices", "inventory_devices", TagInventory, "Geräte hinter einer Zeile, zum Beispiel alle mit einem Programm", Infra, "Devices").Needs(P.Any.DevicesView).Require("key").About("key", "„key“ einer Zeile aus inventory_groups.").About("sub", "Hersteller des Programms, „sub“ aus inventory_groups. Ohne ihn kommen die Geräte mit diesem Programm von jedem Hersteller.").Hint(SectionHint),
        Page("GET", "/inventory/{section}/detail/{id}", "inventory_detail", TagInventory, "Einzelheiten eines Eintrags auf einem Gerät", Infra, "Detail").Needs(P.Any.DevicesView).About("id", "Id des Geräts.").About("sub", "Hersteller des Programms, „sub“ aus inventory_groups. Fehlt er, zählt jeder.").About("text", "Version des Programms. Fehlt sie, zählt jede."),
        Page("GET", "/compare", "compare_devices", TagInventory, "Zwei Geräte vergleichen: Hardware, Programme, Dienste und mehr", "/Compare").Needs(P.DevicesViewCompare).Show<Pages.CompareModel>(m => m.Data).Require("a", "b").About("a", "Id des ersten Geräts.").About("b", "Id des zweiten Geräts."),
        Page("GET", "/admin-passwords/{id}", "admin_password_state", TagInventory, "Stand des Admin-Kennworts eines Geräts, ohne das Kennwort", Infra, "PasswordState").Needs(P.AdminPasswordsViewCurrent),
        Page("POST", "/admin-passwords/{id}/rotate", "rotate_admin_password", TagInventory, "Admin-Kennwort eines Geräts jetzt wechseln", Infra, "PasswordRotate").Needs(P.AdminPasswordsRotateChange).Risky(),
        Page("GET", "/admin-passwords/archive", "admin_password_archive", TagInventory, "Archiv der Admin-Kennwörter entfernter Geräte, ohne die Kennwörter", "/Infrastructure/PasswordArchive").Needs(P.AdminPasswordsViewArchive).Show<Pages.Infrastructure.PasswordArchiveModel>(m => m.Rows),
        Page("DELETE", "/admin-passwords/archive/{id}", "delete_archived_admin_password", TagInventory, "Admin-Kennwort endgültig aus dem Archiv löschen", "/Infrastructure/PasswordArchive", "Delete").Needs(P.AdminPasswordsRotateDelete).Risky(),
        Page("GET", "/bitlocker/archive", "bitlocker_archive", TagInventory, "Archiv der BitLocker-Schlüssel, ohne die Schlüssel", "/Infrastructure/BitLockerArchive").Needs(P.BitLockerViewList).Show<Pages.Infrastructure.BitLockerArchiveModel>(m => m.Rows),
        Page("DELETE", "/bitlocker/archive/{id}", "delete_archived_bitlocker_key", TagInventory, "BitLocker-Schlüssel endgültig aus dem Archiv löschen", "/Infrastructure/BitLockerArchive", "Delete").Needs(P.BitLockerManageForget).Risky(),

        Page("GET", "/inventory/search", "search_inventory", TagSearch, "Im Inventar aller Geräte suchen: Programme, Dienste, Dateien, Freigaben und mehr", "/Infrastructure/Search", "Find").Needs(P.DevicesViewInventorysearch).Require("q").Optional("all"),
        Route("GET", "/search", "search", TagSearch, "Überall suchen: Geräte, Kunden, Ansprechpartner, Checks, Einstellungen und CVEs", "/api/search").Require("q").Hide("stage").About("area", "Nur in einem Bereich suchen, siehe search_areas."),
        Route("GET", "/search/areas", "search_areas", TagSearch, "Bereiche der Suche", "/api/search/areas"),

        Route("GET", "/topology", "get_topology", TagMap, "Topologie: Kunden, Standorte, Router, Netze und Geräte", "/api/topology").Needs(P.DevicesViewTopology),
        Route("GET", "/map", "get_map", TagMap, "Standorte und Geräte auf der Weltkarte", "/api/map").Needs(P.DevicesViewMap),
        Route("GET", "/map/search", "search_place", TagMap, "Ort oder Adresse suchen", "/api/map/search").Require("q"),
        Route("GET", "/map/near", "place_near", TagMap, "Ort in der Nähe von Koordinaten", "/api/map/near"),
        Route("PUT", "/map/pin", "set_map_pin", TagMap, "Ort eines Standorts oder Geräts auf der Karte setzen", "/api/map/pin"),

        Groups("GET", "", "list_local_groups", "Alle lokalen Gruppen der Geräte", "Groups").Needs(P.LocalGroupsManageView),
        Groups("GET", "/members", "local_group_members", "Mitglieder einer lokalen Gruppe auf allen Geräten", "Members").Needs(P.LocalGroupsManageView).Require("key").About("key", "„key“ einer Gruppe aus list_local_groups."),
        Groups("GET", "/devices/{device}", "device_local_groups", "Lokale Gruppen eines Geräts mit Mitgliedern", "Data").Needs(P.LocalGroupsManageView),
        Groups("GET", "/devices/{device}/accounts", "device_accounts", "Konten, die sich auf einem Gerät in Gruppen aufnehmen lassen", "Accounts").Needs(P.LocalGroupsManageView),
        Groups("POST", "/devices/{device}/members", "change_group_members", "Mitglieder einer lokalen Gruppe hinzufügen oder entfernen", "Member").Needs(P.LocalGroupsManageMembers).Risky().About("group", "SID der Gruppe.").About("names", "Konten, die hinzukommen.").About("sid", "SID des Kontos, das entfernt wird.").About("sure", "true bestätigt, wenn das letzte Admin-Konto betroffen ist."),
        Groups("POST", "/devices/{device}", "change_local_group", "Lokale Gruppe anlegen, ändern oder löschen", "Group").Needs(P.LocalGroupsManageMembers).Require("op").OneOf("op", "create", "edit", "delete").Risky(),
        Groups("POST", "/devices/{device}/check", "check_local_groups", "Vorgaben für lokale Gruppen auf einem Gerät jetzt prüfen", "Check").Needs(P.LocalGroupsManageRules),
        Groups("GET", "/targets", "local_group_targets", "Wo Vorgaben für lokale Gruppen gelten", "Targets").Needs(P.LocalGroupsManageRules),
        Groups("GET", "/rule", "get_local_group_rule", "Vorgabe für lokale Gruppen einer Ebene", "Rule").Needs(P.LocalGroupsManageView).Require("level").OneOf("level", RuleLevels),
        Groups("PUT", "/rule", "set_local_group_rule", "Vorgabe für lokale Gruppen einer Ebene ändern", "Save").Needs(P.LocalGroupsManageRules).Require("level").OneOf("level", RuleLevels).Hide("seen").About("rule", "Vorgabe wie in get_local_group_rule.").Risky(),
    ];

    private const string SectionHint = "Welche Bereiche es gibt und ob sie je Gerät oder zusammengefasst sind, zeigt list_inventory_sections.";
    private static readonly string[] RuleLevels = ["all", "customer", "site", "rule", "device"];
}
