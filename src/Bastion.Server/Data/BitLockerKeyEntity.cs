namespace Bastion.Server.Data;

/// <summary>
/// Laufwerk mit Wiederherstellungsschlüssel (ab 0.55.0). Je Schlüssel eine Zeile, ein Laufwerk ohne Schlüssel hat eine Zeile mit leerer
/// <see cref="KeyId"/>. Ältere Schlüssel bleiben stehen, bis das Gerät entfernt wird.
/// </summary>
public sealed class BitLockerKeyEntity
{
    public Guid Id { get; set; }
    public Guid AgentId { get; set; }
    public string Drive { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string? Label { get; set; }
    public bool? Protected { get; set; }
    public string? Method { get; set; }
    /// <summary>Siehe BitLockerStates, null = der Agent meldet es noch nicht (vor 0.55.0).</summary>
    public string? State { get; set; }
    /// <summary>Mit den Schlüsseln des Servers verschlüsselt, siehe BitLockerKeys.</summary>
    public string? Secret { get; set; }
    /// <summary>Im letzten Inventar enthalten.</summary>
    public bool Current { get; set; }
    public DateTimeOffset FirstSeenUtc { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; }
}
