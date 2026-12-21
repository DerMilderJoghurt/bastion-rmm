namespace Bastion.Server;

public sealed class BastionOptions
{
    public const string SectionName = "Bastion";

    /// <summary>Token, mit dem sich neue Agents registrieren dürfen. Später: pro Kunde/Standort in der Datenbank.</summary>
    public string EnrollmentToken { get; set; } = "";

    /// <summary>
    /// Öffentliche Adresse des Servers, z. B. https://rmm.example.de. Steht in den Installationsbefehlen
    /// für die Agents. Leer: wird aus der aktuellen Anfrage abgeleitet (hinter einem Proxy nur korrekt,
    /// wenn <c>TrustedProxies</c> gesetzt ist).
    /// </summary>
    public string PublicUrl { get; set; } = "";

    /// <summary>Verzeichnis mit den Agent-Paketen. Leer: Ordner <c>agents</c> neben dem Server.</summary>
    public string AgentPackagesPath { get; set; } = "";

    public AdminOptions Admin { get; set; } = new();

    /// <summary>Nach dieser Zeit ohne Heartbeat gilt ein Gerät auch ohne Verbindungsabbruch als offline.</summary>
    public TimeSpan OfflineAfter { get; set; } = TimeSpan.FromSeconds(90);
}

public sealed class AdminOptions
{
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "";
}
