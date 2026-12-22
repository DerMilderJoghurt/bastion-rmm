namespace Bastion.Server.Data;

/// <summary>Kategorie für eigene Felder (ab 0.29.0), nur zum Ordnen.</summary>
public sealed class CustomFieldCategoryEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>
/// Eigenes Feld (ab 0.29.0), global in den Einstellungen angelegt. <see cref="Target"/> sagt, wohin das Feld
/// gehört (Kunde, Standort oder Gerät). Festlegen lässt es sich am Ziel und an allen Ebenen darüber; der genauere
/// Wert gewinnt (Gerät vor Standort vor Kunde vor <see cref="DefaultValue"/>). Zuweisungs-Regeln filtern nach dem
/// wirksamen Wert.
/// </summary>
public sealed class CustomFieldEntity
{
    public Guid Id { get; set; }
    public Guid? CategoryId { get; set; }
    /// <summary>Technischer Name für Skripte und Schnittstellen, z. B. „BackupZiel“. Eindeutig.</summary>
    public string TechName { get; set; } = "";
    /// <summary>Anzeigename.</summary>
    public string Name { get; set; } = "";
    /// <summary>customer, site oder device.</summary>
    public string Target { get; set; } = "device";
    /// <summary>text, number, bool, list oder date.</summary>
    public string Type { get; set; } = "text";
    /// <summary>Nur bei Ziel Gerät: all, windows, linux oder macos.</summary>
    public string Platform { get; set; } = "all";
    /// <summary>Nur bei Text: regulärer Ausdruck, dem der Wert entsprechen muss. Leer = keine Prüfung.</summary>
    public string Mask { get; set; } = "";
    /// <summary>Nur bei „list“: erlaubte Werte.</summary>
    public List<string> Options { get; set; } = [];
    /// <summary>Gilt überall, solange keine Ebene etwas anderes festlegt. Leer = kein Standard.</summary>
    public string DefaultValue { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Wert eines eigenen Felds an einem Kunden, Standort oder Gerät. Leere Werte werden nicht gespeichert.</summary>
public sealed class CustomFieldValueEntity
{
    public Guid FieldId { get; set; }
    /// <summary>customer, site oder device.</summary>
    public string Scope { get; set; } = "device";
    /// <summary>Id des Kunden, Standorts oder Geräts.</summary>
    public Guid TargetId { get; set; }
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
}
