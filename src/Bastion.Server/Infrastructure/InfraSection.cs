using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Infrastructure;

/// <summary>Ein Bereich der Seite „Inventar“ (ab 0.56.0).</summary>
/// <param name="Permission">Nötig zusätzlich zu <see cref="Permissions.DevicesViewInventory"/>, je Kunde geprüft.</param>
/// <param name="Grouped">true: Einträge wie Programme oder Dienste mit den Geräten darunter; false: eine Zeile je Gerät (oder Laufwerk).</param>
/// <param name="Group">Überschrift im Menü links, eine aus <see cref="SystemAreas.Groups"/> (ab 0.71.0).</param>
/// <param name="Area">Zeilen und Spalten kommen aus dieser Beschreibung (ab 0.71.0), null = der Bereich hat seine eigene Form.</param>
public sealed record InfraSection(string Key, string Title, string Text, string Permission, bool Grouped, string Icon, string Group = SystemAreas.Device, SystemArea? Area = null)
{
    private static readonly InfraSection[] Own =
    [
        new("software", "Software", "Installierte Programme aller Geräte. Ein Klick auf eine Zeile zeigt Versionen und Geräte.", Permissions.SoftwareView, true, "M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9", SystemAreas.Programs),
        new("hardware", "Hardware", "Arbeitsspeicher, Speicherplatz, Prozessor und Modell je Gerät.", Permissions.DevicesViewHardware, false, "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4", SystemAreas.Device),
        new("support", "Support-Ende", "Wie lange Windows und Linux auf den Geräten noch Updates bekommen, je Ausgabe. Unbekanntes bleibt unbekannt.", Permissions.DevicesViewAge, false, "M5 5h14v15H5zM5 10h14M9 3v4M15 3v4M9.5 15l2 2 3.5-3.5", SystemAreas.Device),
        new("age", "Gerätealter", "Welche Geräte bald ausgetauscht werden sollten. Das Alter schätzt Bastion aus Prozessor und BIOS-Datum, ein Kaufdatum nennt kein Gerät. Virtuelle Maschinen fehlen hier.", Permissions.DevicesViewAge, false, "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18zM12 7v5l3 2", SystemAreas.Device),
        new("bitlocker", "BitLocker", "Schutz aller Laufwerke je Gerät. „Anzeigen“ öffnet Schlüssel und Aktionen.", Permissions.BitLockerViewList, false, "M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3M12 15v2", SystemAreas.Security),
        new("passwords", "Admin-Kennwörter", "Stand aller Geräte. Ein Kennwort zeigt Bastion erst nach dem Klick auf das Auge.", Permissions.AdminPasswordsViewCurrent, false, "M15 7a4 4 0 1 1-3.9 4.9L4 19v2h3v-2h2v-2h2l1.1-1.1A4 4 0 0 1 15 7zM16 9h.01", SystemAreas.Security),
        new("groups", "Lokale Gruppen", "Alle lokalen Gruppen der Geräte. Ein Klick auf eine Zeile zeigt, wer auf welchem Gerät darin steht.", Permissions.LocalGroupsManageView, false, "M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21a7 7 0 0 1 11-5.7M15 18l2 2 4-4", SystemAreas.People),
        new("services", "Dienste", "Dienste aller Geräte. Ein Klick auf eine Zeile zeigt die Geräte mit Status und Starttyp.", Permissions.ServicesView, true, "M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01M12 8h4M12 16h4", SystemAreas.Programs),
        new("network", "Netzwerk", "Adressen, Gateway und DNS der Netzwerkkarte, über die das Gerät ins Netz geht.", Permissions.DevicesViewNetwork, false, "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4", SystemAreas.Network),
        new("certificates", "Zertifikate", "Zertifikate der Geräte mit Ablaufdatum, ohne private Schlüssel. Windows: Computer-Speicher, Linux: die üblichen Ordner von Webserver und Mail, Mac: System-Schlüsselbund.", Permissions.ServicesViewCertificates, false, "M5 3h14v11H5zM8 7h8M8 10h5M9 14v7l3-2 3 2v-7", SystemAreas.Security),
        new("shares", "Freigaben", "Freigegebene Ordner aller Geräte.", Permissions.ServicesViewShares, false, "M3 6h6l2 2h10v11H3zM8 13h8M13 10l3 3-3 3", SystemAreas.Network),
        new("printers", "Drucker", "Eingerichtete Drucker aller Geräte mit Treiber und Anschluss.", Permissions.ServicesViewPrinters, false, "M7 8V3h10v5M5 8h14v8h-2M7 16H5V8M7 13h10v8H7z", SystemAreas.Device),
        new("roles", "Rollen & Features", "Installierte Rollen und Features der Windows-Server. Ein Klick auf eine Zeile zeigt die Server.", Permissions.RolesView, true, "M4 6h6v6H4zM14 6h6v6h-6zM4 16h16v4H4z", SystemAreas.Server),
        new("rustdesk", "RustDesk", "Geräte mit RustDesk, ihre ID und ihr Passwort. Jede Anzeige eines Passworts steht im Activity Feed.", Permissions.RustDeskPasswords, false, "M3 5h18v11H3zM8 20h8M12 16v4M9 10.5h6M13 8.5l2 2-2 2", SystemAreas.Programs),
    ];

    /// <summary>Nach Gruppen sortiert, darin zuerst die mit eigener Form.</summary>
    public static readonly IReadOnlyList<InfraSection> All =
        [.. Own.Concat(SystemAreas.All.Select(a => new InfraSection(a.Key, a.Title, a.Text, AreaRights.For(a.Kind), false, a.Icon, a.Group, a))).OrderBy(s => SystemAreas.Groups.ToList().IndexOf(s.Group))];

    public static InfraSection? Find(string? key) => All.FirstOrDefault(s => s.Key == key);

    public bool Allowed(EffectiveAccess access) => access.HasAny(Permissions.DevicesViewInventory) && access.HasAny(Permission);
}
