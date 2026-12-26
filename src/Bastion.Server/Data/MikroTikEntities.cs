namespace Bastion.Server.Data;

/// <summary>Was Bastion über einen Router mit RouterOS weiß und was dort eingestellt ist (ab 0.83.0).</summary>
public sealed class MikroTikEntity
{
    public Guid DeviceId { get; set; }
    public NetworkDeviceEntity? Device { get; set; }
    /// <summary>Alle gelesenen Menüs (NetworkDevices.MikroTik.RosCatalog) als JSON: Bereich → Zeilen. Ohne Kennwörter und Schlüssel.</summary>
    public string? DataJson { get; set; }
    public DateTimeOffset? AtUtc { get; set; }
    /// <summary>rest oder ssh.</summary>
    public string? Via { get; set; }
    /// <summary>Einzeln für Listen und Checks.</summary>
    public string? Version { get; set; }
    public string? Latest { get; set; }
    public string? Channel { get; set; }

    /// <summary>Nicht von selbst sichern.</summary>
    public bool BackupOff { get; set; }
    public DateTimeOffset? BackupCheckedUtc { get; set; }
    public string? BackupProblem { get; set; }

    /// <summary>NetFlow auswerten. Den Empfang übernimmt das überwachende Gerät.</summary>
    public bool Flow { get; set; }
    public DateTimeOffset? FlowUtc { get; set; }
    public string? FlowProblem { get; set; }

    /// <summary>Änderung, die der Router von selbst zurücknimmt, solange Bastion sie nicht bestätigt hat (MikroTik.PendingChange als JSON).</summary>
    public string? PendingJson { get; set; }
}

/// <summary>Gesicherte Einstellungen eines Routers. Gepackt und verschlüsselt, denn darin stehen Kennwörter und Schlüssel.</summary>
public sealed class MikroTikBackupEntity
{
    public Guid Id { get; set; }
    public Guid DeviceId { get; set; }
    public NetworkDeviceEntity? Device { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>Exportierte Befehle zum Lesen und Vergleichen.</summary>
    public byte[] Export { get; set; } = [];
    /// <summary>Vollständige Sicherung zum Zurückspielen auf dasselbe Gerät. null = ging nicht, weil SSH aus ist.</summary>
    public byte[]? Binary { get; set; }
    public string Sha256 { get; set; } = "";
    public string? Version { get; set; }
    public long Size { get; set; }
    /// <summary>Warum gesichert wurde, etwa „vor: Filterregel gelöscht“.</summary>
    public string Reason { get; set; } = "";
    /// <summary>null = Bastion von selbst.</summary>
    public string? CreatedBy { get; set; }
}

/// <summary>Befehle für mehrere Router, mit Platzhaltern.</summary>
public sealed class MikroTikTemplateEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Script { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>Auftrag an mehrere Router: Vorlage anwenden oder RouterOS in Wellen aktualisieren.</summary>
public sealed class MikroTikRunEntity
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    /// <summary>update oder script.</summary>
    public string Kind { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset? StartUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    /// <summary>waiting, running, paused, done, failed oder stopped.</summary>
    public string State { get; set; } = "waiting";
    /// <summary>MikroTik.RunPlan als JSON.</summary>
    public string PlanJson { get; set; } = "";
}

/// <summary>Verkehr laut NetFlow, zusammengefasst für einige Minuten.</summary>
public sealed class MikroTikFlowEntity
{
    public Guid DeviceId { get; set; }
    public DateTimeOffset AtUtc { get; set; }
    /// <summary>MikroTik.FlowSlice als JSON.</summary>
    public string DataJson { get; set; } = "";
}
