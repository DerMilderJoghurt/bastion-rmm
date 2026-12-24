namespace Bastion.Server.Data;

/// <summary>Von Hand gesetzter Ort eines Standorts oder eines einzelnen Geräts auf der Weltkarte (ab 0.70.4).</summary>
public sealed class GeoPinEntity
{
    /// <summary>site oder device (auch Netzwerkgeräte).</summary>
    public string Scope { get; set; } = "";
    public Guid TargetId { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public string Place { get; set; } = "";
    public string? Country { get; set; }
    public string By { get; set; } = "";
    public DateTimeOffset AtUtc { get; set; }
}
