namespace Bastion.Server.Data;

/// <summary>Eine Version von PowerShell 7 oder ffmpeg, die Bastion vom Herausgeber geholt hat (ab 0.80.0). Die Fassung im Image steht nicht hier.</summary>
public sealed class ToolReleaseEntity
{
    public Guid Id { get; set; }
    /// <summary>„pwsh“ oder „ffmpeg“.</summary>
    public string Tool { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Je Plattform eine Datei, siehe <see cref="Updates.ToolFile"/>.</summary>
    public string FilesJson { get; set; } = "[]";
    public DateTimeOffset AddedUtc { get; set; }
    /// <summary>Geräte, die sie vor der Freigabe oder außerhalb der Reihenfolge bekommen.</summary>
    public List<Guid> TestAgents { get; set; } = [];
    public DateTimeOffset? ReleasedUtc { get; set; }
    public string? ReleasedBy { get; set; }
    public DateTimeOffset? WithdrawnUtc { get; set; }
}

/// <summary>Was von PowerShell 7 oder ffmpeg auf einem Gerät liegt (ab 0.80.0).</summary>
public sealed class DeviceToolEntity
{
    public Guid AgentId { get; set; }
    public string Tool { get; set; } = "";
    /// <summary>Von Bastion eingerichtet.</summary>
    public string? Version { get; set; }
    /// <summary>Woher es kam, siehe <see cref="Shared.Contracts.ToolStateDto"/>.</summary>
    public string? LoadedFrom { get; set; }
    public string? FailedVersion { get; set; }
    public string? Error { get; set; }
    /// <summary>Selbst installiertes PowerShell 7. Bastion lässt es in Ruhe.</summary>
    public string? Own { get; set; }
    public DateTimeOffset AtUtc { get; set; }
}
