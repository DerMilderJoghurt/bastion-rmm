namespace Bastion.Server.Data;

/// <summary>RustDesk auf einem Gerät (ab 0.62.0): eigene Einstellung, gemeldeter Stand und Passwort.</summary>
public sealed class RustDeskDeviceEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Eigene Einstellung des Geräts: ask, unattended oder off; null = wie beim Kunden bzw. global.</summary>
    public string? Access { get; set; }
    /// <summary>Entscheidung für ein schon vorhandenes RustDesk: takeover, existing oder leave; null = noch keine.</summary>
    public string? Choice { get; set; }

    /// <summary>Jemand hat „RustDesk installieren“ gewählt (ab 0.64.0). Ohne das installiert Bastion nichts.</summary>
    public bool Wanted { get; set; }
    /// <summary>Der Agent soll zurücknehmen, was Bastion hier eingerichtet hat. Gilt, bis er das bestätigt.</summary>
    public bool Removing { get; set; }
    /// <summary>Zusammen mit <see cref="Removing"/>: deinstallieren, auch wenn RustDesk schon vor Bastion da war.</summary>
    public bool Purge { get; set; }

    // Vom Agent gemeldet, siehe RustDeskState.
    public string? State { get; set; }
    public string? RustDeskId { get; set; }
    public string? Version { get; set; }
    /// <summary>Von Bastion installiert.</summary>
    public bool Own { get; set; }
    public string? Message { get; set; }
    public DateTimeOffset? ReportedUtc { get; set; }

    /// <summary>Von Bastion erzeugtes Passwort, verschlüsselt.</summary>
    public string? Secret { get; set; }
    /// <summary>Von Hand eingetragenes Passwort eines vorhandenen RustDesk, verschlüsselt.</summary>
    public string? ExistingSecret { get; set; }
}
