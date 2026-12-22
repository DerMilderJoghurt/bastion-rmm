using Bastion.Server.Users;

namespace Bastion.Server.Infrastructure;

/// <summary>Ein Bereich der Seite „Infrastruktur“ (ab 0.56.0).</summary>
/// <param name="Permission">Nötig zusätzlich zu <see cref="Permissions.DevicesView"/>, je Kunde geprüft.</param>
/// <param name="Grouped">true: Einträge wie Programme oder Dienste mit den Geräten darunter; false: eine Zeile je Gerät (oder Laufwerk).</param>
public sealed record InfraSection(string Key, string Title, string Text, string Permission, bool Grouped, string Icon)
{
    public static readonly IReadOnlyList<InfraSection> All =
    [
        new("software", "Software", "Installierte Programme aller Geräte. Ein Klick auf eine Zeile zeigt Versionen und Geräte.", Permissions.SoftwareView, true, "M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9"),
        new("hardware", "Hardware", "Arbeitsspeicher, Speicherplatz, Prozessor und Modell je Gerät.", Permissions.DevicesView, false, "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4"),
        new("bitlocker", "BitLocker", "Schutz je Laufwerk und ob ein Wiederherstellungsschlüssel in Bastion liegt.", Permissions.BitLockerView, false, "M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3M12 15v2"),
        new("services", "Dienste", "Dienste aller Geräte. Ein Klick auf eine Zeile zeigt die Geräte mit Status und Starttyp.", Permissions.ServicesView, true, "M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01M12 8h4M12 16h4"),
        new("network", "Netzwerk", "Adressen, Gateway und DNS der Netzwerkkarte, über die das Gerät ins Netz geht.", Permissions.DevicesView, false, "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4"),
        new("roles", "Rollen & Features", "Installierte Rollen und Features der Windows-Server. Ein Klick auf eine Zeile zeigt die Server.", Permissions.RolesView, true, "M4 6h6v6H4zM14 6h6v6h-6zM4 16h16v4H4z"),
    ];

    public static InfraSection? Find(string? key) => All.FirstOrDefault(s => s.Key == key);

    public bool Allowed(EffectiveAccess access) => access.HasAny(Permissions.DevicesView) && access.HasAny(Permission);
}
