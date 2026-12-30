using Bastion.Server.Microsoft365;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private const string TagM365 = "Microsoft 365", M365Page = "/M365/Details";

    private static Operation AtTenant(string method, string path, string id, string summary, string handler) => Page(method, "/customers/{id}" + path, id, TagM365, summary, Customer, handler);

    private static IEnumerable<Operation> ForMicrosoft365() =>
    [
        Query("/m365", "list_m365", TagM365, "Alle verbundenen Microsoft 365, auf Wunsch eines Kunden", ApiQueries.M365Async).Needs(P.M365View),
        Page("GET", "/m365/{id}", "get_m365", TagM365, "Ein Microsoft 365 mit dem Wichtigsten aus jedem Bereich", M365Page, "State").Needs(P.M365View),
        Page("GET", "/m365/{id}/areas/{area}", "m365_area", TagM365, "Ein Bereich eines Microsoft 365 mit allem, was Bastion zuletzt gelesen hat", M365Page, "Area").Needs(P.M365View).OneOf("area", [.. M365Areas.All.Select(a => a.Key)])
            .About("area", "users = Benutzer, Gruppen und Admin-Rollen, security = Mehrfaktor, Regeln, Risiken und Bewertung, licenses = Lizenzen und Abos, mailboxes = Postfächer und Weiterleitungen, storage = OneDrive, SharePoint und Teams, devices = Geräte aus Entra und Intune, apps = Apps mit Rechten und Schlüsseln, health = Störungen und Ankündigungen, domains = Domains mit SPF, DKIM und DMARC."),
        AtTenant("POST", "/m365", "connect_m365", "Microsoft 365 eines Kunden mit einer von Hand angelegten App verbinden", "M365ByHand").Needs(P.M365Connect).Hide("tenant").Require("directory", "app", "secret").M365Secret(),
        AtTenant("PUT", "/m365/{tenant}/connection", "reconnect_m365", "Verbindung eines Microsoft 365 mit einem neuen Geheimnis erneuern", "M365ByHand").Needs(P.M365Connect).Require("directory", "app", "secret").M365Secret(),
        AtTenant("PUT", "/m365/{tenant}", "update_m365", "Microsoft 365 umbenennen oder ändern, wie oft Bastion es liest", "M365Edit").Needs(P.M365Connect).About("hours", "Alle so viele Stunden neu lesen: 1, 3, 6, 12 oder 24."),
        AtTenant("POST", "/m365/{tenant}/read", "read_m365", "Microsoft 365 jetzt neu lesen", "M365Read").Needs(P.M365Read),
        AtTenant("DELETE", "/m365/{tenant}", "disconnect_m365", "Microsoft 365 trennen, alles Gelesene und seine Checks verschwinden", "M365Disconnect").Needs(P.M365Disconnect).Risky()
            .Hint("Beim Kunden ändert sich nichts. Seine App „Bastion RMM (nur lesen)“ muss dort jemand von Hand löschen."),
        .. ChecksOf("m365", M365Page, "m365_", "Microsoft-365-Tenant", packages: false),
    ];

    private static Operation M365Secret(this Operation o) => o.About("directory", "Verzeichnis-ID (Mandant) des Kunden.").About("app", "Anwendungs-ID (Client) der App.").About("secret", "Wert des Geheimnisses. Bastion speichert ihn verschlüsselt und gibt ihn nie heraus.")
        .About("until", "Bis wann das Geheimnis gilt, zum Beispiel 2027-12-31.").About("exchange", "true = auch Weiterleitungen aus Exchange lesen. Dafür braucht die App die Rolle „Globaler Leser“.");
}
