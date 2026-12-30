namespace Bastion.Server.Data;

/// <summary>Gespeicherter Zugang für SSH oder RDP (ab 0.113.0). Er gehört zu genau einem Kunden, Standort oder Gerät und gilt für alles darunter.</summary>
public sealed class CredentialEntity
{
    public Guid Id { get; set; }
    public Guid? CustomerId { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? AgentId { get; set; }

    /// <summary>„ssh“ oder „rdp“, wie in <see cref="Remote.ConnectModes"/>.</summary>
    public string Kind { get; set; } = "rdp";
    /// <summary>Servername oder ein eigener Name, freiwillig.</summary>
    public string Name { get; set; } = "";
    /// <summary>Festes Ziel (IPv4). Leer = das Gerät, mit dem man sich verbindet.</summary>
    public string? Host { get; set; }
    public int Port { get; set; } = 3389;
    public string User { get; set; } = "";
    /// <summary>Nur bei RDP. Leer = Konto des Geräts selbst.</summary>
    public string Domain { get; set; } = "";
    /// <summary>Verschlüsselt, siehe <see cref="Credentials.CredentialSecrets"/>.</summary>
    public string? Secrets { get; set; }
    public bool HasPassword { get; set; }
    public bool HasKey { get; set; }
    public string Note { get; set; } = "";

    /// <summary>Welche Geräte ihn erben, siehe <see cref="Credentials.CredentialRules"/>.</summary>
    public string Applies { get; set; } = "all";
    /// <summary>Nur diese Benutzer dürfen ihn benutzen. Leer = alle mit dem Recht dazu.</summary>
    public List<Guid> UserIds { get; set; } = [];
    /// <summary>Vor jedem Verbinden den Benutzer noch einmal bestätigen lassen.</summary>
    public bool Confirm { get; set; }
    public DateOnly? ExpiresOn { get; set; }
    public short RemindDays { get; set; } = 14;

    public DateTimeOffset? SecretUtc { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
    public string LastUsedBy { get; set; } = "";
    public string LastUsedOn { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset UpdatedUtc { get; set; }
    public string UpdatedBy { get; set; } = "";
}

/// <summary>Geerbter Zugang, der an einem Standort oder Gerät ausgeblendet ist.</summary>
public sealed class CredentialHideEntity
{
    public Guid Id { get; set; }
    public Guid CredentialId { get; set; }
    public Guid? SiteId { get; set; }
    public Guid? AgentId { get; set; }
}

/// <summary>Wann ein Benutzer einen Zugang zuletzt an einem Gerät benutzt hat. Damit steht er beim nächsten Mal oben.</summary>
public sealed class CredentialUseEntity
{
    public Guid CredentialId { get; set; }
    public Guid AgentId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset Utc { get; set; }
}

/// <summary>Schlüssel eines SSH-Servers, den Bastion beim ersten Mal angenommen hat.</summary>
public sealed class SshHostKeyEntity
{
    public Guid AgentId { get; set; }
    /// <summary>Leer = das Gerät selbst.</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; }
    /// <summary>Art und Fingerabdruck, zum Beispiel „ssh-ed25519 SHA256:…“.</summary>
    public string Fingerprint { get; set; } = "";
    public DateTimeOffset SeenUtc { get; set; }
}
