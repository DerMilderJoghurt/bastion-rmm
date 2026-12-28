using System.Text.Json;
using Bastion.Server.ServerRoles;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Infrastructure;

/// <summary>Ein Bereich im Reiter „System“ am Gerät.</summary>
/// <param name="Columns">null = eigene Form in js/system.js.</param>
public sealed record SystemMenuItem(string Kind, string Key, string Title, string Group, string Text, string Icon, string None, IReadOnlyList<AreaColumn>? Columns);

/// <summary>Alle Bereiche des Reiters „System“ nach Gruppen (ab 0.71.0): die mit eigener Form und alle aus <see cref="SystemAreas"/>.</summary>
public static class SystemMenu
{
    /// <summary>Zeigt nicht mehr der Reiter „System“, sondern der Eintrag „Backup“ unter „Serverrollen“ (ab 0.102.0). Im Inventar und in der API bleiben sie.</summary>
    public static readonly string[] Moved = [BackupAreas.Jobs, BackupAreas.Runs, BackupAreas.Space];
    /// <summary>Diese Bereiche zeigt „Serverrollen“ ausführlicher (ab 0.104.0, 0.105.0): Bereich und Schlüssel des Eintrags. Meldet das Gerät den Dienst nicht, etwa mit einem älteren Agent, bleiben sie unter „System“.</summary>
    public static readonly IReadOnlyDictionary<string, string> Services = new Dictionary<string, string> { ["sys.sql"] = "mssql", ["sys.websites"] = "web", ["sys.exchange"] = "exchange", ["sys.domain"] = "ad", ["sys.stale"] = "ad", ["sys.dhcp"] = "dhcp", ["sys.dns"] = "dns", [AgentActions.SystemShares] = "fileserver", [AgentActions.SystemPrinters] = "printserver" };
    /// <summary>Der Dienst unter „Serverrollen“, der diesen Bereich hier ersetzt.</summary>
    /// <param name="roles">Einträge, die der Benutzer an diesem Gerät sieht.</param>
    public static string? ServiceOf(string kind, IEnumerable<ShownRole> roles) => Services.TryGetValue(kind, out var service) && roles.Any(r => r.Role.Key == service) ? service : null;
    public static bool Shows(string kind, IEnumerable<ShownRole> roles) => !Moved.Contains(kind) && ServiceOf(kind, roles) is null;
    /// <summary>Adresse eines Bereichs auf der Geräteseite, hinter „?tab=“.</summary>
    public static string TabOf(SystemMenuItem item, IEnumerable<ShownRole> roles)
        => Moved.Contains(item.Kind) ? item.Kind == BackupAreas.Runs ? "backup&view=runs" : "backup" : ServiceOf(item.Kind, roles) is { } service ? service : $"system#{item.Key}";

    private static readonly SystemMenuItem[] Own =
    [
        new(AgentActions.SystemPrinters, "printers", "Drucker", SystemAreas.Device, "Eingerichtete Drucker mit Treiber und Anschluss.", "M7 8V3h10v5M5 8h14v8h-2M7 16H5V8M7 13h10v8H7z", "Keine Drucker eingerichtet.", null),
        new(AgentActions.SystemDrivers, "drivers", "Treiber", SystemAreas.Device, "Treiber anderer Hersteller als Microsoft.", "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4", "Keine Treiber anderer Hersteller.", null),
        new(AgentActions.SystemEvents, "events", "Letzte Fehler", SystemAreas.Device, "Fehler und Warnungen der letzten 7 Tage, gleiche zusammengefasst.", "M12 4l9 16H3zM12 10v4M12 17h.01", "Keine Fehler und Warnungen in den letzten 7 Tagen.", null),
        new(AgentActions.SystemSecurity, "security", "Sicherheit", SystemAreas.Security, "Virenschutz, Firewall, Verschlüsselung und was das Gerät sonst schützt.", "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6z", "Dazu meldet das Gerät nichts.", null),
        new(AgentActions.SystemCertificates, "certs", "Zertifikate", SystemAreas.Security, "Nur die öffentlichen Zertifikate, nie die privaten Schlüssel.", "M5 4h14v11H5zM8 8h8M8 11h5M14 15v6l2-1.5 2 1.5v-6", "Keine Zertifikate gefunden.", null),
        new(AgentActions.SystemNetwork, "network", "Netzwerk", SystemAreas.Network, "Namensauflösung, Proxy, Routen und eigene Einträge in der hosts-Datei.", "M9 3h6v5H9zM3 16h6v5H3zM15 16h6v5h-6zM12 8v4M6 16v-4h12v4", "Keine Angaben.", null),
        new(AgentActions.SystemPorts, "ports", "Offene Ports", SystemAreas.Network, "Programme, die auf Verbindungen warten.", "M4 6h16v12H4zM8 10v4M12 10v4M16 10v4", "Keine offenen Ports.", null),
        new(AgentActions.SystemShares, "shares", "Freigaben", SystemAreas.Network, "Freigegebene Ordner.", "M3 6h6l2 2h10v11H3zM8 13h8M13 10l3 3-3 3", "Keine Freigaben.", null),
    ];

    /// <summary>In der Reihenfolge der Gruppen.</summary>
    public static readonly IReadOnlyList<SystemMenuItem> All =
        [.. Own.Concat(SystemAreas.All.Select(a => new SystemMenuItem(a.Kind, a.Key, a.Title, a.Group, a.Text, a.Icon, a.None, a.Columns))).OrderBy(a => SystemAreas.Groups.ToList().IndexOf(a.Group))];

    public static string Json(IEnumerable<SystemMenuItem> items)
        => JsonSerializer.Serialize(items.Select(a => new { a.Kind, a.Key, a.Title, a.Text, a.None, Columns = a.Columns?.Select(Column) }), Texts.Web);

    public static object Column(AreaColumn c) => new { c.Key, c.Title, c.Type, c.Detail };
}
