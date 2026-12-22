namespace Bastion.Server;

public sealed class BastionOptions
{
    public const string SectionName = "Bastion";

    /// <summary>Globales Token für neue Agents ohne Standort. Optional, jeder Standort hat sein eigenes Token.</summary>
    public string EnrollmentToken { get; set; } = "";

    /// <summary>
    /// Öffentliche Adresse des Servers, z. B. https://rmm.example.de. Steht in den Installationsbefehlen
    /// für die Agents. Leer: wird aus der aktuellen Anfrage abgeleitet (hinter einem Proxy nur korrekt,
    /// wenn <c>TrustedProxies</c> gesetzt ist).
    /// </summary>
    public string PublicUrl { get; set; } = "";

    /// <summary>Verzeichnis mit den Agent-Paketen. Leer: Ordner <c>agents</c> neben dem Server.</summary>
    public string AgentPackagesPath { get; set; } = "";
    /// <summary>Ordner mit „Bastion Connect“ für den PC des Technikers. Leer = Ordner connect neben dem Server.</summary>
    public string ConnectPath { get; set; } = "";

    /// <summary>
    /// Agents automatisch auf die Version dieses Servers aktualisieren (Standard: an). Pakete sind
    /// mit dem Update-Schlüssel des Servers signiert.
    /// </summary>
    public bool AgentAutoUpdate { get; set; } = true;

    /// <summary>
    /// So lange bleibt ein zum Entfernen vorgemerktes, aber offline Gerät stehen. Danach wird nur der Eintrag
    /// gelöscht, der Agent bleibt dann auf dem Gerät installiert.
    /// </summary>
    public TimeSpan RemovalGracePeriod { get; set; } = TimeSpan.FromDays(7);

    public AdminOptions Admin { get; set; } = new();

    /// <summary>Nach dieser Zeit ohne Heartbeat gilt ein Gerät auch ohne Verbindungsabbruch als offline.</summary>
    public TimeSpan OfflineAfter { get; set; } = TimeSpan.FromSeconds(90);
}

/// <summary>
/// Erster Administrator. Wird beim ersten Start mit 0.7.0 oder neuer als Benutzer übernommen, danach
/// gilt die Benutzerverwaltung. <see cref="Recover"/> setzt das Konto auf diese Werte zurück (Notfall).
/// </summary>
public sealed class AdminOptions
{
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "";
    public bool Recover { get; set; }
}
