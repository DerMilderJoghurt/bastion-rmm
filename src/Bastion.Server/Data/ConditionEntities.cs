namespace Bastion.Server.Data;

/// <summary>Bestätigtes Ergebnis einer Bedingung mit Wartezeit an einem Gerät (ab 0.111.0).</summary>
public sealed class ConditionHoldEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Siehe MoreConditions.HoldOf.</summary>
    public string Key { get; set; } = "";
    /// <summary>Was gerade zählt, null = unbekannt.</summary>
    public bool? Value { get; set; }
    /// <summary>Seit wann etwas anderes gemessen wird, null = es bleibt beim Wert.</summary>
    public DateTimeOffset? PendingUtc { get; set; }
    /// <summary>Was seitdem gemessen wird.</summary>
    public bool? Pending { get; set; }
    /// <summary>So oft hat der Wert seit <see cref="CountedUtc"/> gewechselt.</summary>
    public int Flips { get; set; }
    public DateTimeOffset CountedUtc { get; set; }
    /// <summary>Bis dahin bleibt der Wert stehen, weil er sich zu oft geändert hat. Meist wirkt die Zuweisung dann auf ihre eigene Bedingung.</summary>
    public DateTimeOffset? FrozenUtc { get; set; }
}

/// <summary>Was ein Gerät zu einer Datei, einem Wert der Registrierung oder einem Skript aus einer Bedingung gemeldet hat (ab 0.111.0).</summary>
public sealed class ConditionValueEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Siehe MoreConditions.KeyOf.</summary>
    public string Key { get; set; } = "";
    /// <summary>Vorhanden oder „in Ordnung“, null = unbekannt.</summary>
    public bool? Yes { get; set; }
    public string? Value { get; set; }
    /// <summary>Nachgesehen oder zuletzt versucht.</summary>
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Warum es nicht ging.</summary>
    public string? Problem { get; set; }
}
