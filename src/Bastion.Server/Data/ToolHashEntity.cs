namespace Bastion.Server.Data;

/// <summary>
/// Prüfsumme eines Werkzeugs von NirSoft, die Bastion einmal aus dem Verzeichnis gelesen hat (ab 0.70.4). So bleibt eine ältere, damals geprüfte
/// Fassung am Gerät startbar, auch wenn das Verzeichnis längst nur noch die neueste nennt.
/// </summary>
public sealed class ToolHashEntity
{
    public string ToolId { get; set; } = "";
    public string Hash { get; set; } = "";
    public DateTimeOffset SeenUtc { get; set; }
}
