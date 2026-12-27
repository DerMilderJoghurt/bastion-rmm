namespace Bastion.Server.Data;

/// <summary>Was Bastion über eine OPNsense weiß und was dort gerade geändert wird (ab 0.85.0).</summary>
public sealed class FirewallEntity
{
    public Guid AgentId { get; set; }
    public AgentEntity? Agent { get; set; }
    /// <summary>Alle gelesenen Bereiche (Firewalls.OpnCatalog) als JSON. Ohne Kennwörter und private Schlüssel.</summary>
    public string? DataJson { get; set; }
    public DateTimeOffset? AtUtc { get; set; }
    /// <summary>Warum das letzte Lesen nicht ging.</summary>
    public string? Problem { get; set; }
    public string? Version { get; set; }
    /// <summary>Prüfsumme der config.xml, zu der <see cref="DataJson"/> gehört.</summary>
    public string? Sha256 { get; set; }

    /// <summary>Laufende oder zurückgenommene Änderung (Firewalls.OpnPending als JSON).</summary>
    public string? PendingJson { get; set; }

    /// <summary>Verkehr je Gerät auswerten.</summary>
    public bool Flow { get; set; }
    public DateTimeOffset? FlowUtc { get; set; }
    public string? FlowProblem { get; set; }
}

/// <summary>Einträge, die sich auf mehrere Firewalls anwenden lassen.</summary>
public sealed class FirewallTemplateEntity : IRunTemplateEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Liste von Firewalls.OpnItem als JSON.</summary>
    public string ItemsJson { get; set; } = "[]";
    public bool Gone { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public string? UpdatedBy { get; set; }
    string IRunTemplateEntity.Body { get => ItemsJson; set => ItemsJson = value; }
}

/// <summary>Auftrag an mehrere Firewalls: Vorlage anwenden (template) oder in Wellen aktualisieren (update).</summary>
public sealed class FirewallRunEntity : RunEntity;

/// <summary>Verkehr einer Firewall, zusammengefasst für einige Minuten.</summary>
public sealed class FirewallFlowEntity
{
    public Guid AgentId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>NetworkDevices.FlowSlice als JSON.</summary>
    public string DataJson { get; set; } = "";
}
