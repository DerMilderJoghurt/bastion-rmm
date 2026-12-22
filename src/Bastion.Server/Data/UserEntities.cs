namespace Bastion.Server.Data;

/// <summary>Benutzer der Weboberfläche. Passwort als PBKDF2-Hash (ASP.NET Core PasswordHasher).</summary>
public sealed class UserEntity
{
    public Guid Id { get; set; }
    public string Username { get; set; } = "";
    /// <summary>Kleingeschrieben, eindeutig. Anmeldung ohne Rücksicht auf Groß-/Kleinschreibung.</summary>
    public string NormalizedUsername { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool Disabled { get; set; }
    /// <summary>Benutzer muss das Passwort bei der nächsten Anmeldung ändern.</summary>
    public bool MustChangePassword { get; set; }
    /// <summary>Benutzer muss eine Zwei-Faktor-Anmeldung einrichten, bevor er arbeiten kann.</summary>
    public bool RequireTwoFactor { get; set; }
    /// <summary>Ändert sich bei Passwortwechsel, Sperre oder 2FA-Reset und beendet damit alle Sitzungen.</summary>
    public string SecurityStamp { get; set; } = "";

    /// <summary>TOTP-Geheimnis, mit Data Protection verschlüsselt. Gesetzt, aber nicht aktiv: Einrichtung läuft.</summary>
    public string? TotpSecretProtected { get; set; }
    public bool TotpEnabled { get; set; }
    /// <summary>Letzter verwendeter 30-s-Schritt, damit ein Code nur einmal gilt.</summary>
    public long TotpLastStep { get; set; }
    /// <summary>SHA-256 (hex) der noch nicht benutzten Wiederherstellungscodes.</summary>
    public string[] RecoveryCodeHashes { get; set; } = [];

    public int FailedLogins { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastLoginUtc { get; set; }
    public DateTimeOffset PasswordChangedUtc { get; set; }
    /// <summary>Zuletzt verwendete Geräte (ab 0.39.0): JSON [{"id":…,"pinned":…}], neueste zuerst. Gilt auf jedem Rechner.</summary>
    public string? RecentDevicesJson { get; set; }
    /// <summary>Filter-Vorlagen der Geräteliste (ab 0.41.0): JSON [{"name":…,"state":{…},"scope":…}].</summary>
    public string? DeviceViewsJson { get; set; }
    /// <summary>Gewählte Spalten der Geräteliste (ab 0.43.0): JSON ["customer","site",…,"cf:&lt;id&gt;"]; null = Standard.</summary>
    public string? DeviceColumnsJson { get; set; }
    /// <summary>Einträge pro Seite in allen Listen (ab 0.45.0), einer der Werte aus PageSizes.All.</summary>
    public int PageSize { get; set; } = Bastion.Server.Users.PageSizes.Default;

    public List<UserGroupEntity> Groups { get; set; } = [];
    public List<PasskeyEntity> Passkeys { get; set; } = [];

    public string Label => DisplayName.Length > 0 ? DisplayName : Username;
}

public sealed class GroupEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public List<UserGroupEntity> Members { get; set; } = [];
}

public sealed class UserGroupEntity
{
    public Guid UserId { get; set; }
    public Guid GroupId { get; set; }
    public UserEntity? User { get; set; }
    public GroupEntity? Group { get; set; }
}

/// <summary>
/// Ein Recht für einen Benutzer oder eine Gruppe (genau eins von beiden), entweder für alle Kunden
/// (<see cref="CustomerId"/> leer) oder nur für einen Kunden.
/// </summary>
public sealed class PermissionGrantEntity
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public Guid? GroupId { get; set; }
    public string Permission { get; set; } = "";
    public Guid? CustomerId { get; set; }
}

/// <summary>WebAuthn-Anmeldedaten (Passkey oder Sicherheitsschlüssel) als zweiter Faktor.</summary>
public sealed class PasskeyEntity
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public byte[] CredentialId { get; set; } = [];
    /// <summary>Öffentlicher Schlüssel im COSE-Format.</summary>
    public byte[] PublicKey { get; set; } = [];
    public long SignCount { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
}

/// <summary>Protokoll sicherheitsrelevanter Aktionen (Anmeldungen, Rechte, Fernwartung, Entfernen …).</summary>
public sealed class AuditEntity
{
    public long Id { get; set; }
    public DateTimeOffset TimeUtc { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Target { get; set; } = "";
    public string Details { get; set; } = "";
    public string Ip { get; set; } = "";
}
