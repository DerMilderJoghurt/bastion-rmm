namespace Bastion.Server.Api;

/// <summary>Erklärungen zu Angaben, die bei vielen Funktionen gleich heißen.</summary>
public static class ApiWords
{
    public static readonly IReadOnlyDictionary<string, string> About = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["customer"] = "Id des Kunden.",
        ["customerId"] = "Id des Kunden.",
        ["site"] = "Id des Standorts.",
        ["siteId"] = "Id des Standorts.",
        ["device"] = "Id des Geräts.",
        ["agent"] = "Id des Geräts.",
        ["check"] = "Id des Checks.",
        ["q"] = "Suchtext.",
        ["tag"] = "Name des Tags.",
        ["until"] = "Ende, wenn „hours“ -2 ist.",
        ["note"] = "Notiz, frei wählbar.",
        ["reason"] = "Grund, steht im Activity Feed.",
        ["ids"] = "Ids der Einträge.",
        ["on"] = "true = einschalten, false = ausschalten.",
        ["hours"] = "Zeitraum in Stunden.",
        ["platform"] = "Betriebssystem: windows, linux, macos oder freebsd.",
        ["node"] = "Name des Proxmox-Knotens.",
        ["name"] = "Name.",
        ["level"] = "Ebene: global, customer, site oder device.",
        ["target"] = "Id des Kunden, Standorts oder Geräts. Bei der Ebene global leer.",
    };
}
