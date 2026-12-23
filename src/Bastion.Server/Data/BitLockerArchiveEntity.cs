namespace Bastion.Server.Data;

/// <summary>
/// Wiederherstellungsschlüssel eines entfernten Geräts (ab 0.68.8). Die Zeilen legt die Datenbank selbst an: Der Auslöser
/// „archive_bitlocker_keys“ an der Tabelle agents läuft bei jedem Weg, auf dem ein Gerät verschwindet. Hier bleiben sie, bis sie jemand
/// löscht oder das Laufwerk wieder an einem Gerät auftaucht.
/// </summary>
public sealed class BitLockerArchiveEntity
{
    public Guid Id { get; set; }
    /// <summary>Früheres Gerät. Es gibt es nicht mehr, die Kennung gehört aber zur Verschlüsselung von <see cref="Secret"/>.</summary>
    public Guid AgentId { get; set; }
    public string Hostname { get; set; } = "";
    public string? SerialNumber { get; set; }
    /// <summary>Kunde beim Entfernen. Gibt es ihn nicht mehr, sieht den Eintrag nur, wer das Recht für alle Kunden hat.</summary>
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public string? SiteName { get; set; }
    public string Drive { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string? Label { get; set; }
    public string Secret { get; set; } = "";
    /// <summary>Das Laufwerk hatte diesen Schlüssel zuletzt noch.</summary>
    public bool Current { get; set; }
    public DateTimeOffset FirstSeenUtc { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; }
    public DateTimeOffset RemovedUtc { get; set; }
}
