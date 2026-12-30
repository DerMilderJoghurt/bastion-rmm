using Bastion.Server.Blocks;
using Bastion.Server.Data;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private static Operation Baseline(string method, string path, string id, string summary, string handler)
        => Page(method, "/baselines" + path, id, "Vorgaben", summary, "/Baselines/Index", handler).Needs(method == "GET" ? P.BaselinesView : P.BaselinesEdit);

    private static Operation BaselineFields(Operation op) => op.OneOf("block", [.. BlockCatalog.All.Where(b => b.Holds).Select(b => b.Key)]).About("block", "Art der Vorgabe, steht mit ihren Eingaben in list_baseline_choices („blocks“). Lässt sich danach nicht mehr ändern.")
        .OneOf("level", BaselineEntity.Off, BaselineEntity.Report, BaselineEntity.Enforce).About("level", "off = aus, report = nachsehen und melden, enforce = Abweichungen richtigstellen. Neue am besten erst mit report beginnen.")
        .About("values", "Werte je Eingabe der Art, zum Beispiel {\"dienste\":{\"mode\":\"fixed\",\"value\":\"Spooler\"}}. Kennwörter kommen nie zurück, was fehlt, bleibt wie gespeichert.").About("assignments", "Ids der Zuweisungen aus list_baseline_choices („targets“). Eine leere Liste entfernt alle.");

    private static IEnumerable<Operation> ForBaselines() =>
    [
        Baseline("GET", "", "list_baselines", "Vorgaben (Sollzustand für Geräte) mit Stufe, Zuweisungen und wie viele Geräte stimmen oder abweichen", "List"),
        Baseline("GET", "/choices", "list_baseline_choices", "Was beim Anlegen einer Vorgabe zur Wahl steht: Arten mit ihren Eingaben und Zuweisungen", "Choices"),
        Baseline("GET", "/report", "baseline_report", "Bericht je Kunde: wie viele Vorgaben erfüllt sind und welche Geräte abweichen", "Report").About("customer", "Nur dieser Kunde, leer = alle."),
        Baseline("GET", "/report/file", "download_baseline_report", "Den Bericht zu den Vorgaben als CSV-Tabelle", "ReportFile").About("customer", "Nur dieser Kunde, leer = alle.").File(),
        Baseline("GET", "/devices/{device}", "list_device_baselines", "Welche Vorgaben auf einem Gerät gelten, welche Zuweisung gewinnt und was abweicht", "Device"),
        Baseline("GET", "/{id}", "get_baseline", "Eine Vorgabe mit ihren Werten und dem Stand jedes Geräts", "One"),
        BaselineFields(Baseline("POST", "", "create_baseline", "Vorgabe anlegen", "Save")).Hide("baseline").Require("name", "block").Risky().Hint("Mit „enforce“ ändert Bastion Einstellungen auf allen passenden Geräten, dazu braucht es auch das Recht der Art."),
        BaselineFields(Baseline("PUT", "/{baseline}", "update_baseline", "Vorgabe ändern", "Save")).Into<Guid>("baseline", "baseline").Risky().Hint("Was fehlt, bleibt wie gespeichert."),
        Baseline("PUT", "/level", "set_baseline_level", "Stufe von Vorgaben ändern", "Level").Require("ids", "level").OneOf("level", BaselineEntity.Off, BaselineEntity.Report, BaselineEntity.Enforce).About("ids", "Ids der Vorgaben, mit Komma getrennt.").Risky().Hint("„off“ stellt zurück, was Bastion geändert hat, „enforce“ greift in die Geräte ein."),
        Baseline("POST", "/check", "check_baselines", "Sofort nachsehen, ob Vorgaben noch stimmen", "Check").About("ids", "Ids der Vorgaben, mit Komma getrennt. Leer = alle eines Geräts.").About("device", "Nur auf diesem Gerät."),
        Baseline("DELETE", "", "delete_baselines", "Vorgaben löschen, die Geräte bekommen ihre alten Werte zurück", "Delete").Require("ids").About("ids", "Ids der Vorgaben, mit Komma getrennt.").Risky(),
    ];
}
