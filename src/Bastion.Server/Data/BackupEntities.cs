namespace Bastion.Server.Data;

/// <summary>Speicherort für Sicherungen von Bastion selbst (ab 0.108.0). Es gibt höchstens zwei, der ältere ist der erste.</summary>
public sealed class BackupStoreEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Siehe <see cref="OwnPackages.Storage.StoreKinds"/>.</summary>
    public string Kind { get; set; } = "smb";
    /// <summary><see cref="OwnPackages.Storage.StoreSettings"/> als JSON, ohne Geheimnisse.</summary>
    public string SettingsJson { get; set; } = "{}";
    /// <summary>Verschlüsselte Zugangsdaten.</summary>
    public string? Secret { get; set; }
    public DateTimeOffset? TestedUtc { get; set; }
    /// <summary>null = in Ordnung oder noch nie geprüft, siehe <see cref="TestedUtc"/>.</summary>
    public string? Error { get; set; }
    public long? FreeBytes { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
}

/// <summary>Eine Sicherung an einem Speicherort. Gelöscht wird dort nur, was hier steht: Im selben Ordner könnten auch Sicherungen eines anderen Bastion liegen.</summary>
public sealed class BackupCopyEntity
{
    public const string Running = "running", Good = "good", Failed = "failed";

    public Guid StoreId { get; set; }
    /// <summary>Name der Datei, derselbe wie auf dem Server.</summary>
    public string Name { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Siehe <see cref="Upkeep.BackupReasons"/>.</summary>
    public string Reason { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Wann die Sicherung entstand.</summary>
    public DateTimeOffset CreatedUtc { get; set; }
    /// <summary>Gut ist sie erst, wenn Bastion sie dort einmal ganz zurückgelesen hat.</summary>
    public string State { get; set; } = Running;
    public string? Error { get; set; }
    /// <summary>Wann sie dort geprüft wurde oder der Versuch scheiterte.</summary>
    public DateTimeOffset AtUtc { get; set; }
}
