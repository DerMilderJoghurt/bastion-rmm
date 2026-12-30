using Bastion.Server.Credentials;
using Bastion.Server.Remote;
using P = Bastion.Server.Users.Permissions;

namespace Bastion.Server.Api;

public static partial class Operations
{
    private static Operation Credential(string method, string path, string id, string summary, string handler) => Page(method, "/credentials" + path, id, "Gespeicherte Zugänge", summary, "/Credentials/Index", handler);

    /// <summary>Kennwörter und Schlüssel nimmt nur die Oberfläche an, damit sie nicht in Skripten und Gesprächen mit einer KI landen.</summary>
    private static Operation CredentialFields(Operation op) => op.Needs(P.CredentialsEdit).Hide("password", "key", "passphrase", "clear").OneOf("kind", ConnectModes.Ssh, ConnectModes.Rdp).OneOf("applies", CredentialRules.All, CredentialRules.Domain, CredentialRules.Local)
        .About("host", "Festes Ziel als IPv4-Adresse, zum Beispiel ein Switch ohne Agent. „auto“ = die Adresse des Geräts aus dem Inventar.").About("applies", "Welche Geräte den Zugang erben: all, domain = nur in der Domäne, local = nur ohne Domäne.")
        .About("users", "Ids der Benutzer, die ihn benutzen dürfen, mit Komma getrennt. „all“ = alle mit dem Recht.").About("expires", "JJJJ-MM-TT, „-“ = läuft nicht ab.");

    private static IEnumerable<Operation> ForCredentials() =>
    [
        Credential("GET", "", "list_credentials", "Gespeicherte Zugänge für SSH und RDP mit Herkunft, Zahl der Geräte, Ablauf und letzter Benutzung. Kennwörter stehen nie dabei.", "List").Needs(P.CredentialsView)
            .OneOf("scope", CredentialRules.Customer, CredentialRules.Site, CredentialRules.Device).About("scope", "Leer = alle. Sonst nur die an einem Kunden, Standort oder Gerät, geerbte eingeschlossen.").About("place", "Id des Kunden, Standorts oder Geräts."),
        Credential("GET", "/{credential}/devices", "list_credential_devices", "Für welche Geräte ein gespeicherter Zugang gilt", "Devices").Needs(P.CredentialsView),
        CredentialFields(Credential("POST", "", "create_credential", "Zugang für SSH oder RDP anlegen", "Save")).Hide("credential").Require("scope", "place", "kind", "user").OneOf("scope", CredentialRules.Customer, CredentialRules.Site, CredentialRules.Device)
            .About("place", "Id des Kunden, Standorts oder Geräts.").Hint("Kennwort und Schlüssel trägt danach ein Mensch in der Oberfläche ein."),
        CredentialFields(Credential("PUT", "/{credential}", "update_credential", "Zugang für SSH oder RDP ändern", "Save")).Hide("scope", "place").Hint("Was fehlt, bleibt wie gespeichert. Kennwort und Schlüssel ändert nur die Oberfläche."),
        Credential("DELETE", "/{credential}", "delete_credential", "Zugang löschen. Er fehlt dann beim Verbinden an allen Geräten, die ihn geerbt haben.", "Delete").Needs(P.CredentialsDelete).Risky(),
        Credential("PUT", "/{credential}/hidden", "hide_credential", "Einen geerbten Zugang an einem Standort oder Gerät ausblenden oder wieder zeigen", "Hide").Needs(P.CredentialsEdit).OneOf("scope", CredentialRules.Site, CredentialRules.Device).Require("scope", "place", "hide")
            .About("place", "Id des Standorts oder Geräts.").About("hide", "true = ausblenden, false = wieder zeigen."),
        Credential("POST", "/{credential}/test", "test_credential", "Mit einem Zugang an einem Gerät anmelden, genau ein Versuch", "Test").Needs(P.CredentialsUse).Hide("given").Require("device").About("device", "Id des Geräts, über das getestet wird. Es muss online sein.").Risky()
            .Hint("Zugänge mit Bestätigung lassen sich nur in der Oberfläche testen."),
    ];
}
