namespace Bastion.Server.Data;

/// <summary>
/// Zeitlich begrenztes Installations-Token für einen Standort, erzeugt im Dialog „Agent installieren“.
/// Es dient als Enrollment-Token und als Schlüssel in der Skript-Adresse /install/{token}.ps1.
/// </summary>
public sealed class InstallTokenEntity
{
    public Guid Id { get; set; }
    public Guid SiteId { get; set; }
    public SiteEntity? Site { get; set; }

    /// <summary>SHA-256 des Tokens; der Klartext wird nur einmal im Dialog angezeigt.</summary>
    public byte[] TokenHash { get; set; } = [];

    /// <summary>Anfang des Tokens für die Anzeige (Präfix plus 8 Zeichen, ab 0.20.0).</summary>
    public string TokenPrefix { get; set; } = "";

    /// <summary>Höchstens so viele Registrierungen; null = unbegrenzt.</summary>
    public int? MaxEnrollments { get; set; }

    /// <summary>windows, linux, macos oder any (gilt für alle, ab 0.70.1).</summary>
    public string Os { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Freie Notiz, zum Beispiel wofür das Token gedacht ist (ab 0.70.1).</summary>
    public string Note { get; set; } = "";
    public DateTimeOffset? RevokedUtc { get; set; }

    /// <summary>So viele Geräte haben sich mit dem Token registriert.</summary>
    public int Enrollments { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
}
