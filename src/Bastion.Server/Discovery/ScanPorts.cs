using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Discovery;

/// <summary>TCP-Ports, die der Netzwerkscan prüft. Änderbar unter Einstellungen, Netzwerk, Ports.</summary>
public static class ScanPorts
{
    public const string SettingKey = "network.scan.ports";
    public const int Max = 64;
    /// <summary>So viele Ports lassen sich im Fenster des Netzwerkscans zusätzlich angeben.</summary>
    public const int MaxExtra = 32;

    public static readonly IReadOnlyDictionary<int, string> Names = new Dictionary<int, string>
    {
        [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS", [80] = "HTTP", [135] = "RPC (Windows)", [139] = "NetBIOS", [389] = "LDAP",
        [443] = "HTTPS", [445] = "Dateifreigabe (SMB)", [515] = "Drucker (LPD)", [554] = "Kamera (RTSP)", [587] = "SMTP", [631] = "Drucker (IPP)", [636] = "LDAPS",
        [993] = "IMAPS", [1433] = "SQL Server", [3306] = "MySQL", [3389] = "RDP", [5000] = "HTTP (NAS)", [5001] = "HTTPS (NAS)", [5432] = "PostgreSQL",
        [5900] = "VNC", [5985] = "WinRM", [8006] = "Proxmox", [8080] = "HTTP", [8443] = "HTTPS", [9100] = "Drucker (RAW)",
    };

    public static readonly IReadOnlyList<int> Default =
        [21, 22, 23, 25, 53, 80, 135, 139, 389, 443, 445, 515, 554, 587, 631, 636, 993, 1433, 3306, 3389, 5000, 5001, 5432, 5900, 5985, 8006, 8080, 8443, 9100];

    /// <summary>Übertragen Kennwörter unverschlüsselt.</summary>
    public static readonly IReadOnlySet<int> Insecure = new HashSet<int> { 21, 23 };

    /// <summary>Ports mit Weboberfläche und ihr Schema. Der erste offene bekommt den Knopf.</summary>
    public static readonly IReadOnlyList<(int Port, string Scheme)> Web =
        [(443, "https"), (80, "http"), (8443, "https"), (8006, "https"), (5001, "https"), (5000, "http"), (8080, "http")];

    /// <summary>„80, 443 8080“; null, wenn etwas keine Portnummer ist, nichts dasteht oder es zu viele sind.</summary>
    public static IReadOnlyList<int>? Parse(string? text, int max = Max)
    {
        var ports = new SortedSet<int>();
        foreach (var part in (text ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, null, out var port) || port is < 1 or > 65535) return null;
            ports.Add(port);
        }
        return ports.Count == 0 || ports.Count > max ? null : ports.ToList();
    }

    public static async Task<IReadOnlyList<int>> LoadAsync(BastionDbContext db, CancellationToken ct)
        => Parse(await db.Settings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct)) ?? Default;

    public static async Task SaveAsync(BastionDbContext db, IReadOnlyList<int> ports, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.Settings.Add(row = new SettingEntity { Key = SettingKey });
        row.Value = string.Join(',', ports);
        await db.SaveChangesAsync(ct);
    }
}
