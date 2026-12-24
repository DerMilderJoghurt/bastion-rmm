namespace Bastion.Server.Data;

/// <summary>Kategorie für eigene Felder (ab 0.29.0), nur zum Ordnen.</summary>
public sealed class CustomFieldCategoryEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Platz in der Reihenfolge, von Hand gezogen (ab 0.70.2).</summary>
    public int Position { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>
/// Eigenes Feld (ab 0.29.0), global in den Einstellungen angelegt. <see cref="Targets"/> sagt, wo sich ein Wert festlegen lässt.
/// Jede Stelle hat ihren eigenen Wert (ab 0.70.2), nur mit <see cref="InheritTo"/> gilt er auch darunter. Sonst gilt <see cref="DefaultValue"/>.
/// </summary>
public sealed class CustomFieldEntity
{
    public Guid Id { get; set; }
    public Guid? CategoryId { get; set; }
    /// <summary>Technischer Name für Skripte und Schnittstellen, z. B. „BackupZiel“. Eindeutig.</summary>
    public string TechName { get; set; } = "";
    /// <summary>Anzeigename.</summary>
    public string Name { get; set; } = "";
    /// <summary>Gerätearten (server, client, mac, linux, network) und Ebenen (site, customer), siehe CustomFieldRules.Targets (ab 0.70.2).</summary>
    public List<string> Targets { get; set; } = [];
    /// <summary>„Nur bei“: Liste wie die Ausnahmen einer Zuweisung, siehe CustomFields.FieldReach. null = überall, wo <see cref="Targets"/> passt.</summary>
    public string? OnlyJson { get; set; }
    /// <summary>„Vererben“: Gerätearten und „site“, an denen Werte vom Kunden und Standort gelten, siehe CustomFields.FieldInheritance (ab 0.70.2). Leer = vererbt nicht.</summary>
    public List<string> InheritTo { get; set; } = [];
    /// <summary>Siehe CustomFieldRules.Types.</summary>
    public string Type { get; set; } = "text";
    /// <summary>Nur bei Text: regulärer Ausdruck, dem der Wert entsprechen muss. Leer = keine Prüfung.</summary>
    public string Mask { get; set; } = "";
    /// <summary>Nur bei „list“: erlaubte Werte.</summary>
    public List<string> Options { get; set; } = [];
    /// <summary>Farbe je Eintrag aus <see cref="Options"/>, an derselben Stelle. Leer oder kürzer = ohne Farbe (ab 0.70.2).</summary>
    public List<string> OptionColors { get; set; } = [];
    /// <summary>Nur bei „list“: mehrere Einträge gleichzeitig (ab 0.70.2).</summary>
    public bool Multiple { get; set; }
    /// <summary>Fehlt der Wert, weist Bastion am Gerät, Standort oder Kunden darauf hin. Speichern geht trotzdem (ab 0.70.2).</summary>
    public bool Required { get; set; }
    /// <summary>Platz innerhalb der Kategorie (ab 0.70.2).</summary>
    public int Position { get; set; }
    /// <summary>Füllt das Feld bei jeder Inventarisierung mit seiner Ausgabe: PowerShell auf Windows, Shell auf Linux und Mac (ab 0.70.2).</summary>
    public string ScriptWindows { get; set; } = "";
    public string ScriptUnix { get; set; } = "";
    /// <summary>Gilt überall, wo kein eigener Wert steht. Leer = kein Standard.</summary>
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
    /// <summary>true: vom Skript des Felds. Von Hand Eingetragenes überschreibt das Skript nie (ab 0.70.2).</summary>
    public bool Scripted { get; set; }
    /// <summary>Wer den Wert gesetzt hat, leer bei älteren Werten (ab 0.70.2).</summary>
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
}

/// <summary>Eine Änderung an einem Wert (ab 0.70.2). Bei Passwörtern steht nur, dass sich etwas geändert hat.</summary>
public sealed class CustomFieldChangeEntity
{
    public long Id { get; set; }
    public Guid FieldId { get; set; }
    public Guid TargetId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    public string By { get; set; } = "";
    /// <summary>null = vorher nicht festgelegt, in der Anzeigeform.</summary>
    public string? Before { get; set; }
    /// <summary>null = entfernt.</summary>
    public string? After { get; set; }
}

/// <summary>Letzter Lauf eines Feld-Skripts auf einem Gerät (ab 0.70.2).</summary>
public sealed class CustomFieldRunEntity
{
    public Guid FieldId { get; set; }
    public Guid AgentId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Warum kein Wert ankam, null = in Ordnung.</summary>
    public string? Error { get; set; }
}
