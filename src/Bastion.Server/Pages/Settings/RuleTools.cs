namespace Bastion.Server.Pages.Settings;

/// <summary>Reiter „Eigene Regeln“ (ab 0.97.2): Werkzeuge über der Liste und das Fenster hinter „+ Eigene Regel“.</summary>
/// <param name="Tags">Kunden-Tags für den Filter.</param>
/// <param name="DeviceHint">Wo man die Regel an einem Gerät anlegt.</param>
/// <param name="Levels">Ebenen: customer, site, device, network, assignment.</param>
public sealed record RuleTools(IReadOnlyList<string> Tags, string DeviceHint, params string[] Levels)
{
    public static readonly string[] Usual = ["customer", "site", "device", "assignment"];
    public static readonly string[] WithNetwork = ["customer", "site", "device", "network", "assignment"];

    public static string Label(string level) => level switch { "site" => "Standorte", "device" => "Geräte", "network" => "Netzwerkgeräte", "assignment" => "Zuweisungen", _ => "Kunden" };
    public static string One(string level) => level switch { "site" => "Standort", "device" => "Gerät", "network" => "Netzwerkgerät", "assignment" => "Zuweisung", _ => "Kunde" };
}
