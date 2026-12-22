namespace Bastion.Server.Data;

/// <summary>Eine Agent-Version, die dieser Server verteilen kann (ab 0.59.0): aus dem Image, von GitHub geholt oder hochgeladen.</summary>
public sealed class AgentReleaseEntity
{
    public const string AgentKind = "agent";
    public const string FromImage = "image", FromUpload = "upload", FromGitHub = "github";

    public Guid Id { get; set; }
    /// <summary>Bisher nur „agent“. Sensor-Pakete bekommen später eigene Arten mit derselben Freigabe.</summary>
    public string Kind { get; set; } = AgentKind;
    public string Version { get; set; } = "";
    public string Source { get; set; } = FromImage;
    /// <summary>Liegt als eigenes Paket im Datenverzeichnis, nicht im Image.</summary>
    public bool Stored => Source != FromImage;
    /// <summary>Plattformen im Paket. Leer beim Image, dort gibt es alle.</summary>
    public List<string> Platforms { get; set; } = [];
    /// <summary>SHA-256 des Pakets.</summary>
    public string? Sha256 { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset AddedUtc { get; set; }
    public string? AddedBy { get; set; }
    /// <summary>Geräte, die diese Version schon vor der Freigabe bekommen.</summary>
    public List<Guid> TestAgents { get; set; } = [];
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleasedBy { get; set; }
    public DateTimeOffset? WithdrawnUtc { get; set; }
}
