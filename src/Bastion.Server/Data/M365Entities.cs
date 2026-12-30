namespace Bastion.Server.Data;

/// <summary>Ein Microsoft 365, das mit einem Kunden verbunden ist (ab 0.115.0). Ein Kunde darf mehrere haben. Gelesen wird in <see cref="Microsoft365.M365Reader"/>, geändert nur mit <see cref="Manage"/> in <see cref="Microsoft365.M365Changes"/>.</summary>
public sealed class M365TenantEntity
{
    public const int DefaultHours = 6;

    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerEntity? Customer { get; set; }
    /// <summary>Eigener Name in Bastion. Am Anfang der Name der Organisation.</summary>
    public string Name { get; set; } = "";
    /// <summary>Kennung des Verzeichnisses bei Microsoft. Jedes gibt es in Bastion nur einmal.</summary>
    public string Directory { get; set; } = "";
    public string Organization { get; set; } = "";
    /// <summary>Standarddomain, z. B. example.com.</summary>
    public string Domain { get; set; } = "";
    /// <summary>Anwendung, mit der sich Bastion dort anmeldet, und ihr Dienstprinzipal. Ohne Dienstprinzipal hat sie jemand von Hand angelegt.</summary>
    public string App { get; set; } = "";
    public string Service { get; set; } = "";
    /// <summary>Verschlüsselt: Zertifikat mit Schlüssel oder ein Geheimnis von Hand. Geht nie nach außen.</summary>
    public string Secret { get; set; } = "";
    public DateOnly? SecretUntil { get; set; }
    /// <summary>Auch Weiterleitungen lesen, die direkt am Postfach stehen. Das geht nur über Exchange.</summary>
    public bool Exchange { get; set; }
    /// <summary>Bastion darf hier etwas ändern (ab 0.116.0). Ab Werk aus, und ohne das lehnt schon der Zugang zu Microsoft jede Änderung ab.</summary>
    public bool Manage { get; set; }
    /// <summary>Die Anwendung hat bei Microsoft die Rechte zum Ändern. Bleibt auch nach dem Ausschalten so, bis jemand neu verbindet.</summary>
    public bool Granted { get; set; }
    /// <summary>Die Anwendung darf BitLocker-Schlüssel aus Entra holen (ab 0.116.0). Wird beim Verbinden eigens angekreuzt.</summary>
    public bool Keys { get; set; }
    /// <summary>Kennungen der Notfall-Admins. Meldet sich eins dieser Konten an, schlägt Bastion Alarm.</summary>
    public string EmergencyJson { get; set; } = "[]";
    /// <summary>Was vom Sollzustand hier nicht gilt, siehe <see cref="Microsoft365.M365TargetSettings"/>.</summary>
    public string TargetJson { get; set; } = "{}";
    /// <summary>Womit die Postfächer gesichert werden, wenn Bastion es nicht selbst erkennt. Leer = nicht angegeben.</summary>
    public string BackupNote { get; set; } = "";
    public int IntervalHours { get; set; } = DefaultHours;
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    /// <summary>Zuletzt verbunden oder erneuert, und welches Konto dabei bei Microsoft angemeldet war.</summary>
    public DateTimeOffset ConnectedUtc { get; set; }
    public string ConnectedAs { get; set; } = "";
    /// <summary>Zuletzt versucht zu lesen. null = noch nie.</summary>
    public DateTimeOffset? ReadUtc { get; set; }
    /// <summary>Die Anmeldung geht nicht mehr. null = alles gut.</summary>
    public string? Error { get; set; }
    public DateTimeOffset? ErrorSinceUtc { get; set; }
}

/// <summary>Letzter Stand eines Bereichs, siehe <see cref="Microsoft365.M365Areas"/>.</summary>
public sealed class M365AreaEntity
{
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    public string DataJson { get; set; } = "{}";
    /// <summary>Die wichtigsten Zahlen daraus, siehe <see cref="Microsoft365.M365Summary"/>. So muss der Vergleich aller Kunden nicht jedes Mal alles lesen.</summary>
    public string? SummaryJson { get; set; }
    /// <summary>Von wann die Daten sind. null = noch nie gelesen.</summary>
    public DateTimeOffset? AtUtc { get; set; }
    public DateTimeOffset TriedUtc { get; set; }
    /// <summary>Warum der letzte Versuch nicht ging. Die Daten darunter bleiben dann stehen.</summary>
    public string? Problem { get; set; }
}

/// <summary>Eine Änderung an einem Microsoft 365 mit ihren Schritten (ab 0.116.0), siehe <see cref="Microsoft365.M365Changes"/>. Kennwörter stehen hier nie.</summary>
public sealed class M365RunEntity
{
    public const string Running = "running", Ok = "ok", Partly = "partly", Failed = "failed";

    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>Was, z. B. „user.block“.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Wen oder was es betrifft, z. B. der Name des Benutzers.</summary>
    public string Subject { get; set; } = "";
    public string StepsJson { get; set; } = "[]";
    public string State { get; set; } = Running;
    public string By { get; set; } = "";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
}

/// <summary>Vorlage für neue Mitarbeiter in einem Microsoft 365 (ab 0.116.0).</summary>
public sealed class M365TemplateEntity
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Als <see cref="Microsoft365.M365Template"/>.</summary>
    public string DataJson { get; set; } = "{}";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}
