namespace Bastion.Server.Data;

/// <summary>Hochgeladenes MIB-Modul (ab 0.70.4). Der Text bleibt erhalten, damit Bastion es jederzeit neu einlesen kann.</summary>
public sealed class MibEntity
{
    /// <summary>Name des Moduls, zum Beispiel „BEISPIEL-NAS-MIB“. Es gibt ihn nur einmal.</summary>
    public string Module { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Text { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTimeOffset UploadedUtc { get; set; }
    /// <summary>Von Hand gewählte Kategorie (ab 0.96.0), null = der Hersteller, den Bastion erkennt.</summary>
    public string? Category { get; set; }
}

/// <summary>Alle SNMP-Werte eines Netzwerkgeräts vom letzten Lesen (ab 0.70.4). Einen Verlauf gibt es nicht.</summary>
public sealed class SnmpWalkEntity
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string By { get; set; } = "";
    public int Count { get; set; }
    /// <summary>Die Höchstzahl war erreicht, es fehlen Werte.</summary>
    public bool Limited { get; set; }
    /// <summary>Ohne die Werte der Hersteller gelesen.</summary>
    public bool Standard { get; set; }
    /// <summary>Warum das Lesen vorzeitig endete.</summary>
    public string? Error { get; set; }
    /// <summary>Werte, gepackt (<see cref="Snmp.SnmpReading.Pack"/>).</summary>
    public byte[] Data { get; set; } = [];
    /// <summary>Geräte an den Anschlüssen (<see cref="NetworkDevices.SwitchPorts"/>, ab 0.83.0), null = kein Switch.</summary>
    public string? MacsJson { get; set; }
}
